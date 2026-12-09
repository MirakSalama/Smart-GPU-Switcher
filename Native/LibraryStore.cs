using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace SmartGpu
{
    public enum PathStatus { Present, Missing, Unavailable }

    public sealed class LibraryStore
    {
        static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        static readonly Regex GpuField = new Regex(@"(?:\A|(?<=;))\s*GpuPreference\s*=([^;]*)(?:;|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        readonly object gate = new object();
        readonly string stateFile;
        readonly RegistryKey hive;
        readonly string registryPath;
        HashSet<string> known = new HashSet<string>(Paths), hidden = new HashSet<string>(Paths), roots = new HashSet<string>(Paths);
        List<Edit> undo = new List<Edit>();
        public string Theme { get; set; }
        public string View { get; set; }
        public bool CanUndo { get { lock (gate) return undo.Count != 0; } }

        public LibraryStore() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartGPUSwitcher"),
            Registry.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences") { }

        public LibraryStore(string dataDirectory, RegistryKey currentUser, string gpuKeyPath)
        {
            stateFile = Path.Combine(Path.GetFullPath(dataDirectory), "catalog.xml");
            hive = currentUser;
            registryPath = gpuKeyPath;
            Theme = "dark";
            View = "grid";
            try
            {
                using (var reader = XmlReader.Create(stateFile, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    var doc = new XmlDocument { XmlResolver = null };
                    doc.Load(reader);
                    var root = doc.DocumentElement;
                    if (root == null || root.Name != "catalog") throw new InvalidDataException("Unrecognized catalog format.");
                    Theme = root.GetAttribute("theme") == "light" ? "light" : "dark";
                    View = root.GetAttribute("view") == "list" ? "list" : "grid";
                    foreach (XmlNode item in root.ChildNodes)
                    {
                        string path;
                        if (item.Name == "root" && TryPath(item.InnerText, false, out path)) roots.Add(path);
                        else if (TryPath(item.InnerText, true, out path))
                        {
                            if (item.Name == "entry") known.Add(path);
                            else if (item.Name == "hidden") hidden.Add(path);
                        }
                    }
                    known.ExceptWith(hidden);
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        static bool TryPath(string value, bool executable, out string path)
        {
            path = null;
            if (String.IsNullOrWhiteSpace(value)) return false;
            string input = value.Replace('/', '\\');
            bool drive = input.Length >= 3 && Char.IsLetter(input[0]) && input[1] == ':' && input[2] == '\\';
            if (!drive && !input.StartsWith(@"\\")) return false;
            if (input.StartsWith(@"\\?\") || input.StartsWith(@"\\.\") || input.IndexOf(':', drive ? 2 : 0) >= 0) return false;
            try
            {
                string full = Path.GetFullPath(input);
                if (executable && !String.Equals(Path.GetExtension(full), ".exe", StringComparison.OrdinalIgnoreCase)) return false;
                path = full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
                return true;
            }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
            catch (IOException) { return false; }
            catch (SecurityException) { return false; }
        }

        static string ValidPath(string value, bool executable)
        {
            string canonical;
            if (!TryPath(value, executable, out canonical)) throw new ArgumentException("Expected an absolute " + (executable ? "executable" : "folder") + " path.");
            return canonical;
        }

        public string[] KnownPaths()
        {
            lock (gate)
            {
                var result = new HashSet<string>(known, Paths);
                using (var key = hive.OpenSubKey(registryPath))
                    if (key != null)
                        foreach (var name in key.GetValueNames())
                        {
                            string path;
                            if (TryPath(name, true, out path)) result.Add(path);
                        }
                result.ExceptWith(hidden);
                return result.ToArray();
            }
        }
        public string[] HiddenPaths() { lock (gate) return hidden.ToArray(); }
        public string[] ManualRoots() { lock (gate) return roots.ToArray(); }
        public void SaveSettings() { lock (gate) Save(known, hidden, roots); }

        public void Remember(IEnumerable<string> paths)
        {
            lock (gate)
            {
                var next = new HashSet<string>(known, Paths);
                foreach (var value in paths)
                {
                    string path;
                    if (TryPath(value, true, out path) && !hidden.Contains(path)) next.Add(path);
                }
                if (!known.SetEquals(next)) Save(next, hidden, roots);
            }
        }

        public void AddRoot(string root)
        {
            AddRoots(new[]{root});
        }

        public void AddRoots(IEnumerable<string> folders)
        {
            lock (gate)
            {
                var nextRoots = new HashSet<string>(roots, Paths);
                var nextHidden = new HashSet<string>(hidden, Paths);
                foreach (string folder in folders) {
                    string root = ValidPath(folder,false);
                    nextRoots.Add(root);
                    string prefix = root.TrimEnd('\\') + "\\";
                    nextHidden.RemoveWhere(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                }
                if (!hidden.SetEquals(nextHidden) || !roots.SetEquals(nextRoots)) Save(known, nextHidden, nextRoots);
            }
        }

        void Save(HashSet<string> nextKnown, HashSet<string> nextHidden, HashSet<string> nextRoots)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(stateFile));
            string tmp = stateFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { CheckCharacters = true }))
                    {
                        writer.WriteStartElement("catalog");
                        writer.WriteAttributeString("theme", Theme);
                        writer.WriteAttributeString("view", View);
                        foreach (var path in nextRoots) writer.WriteElementString("root", path);
                        foreach (var path in nextKnown) writer.WriteElementString("entry", path);
                        foreach (var path in nextHidden) writer.WriteElementString("hidden", path);
                        writer.WriteEndElement();
                    }
                    stream.Flush(true);
                }
                if (File.Exists(stateFile)) File.Replace(tmp, stateFile, null);
                else File.Move(tmp, stateFile);
                known = nextKnown;
                hidden = nextHidden;
                roots = nextRoots;
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        [DllImport("kernel32.dll", EntryPoint = "GetFileAttributesW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern uint Attributes(string path);

        public static PathStatus Probe(string value)
        {
            string path;
            if (!TryPath(value, true, out path)) return PathStatus.Unavailable;
            if (path.StartsWith(@"\\")) return PathStatus.Unavailable;
            const uint invalid = 0xffffffff, directory = 0x10, offline = 0x1000, reparse = 0x400;
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(path));
                var type = drive.DriveType;
                if ((type != DriveType.Fixed && type != DriveType.Removable && type != DriveType.CDRom && type != DriveType.Ram) || !drive.IsReady)
                    return PathStatus.Unavailable;
                uint attrs = Attributes(path);
                if (attrs != invalid) return (attrs & (directory | offline)) == 0 ? PathStatus.Present : PathStatus.Unavailable;
                int err = Marshal.GetLastWin32Error();
                if ((err != 2 && err != 3) || type != DriveType.Fixed) return PathStatus.Unavailable;
                // A mounted or redirected ancestor can return "path not found" while offline.
                // Check the complete ancestry, including any junction above a missing directory.
                for (string parent = Path.GetDirectoryName(path); parent != null; parent = Path.GetDirectoryName(parent))
                {
                    attrs = Attributes(parent);
                    if (attrs != invalid)
                    {
                        if ((attrs & (reparse | offline)) != 0 || (attrs & directory) == 0) return PathStatus.Unavailable;
                    }
                    else
                    {
                        err = Marshal.GetLastWin32Error();
                        if ((err != 2 && err != 3) || Paths.Equals(parent, drive.RootDirectory.FullName)) return PathStatus.Unavailable;
                    }
                }
                return PathStatus.Missing;
            }
            catch (ArgumentException) { return PathStatus.Unavailable; }
            catch (IOException) { return PathStatus.Unavailable; }
            catch (UnauthorizedAccessException) { return PathStatus.Unavailable; }
            catch (SecurityException) { return PathStatus.Unavailable; }
        }

        sealed class Rule
        {
            public string Text;
            public RegistryValueKind Kind;
            public Rule(string text, RegistryValueKind kind) { Text = text; Kind = kind; }
        }
        sealed class Edit
        {
            public string Path;
            public Rule Before, After;
        }
        Rule Read(string path)
        {
            using (var key = hive.OpenSubKey(registryPath))
                return Read(key, path);
        }
        static Rule Read(RegistryKey key, string path)
        {
            object raw = key == null ? null : key.GetValue(path, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return raw == null ? new Rule(null, RegistryValueKind.String) : new Rule(raw as string, key.GetValueKind(path));
        }
        static bool IsText(Rule rule) { return rule.Kind == RegistryValueKind.String || rule.Kind == RegistryValueKind.ExpandString; }
        static string Fields(Rule rule)
        {
            return String.Concat(GpuField.Matches(rule.Text ?? "").Cast<Match>().Select(m => m.Value));
        }
        static string WithFields(string raw, string fields)
        {
            if (String.IsNullOrEmpty(fields) && (raw == null || !GpuField.IsMatch(raw))) return raw;
            string remainder = GpuField.Replace(raw ?? "", "");
            if (fields.Length == 0) return remainder.Length == 0 ? null : remainder;
            if (remainder.Length != 0 && !remainder.EndsWith(";")) remainder += ";";
            return remainder + fields;
        }

        public string GetPreference(string path)
        {
            lock (gate) return Preference(Read(ValidPath(path, true)));
        }
        public Dictionary<string, string> ReadPreferences()
        {
            lock (gate)
            {
                var result = new Dictionary<string, string>(Paths);
                using (var key = hive.OpenSubKey(registryPath))
                {
                    if (key != null)
                        foreach (string name in key.GetValueNames())
                        {
                            string path;
                            if (TryPath(name, true, out path)) result[path] = Preference(Read(key, name));
                        }
                }
                return result;
            }
        }
        static string Preference(Rule rule)
        {
            if (!IsText(rule)) return "custom";
            var matches = GpuField.Matches(rule.Text ?? "");
            if (matches.Count == 0) return "system";
            if (matches.Count != 1) return "custom";
            switch (matches[0].Groups[1].Value.Trim())
            {
                case "0": return "system";
                case "1": return "integrated";
                case "2": return "discrete";
                default: return "custom";
            }
        }

        void Write(string path, Rule rule)
        {
            if (rule.Text == null)
            {
                using (var key = hive.OpenSubKey(registryPath, true))
                    if (key != null) key.DeleteValue(path, false);
            }
            else
            {
                using (var key = hive.CreateSubKey(registryPath)) key.SetValue(path, rule.Text, rule.Kind);
            }
        }
        static bool Same(Rule a, Rule b) { return a.Text == b.Text && (a.Kind == b.Kind || (a.Text == null && b.Text == null && IsText(a) && IsText(b))); }

        Edit Plan(string path, string fields, bool removingEntry = false)
        {
            var before = Read(path);
            if (!IsText(before))
            {
                if (removingEntry) return new Edit { Path = path, Before = before, After = before };
                throw new InvalidOperationException("Unsupported Windows preference data for " + path);
            }
            if (Fields(before) == fields) return new Edit { Path = path, Before = before, After = before };
            return new Edit { Path = path, Before = before, After = new Rule(WithFields(before.Text, fields), before.Kind) };
        }
        // Keep external edits to other options, and refuse to overwrite an externally changed GPU field.
        Edit Reverse(Edit edit)
        {
            var current = Read(edit.Path);
            if (!IsText(current) || Fields(current) != Fields(edit.After))
                throw new InvalidOperationException("Windows graphics preferences changed for " + edit.Path + ". Refresh and review this entry.");
            var restored = Same(current, edit.After) ? edit.Before : new Rule(WithFields(current.Text, Fields(edit.Before)), current.Kind);
            return new Edit { Path = edit.Path, Before = current, After = restored };
        }
        void CheckedWrite(Edit e)
        {
            if (!Same(Read(e.Path), e.Before)) throw new InvalidOperationException("Windows graphics settings changed for " + e.Path + ". Try again.");
            Write(e.Path, e.After);
        }
        void Apply(List<Edit> changes, Action persist)
        {
            int applied = 0;
            try
            {
                for (; applied < changes.Count; applied++) CheckedWrite(changes[applied]);
                if (persist != null) persist();
            }
            catch (Exception original)
            {
                var failures = new List<Exception> {original};
                while (applied > 0)
                {
                    try { CheckedWrite(Reverse(changes[--applied])); }
                    catch (Exception rollbackError) { failures.Add(rollbackError); }
                }
                if (failures.Count > 1) throw new AggregateException("Some changes could not be restored. Refresh the library to see their current status.", failures);
                throw;
            }
        }

        public void SetPreference(IEnumerable<string> paths, string pref)
        {
            string fields;
            switch (pref)
            {
                case "system": fields = ""; break;
                case "integrated": fields = "GpuPreference=1;"; break;
                case "discrete": fields = "GpuPreference=2;"; break;
                default: throw new ArgumentException("Unknown GPU preference.");
            }
            lock (gate)
            {
                var changes = paths.Select(p => ValidPath(p, true)).Distinct(Paths).Select(p => Plan(p, fields)).Where(e => !Same(e.Before, e.After)).ToList();
                Apply(changes, null);
                if (changes.Count != 0) undo = changes;
            }
        }
        public void Undo()
        {
            lock (gate)
            {
                Apply(undo.Select(Reverse).ToList(), null);
                undo.Clear();
            }
        }

        public void RemoveEntries(IEnumerable<string> paths) { Remove(paths, false); }
        public int RemoveBroken(IEnumerable<string> reviewedPaths) { return Remove(reviewedPaths, true); }

        int Remove(IEnumerable<string> paths, bool missingOnly)
        {
            lock (gate)
            {
                var remove = paths.Select(p => ValidPath(p, true)).Distinct(Paths).Where(p => !hidden.Contains(p)).ToArray();
                var nextKnown = new HashSet<string>(known, Paths);
                var nextHidden = new HashSet<string>(hidden, Paths);
                var changes = new List<Edit>();
                foreach (string path in remove)
                {
                    if (missingOnly && Probe(path) != PathStatus.Missing) continue;
                    var plan = Plan(path, "", true);
                    if (!Same(plan.Before, plan.After)) changes.Add(plan);
                    nextKnown.Remove(path);
                    nextHidden.Add(path);
                }
                int count = nextHidden.Count - hidden.Count;
                if (count == 0) return 0;
                Apply(changes, () => Save(nextKnown, nextHidden, roots));
                if (undo.Any(e => nextHidden.Contains(e.Path))) undo.Clear();
                return count;
            }
        }
    }
}
