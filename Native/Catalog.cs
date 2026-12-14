using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SmartGpu
{
    public sealed class TitleEntry
    {
        public string Name, Root, ArtPath, HeroPath, IconPath, LaunchHint;
        public bool IsGame;
        public uint StoreId;
        public bool SteamInstall;
        public List<string> Files = new List<string>();
    }

    public static class Catalog
    {
        static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
        static readonly HashSet<string> Shared = new HashSet<string>(new[] {
            "Program Files", "Program Files (x86)", "Common Files", "ProgramData", "Windows",
            "WindowsApps", "System Volume Information", "Users", "AppData", "Local", "Roaming",
            "LocalLow", "Programs", "steamapps", "common", "SteamLibrary", "Games", "XboxGames",
            "Epic Games", "GOG Games", "EA Games", "Ubisoft Game Launcher", "Applications", "Packages", "Downloads"
        }, Names);
        static readonly HashSet<string> BinDirs = new HashSet<string>(new[] {
            "bin", "bin32", "bin64", "x86", "x64", "win64", "win32", "binaries", "retail", "launcher", "host32", "host64"
        }, Names);
        static readonly HashSet<string> GameLibraries = new HashSet<string>(new[] {
            "Games", "XboxGames", "Epic Games", "GOG Games", "EA Games"
        }, Names);
        static readonly string[] SystemRoots = {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps")
        };
        static readonly string[] SharedRoots = {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.GetTempPath()
        };
        static readonly string LegacyImages = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartGPUSwitcher", "sgdb");

        static bool Skippable(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is ArgumentException || ex is NotSupportedException;
        }

        static string Clean(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace('/', '\\');
            if (!(path.Length >= 3 && Char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\') &&
                !path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)) return null;
            try
            {
                string full = Path.GetFullPath(path);
                return full.Length > Path.GetPathRoot(full).Length ? full.TrimEnd('\\') : full;
            }
            catch (Exception ex) { if (!Skippable(ex)) throw; return null; }
        }

        static bool Within(string path, string folder)
        {
            if (String.IsNullOrEmpty(folder)) return false;
            folder = folder.TrimEnd('\\');
            return Names.Equals(path, folder) || path.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static bool Local(string path)
        {
            if (String.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            try
            {
                DriveType type = new DriveInfo(Path.GetPathRoot(path)).DriveType;
                return type == DriveType.Fixed || type == DriveType.Removable;
            }
            catch (Exception ex) { if (!Skippable(ex)) throw; return false; }
        }

        static bool SafeFolderName(string folder)
        {
            return folder != null && Path.GetDirectoryName(folder) != null &&
                !Shared.Contains(Path.GetFileName(folder)) && !SharedRoots.Any(r => Within(r.TrimEnd('\\'), folder)) &&
                !SystemRoots.Any(r => Within(folder, r) || Within(r, folder));
        }

        // Refuse traversals through junctions/symlinks, including ancestors above a registered install root.
        static bool AccessibleFolder(string folder, bool userSelected = false)
        {
            if (folder == null || (!userSelected && !Local(folder))) return false;
            try
            {
                var ancestors = new Stack<string>();
                for (string parent = folder; parent != null; parent = Path.GetDirectoryName(parent)) ancestors.Push(parent);
                foreach (string parent in ancestors)
                {
                    FileAttributes flags = File.GetAttributes(parent);
                    if ((flags & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return false;
                }
                return true;
            }
            catch (Exception ex) { if (!Skippable(ex)) throw; return false; }
        }

        public static bool IsSafeManualRoot(string path)
        {
            string root = Clean(path);
            return SafeFolderName(root) && AccessibleFolder(root, true);
        }

        internal static string[] ImportRoots(string path)
        {
            string root = Clean(path);
            if (root != null && GameLibraries.Contains(Path.GetFileName(root)) && AccessibleFolder(root, true))
                return Directory.GetDirectories(root).Where(IsSafeManualRoot).ToArray();
            return IsSafeManualRoot(root) ? new[]{root} : new string[0];
        }

        static string[] Entries(string folder, string pattern, bool directories)
        {
            try { return directories ? Directory.GetDirectories(folder, pattern) : Directory.GetFiles(folder, pattern); }
            catch (Exception ex) { if (!Skippable(ex)) throw; return new string[0]; }
        }

        static bool IsExe(string path)
        {
            return path != null && Path.GetFileName(path).EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        static bool RegularFile(string path)
        {
            try { return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0; }
            catch (Exception ex) { if (!Skippable(ex)) throw; return false; }
        }

        static string InferRoot(string exe)
        {
            string folder = Path.GetDirectoryName(exe);
            while (folder != null && BinDirs.Contains(Path.GetFileName(folder))) folder = Path.GetDirectoryName(folder);
            return SafeFolderName(folder) ? folder : null;
        }

        static string ExeFromRegistry(string field)
        {
            if (String.IsNullOrWhiteSpace(field)) return null;
            var match = Regex.Match(field.Trim(), "^\"?(.+?\\.exe)(?:\"|\\s*,\\s*-?\\d+\\s*$|$)", RegexOptions.IgnoreCase);
            return match.Success ? Clean(match.Groups[1].Value) : null;
        }

        static string ProductName(string exe)
        {
            if (Local(exe) && AccessibleFolder(Path.GetDirectoryName(exe)) && RegularFile(exe))
            {
                try
                {
                    string name = FileVersionInfo.GetVersionInfo(exe).ProductName;
                    if (!String.IsNullOrWhiteSpace(name)) return name.Trim();
                }
                catch (Exception ex) { if (!Skippable(ex) && !(ex is System.ComponentModel.Win32Exception)) throw; }
            }
            return Path.GetFileNameWithoutExtension(exe);
        }

        internal sealed class Builder
        {
            readonly Dictionary<string, TitleEntry> roots = new Dictionary<string, TitleEntry>(Names);
            readonly HashSet<string> paths = new HashSet<string>(Names);
            readonly HashSet<string> hidden;
            readonly HashSet<string> sharedLibraries = new HashSet<string>(Names);
            readonly HashSet<string> manual = new HashSet<string>(Names);
            public Builder(IEnumerable<string> known, IEnumerable<string> removed)
            {
                hidden = new HashSet<string>(removed.Select(Clean).Where(IsExe), Names);
                foreach (string path in known.Select(Clean).Where(IsExe)) paths.Add(path);
            }

            void Root(string folder, string name, string icon, string art, bool game)
            {
                if (!SafeFolderName(folder) || sharedLibraries.Contains(folder)) return;
                TitleEntry title;
                if (!roots.TryGetValue(folder, out title))
                {
                    title = new TitleEntry { Root = folder, Name = String.IsNullOrWhiteSpace(name) ? Path.GetFileName(folder) : name };
                    roots.Add(folder, title);
                }
                if (game) { title.IsGame = true; title.Name = name; }
                if (art != null) title.ArtPath = art;
                if (icon != null && Within(icon, folder) && title.IconPath == null) { title.IconPath = icon; title.LaunchHint = icon; }
            }

            public void Manual(IEnumerable<string> folders)
            {
                foreach (string folder in folders.Select(Clean).Where(f => f != null))
                    if (IsSafeManualRoot(folder)) { manual.Add(folder); Root(folder, Path.GetFileName(folder), null, null, false); }
            }

            static string ReadSmall(string path)
            {
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.Length > 4 * 1024 * 1024 || !RegularFile(path)) return "";
                    return File.ReadAllText(path);
                }
                catch (Exception ex) { if (!Skippable(ex)) throw; return ""; }
            }

            static string Value(string acf, string key)
            {
                var match = Regex.Match(acf, "\"" + key + "\"\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase);
                return match.Success ? Unescape(match.Groups[1].Value) : "";
            }

            static string Unescape(string value)
            {
                return value.Replace("\\\\", "\\").Replace("\\\"", "\"");
            }

            static string SteamArt(string cache, string id, params string[] filenames)
            {
                string app = Path.Combine(cache, id);
                var locations = new List<string>();
                if (AccessibleFolder(app))
                {
                    locations.Add(app);
                    locations.AddRange(Entries(app, "*", true).Where(p => AccessibleFolder(p)));
                }
                foreach (string filename in filenames)
                {
                    foreach (string dir in locations)
                    {
                        string image = Path.Combine(dir, filename);
                        if (RegularFile(image)) return image;
                    }
                    string flat = Path.Combine(cache, id + "_" + filename);
                    if (RegularFile(flat)) return flat;
                }
                return null;
            }

            public void Steam(string steam)
            {
                steam = Clean(steam);
                if (!AccessibleFolder(steam)) return;
                string steamApps = Path.Combine(steam, "steamapps");
                if (!AccessibleFolder(steamApps)) return;
                var libraries = new HashSet<string>(Names) { steam };
                foreach (Match m in Regex.Matches(ReadSmall(Path.Combine(steamApps, "libraryfolders.vdf")),
                    "\"(?:path|\\d+)\"\\s*\"((?:\\\\.|[^\"\\\\])*)\"", RegexOptions.IgnoreCase))
                {
                    string folder = Clean(Unescape(m.Groups[1].Value));
                    if (folder != null) libraries.Add(folder);
                }
                string cache = Path.Combine(steam, "appcache", "librarycache");
                bool hasArt = AccessibleFolder(cache);
                foreach (string library in libraries)
                {
                    sharedLibraries.Add(library);
                    string manifests = Path.Combine(library, "steamapps");
                    if (!AccessibleFolder(manifests)) continue;
                    foreach (string path in Entries(manifests, "appmanifest_*.acf", false))
                    {
                        string acf = ReadSmall(path);
                        string id = Value(acf, "appid"), install = Value(acf, "installdir"), name = Value(acf, "name");
                        uint unused;
                        if (!UInt32.TryParse(id, out unused) || !Names.Equals(Path.GetFileName(path), "appmanifest_" + id + ".acf") ||
                            String.IsNullOrWhiteSpace(install) || install == "." || install == ".." ||
                            install.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || String.IsNullOrWhiteSpace(name)) continue;
                        string folder = Path.Combine(manifests, "common", install);
                        string hero = hasArt ? SteamArt(cache,id,"library_hero.jpg","library_hero.png") : null;
                        string card = hasArt ? SteamArt(cache,id,"header.jpg","header_2x.jpg","capsule_616x353.jpg") : null;
                        Root(folder, name, null, card ?? hero, true);
                        TitleEntry steamTitle;
                        if (roots.TryGetValue(folder,out steamTitle)) { steamTitle.StoreId = unused; steamTitle.SteamInstall = true; steamTitle.HeroPath=hero; }
                    }
                }
            }

            public void RegistryCatalog(RegistryHive hive, RegistryView view)
            {
                try
                {
                    using (var registry = RegistryKey.OpenBaseKey(hive, view))
                    using (var uninstall = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (uninstall == null) return;
                        foreach (string item in uninstall.GetSubKeyNames())
                        {
                            try
                            {
                                using (var key = uninstall.OpenSubKey(item))
                                {
                                    if (key == null || Convert.ToString(key.GetValue("SystemComponent")) == "1" || key.GetValue("ParentKeyName") != null) continue;
                                    string name = key.GetValue("DisplayName") as string;
                                    if (String.IsNullOrWhiteSpace(name)) continue;
                                    string icon = ExeFromRegistry(key.GetValue("DisplayIcon") as string);
                                    string folder = Clean(key.GetValue("InstallLocation") as string);
                                    if (icon != null && !Within(icon, SystemRoots[0]) &&
                                        AccessibleFolder(Path.GetDirectoryName(icon)) && RegularFile(icon)) paths.Add(icon);
                                    if (folder == null && icon != null) folder = InferRoot(icon);
                                    if (folder != null && Local(folder)) Root(folder, name.Trim(), icon, null, false);
                                }
                            }
                            catch (Exception ex) { if (!Skippable(ex)) throw; }
                        }
                    }
                }
                catch (Exception ex) { if (!Skippable(ex)) throw; }
            }

            void ScanFolder(string root)
            {
                if (!AccessibleFolder(root, manual.Contains(root))) return;
                var work = new Stack<string>();
                work.Push(root);
                while (work.Count > 0)
                {
                    string dir = work.Pop();
                    foreach (string file in Entries(dir, "*.exe", false))
                        if (IsExe(file) && RegularFile(file)) paths.Add(file);
                    foreach (string child in Entries(dir, "*", true))
                    {
                        if (roots.ContainsKey(child) || sharedLibraries.Contains(child)) continue;
                        string leaf = Path.GetFileName(child);
                        if (Names.Equals(leaf, "steamapps") || Names.Equals(leaf, ".git")) continue;
                        try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) work.Push(child); }
                        catch (Exception ex) { if (!Skippable(ex)) throw; }
                    }
                }
            }

            TitleEntry Owner(string folder)
            {
                TitleEntry title;
                for (string dir = folder; dir != null; dir = Path.GetDirectoryName(dir))
                    if (roots.TryGetValue(dir, out title)) return title;
                return null;
            }

            public List<TitleEntry> Finish()
            {
                // A known executable at the top of a game installation establishes an owner
                // for its other binaries, even without a launcher manifest or uninstall entry.
                var candidates = paths.Where(p => !hidden.Contains(p)).Select(InferRoot)
                    .Where(p => p != null && GameLibraries.Contains(Path.GetFileName(Path.GetDirectoryName(p))))
                    .Distinct(Names).OrderBy(p => p.Length);
                foreach (string folder in candidates)
                {
                    if (Owner(folder) == null)
                        Root(folder, Path.GetFileName(folder), null, null, false);
                }
                foreach (string root in roots.Keys) ScanFolder(root);
                var other = new Dictionary<string, TitleEntry>(Names);
                foreach (string exe in paths)
                {
                    if (hidden.Contains(exe)) continue;
                    TitleEntry title = Owner(Path.GetDirectoryName(exe));
                    if (title == null)
                    {
                        string inferred = InferRoot(exe);
                        string group = inferred ?? exe;
                        if (!other.TryGetValue(group, out title))
                        {
                            title = new TitleEntry { Root = inferred ?? Path.GetDirectoryName(exe), Name = inferred == null ? ProductName(exe) : Path.GetFileName(inferred) };
                            other.Add(group, title);
                        }
                    }
                    title.Files.Add(exe);
                }
                var result = roots.Values.Concat(other.Values).Where(g => g.Files.Count != 0).ToList();
                bool hasLegacy = AccessibleFolder(LegacyImages);
                foreach (var title in result)
                {
                    if (!title.IsGame && title.Root != null)
                        title.IsGame = title.Root.Split('\\').Any(GameLibraries.Contains);
                    title.Files.Sort(Names);
                    if (title.IconPath == null || !title.Files.Contains(title.IconPath, Names))
                        title.IconPath = title.Files.OrderBy(f => IconRank(f, title)).ThenBy(f => f.Length).First();
                    if (hasLegacy && title.Root != null)
                    {
                        using (var md5 = MD5.Create())
                        {
                            string hash = BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(title.Root))).Replace("-", "").ToLowerInvariant();
                            string cached = Path.Combine(LegacyImages, hash + ".banner.jpg");
                            if (!RegularFile(cached)) cached = Path.Combine(LegacyImages, hash + ".cover.png");
                            if (title.ArtPath == null && RegularFile(cached)) title.ArtPath = cached;
                            uint matched;
                            if (title.StoreId == 0 && UInt32.TryParse(ReadSmall(Path.Combine(LegacyImages,hash + ".steamid")), out matched))
                                title.StoreId = matched;
                        }
                    }
                }
                return result.OrderBy(t => t.Name, Names).ThenBy(t => t.Root, Names).ToList();
            }
        }

        static int IconRank(string path, TitleEntry title)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (Regex.IsMatch(name, @"unins|setup|crash|helper|reporter|update", RegexOptions.IgnoreCase)) return 4;
            if (Names.Equals(name, title.Name.Replace(" ", "")) || Names.Equals(name, Path.GetFileName(title.Root))) return 0;
            return Names.Equals(Path.GetDirectoryName(path), title.Root) ? 1 : 2;
        }

        public static List<TitleEntry> Scan(IEnumerable<string> knownPaths, IEnumerable<string> hiddenPaths, IEnumerable<string> manualRoots)
        {
            var builder = new Builder(knownPaths, hiddenPaths);
            var steamRoots = new HashSet<string>(Names);
            foreach (string key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam" })
            {
                try
                {
                    string path = (Registry.GetValue(key, "SteamPath", null) ?? Registry.GetValue(key, "InstallPath", null)) as string;
                    if (path != null) steamRoots.Add(path);
                }
                catch (Exception ex) { if (!Skippable(ex)) throw; }
            }
            steamRoots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            foreach (string steam in steamRoots.Select(Clean).Where(s => s != null).Distinct(Names)) builder.Steam(steam);
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (RegistryView view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 })
                    builder.RegistryCatalog(hive, view);
            builder.Manual(manualRoots);
            var titles = builder.Finish();
            SteamCategories.Apply(titles);
            return titles;
        }

        public static ImageSource Art(string path, int width)
        {
            if (!Local(path) || !AccessibleFolder(Path.GetDirectoryName(path))) return null;
            // Previously saved catalogs can still point at a portrait even after its banner arrives.
            const string legacy = ".cover.png";
            if (path.EndsWith(legacy, StringComparison.OrdinalIgnoreCase)) {
                string banner = path.Substring(0, path.Length - legacy.Length) + ".banner.jpg";
                if (RegularFile(banner)) path = banner;
            }
            if (!RegularFile(path)) return null;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = Math.Max(1, Math.Min(1600, width));
                    image.StreamSource = stream;
                    image.EndInit();
                    if (image.PixelWidth < image.PixelHeight * 1.5) return null;
                    image.Freeze();
                    return image;
                }
            }
            catch (Exception ex) { if (!Skippable(ex) && !(ex is FormatException) && !(ex is COMException)) throw; return null; }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ShellFileInfo
        {
            public IntPtr icon;
            public int index;
            public uint attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string display;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string type;
        }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, out IntPtr large, IntPtr small, uint count);
        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        static extern int WNetGetConnection(string drive, StringBuilder remote, ref int length);

        static BitmapSource TakeIcon(IntPtr handle)
        {
            try
            {
                var image = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(handle); }
        }

        // Registry entries alone must not initiate a connection to an arbitrary UNC host.
        static bool KnownShare(string path, IEnumerable<string> manualRoots)
        {
            if (manualRoots.Any(root => Within(path, root))) return true;
            var remote = new StringBuilder(1024);
            foreach (string drive in Environment.GetLogicalDrives())
            {
                int length = remote.Capacity;
                if (WNetGetConnection(drive.Substring(0, 2), remote, ref length) == 0 && Within(path, remote.ToString()))
                    return true;
            }
            return false;
        }

        internal static BitmapSource EmbeddedIcon(string path)
        {
            if (!IsExe(path) || !AccessibleFolder(Path.GetDirectoryName(path), true) || !RegularFile(path)) return null;
            IntPtr handle;
            ExtractIconEx(path, 0, out handle, IntPtr.Zero, 1);
            return handle == IntPtr.Zero ? null : TakeIcon(handle);
        }

        internal static BitmapSource NetworkIcon(string path, IEnumerable<string> manualRoots, string cacheDir)
        {
            string cache = GameArtwork.CacheFile(cacheDir, path, ".png");
            BitmapSource image = null;
            try
            {
                bool allowed = path.StartsWith(@"\\", StringComparison.Ordinal)
                    ? KnownShare(path, manualRoots)
                    : new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network;
                if (allowed) image = EmbeddedIcon(path);
                if (image != null)
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using (var output = new MemoryStream())
                    {
                        encoder.Save(output);
                        byte[] bytes = output.ToArray();
                        if (!File.Exists(cache) || new FileInfo(cache).Length != bytes.Length || !File.ReadAllBytes(cache).SequenceEqual(bytes))
                            GameArtwork.Save(cache, bytes);
                    }
                }
            }
            catch (Exception ex) { if (!Skippable(ex) && !(ex is COMException) && !(ex is FormatException)) throw; }
            if (image != null) return image;
            try
            {
                if (!RegularFile(cache) || new FileInfo(cache).Length > 512 * 1024) return null;
                using (var input = File.OpenRead(cache))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 32;
                    bitmap.StreamSource = input;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception ex) { if (!Skippable(ex) && !(ex is COMException) && !(ex is FormatException)) throw; return null; }
        }

        public static ImageSource Icon(string exePath)
        {
            return Icon(exePath, new string[0]);
        }

        internal static ImageSource Icon(string exePath, string[] manualRoots)
        {
            string path = Clean(exePath);
            bool local = Local(path);
            if (!local && IsExe(path))
            {
                var network = NetworkIcon(path, manualRoots, Path.Combine(Path.GetDirectoryName(LegacyImages), "icons"));
                if (network != null) return network;
            }
            bool real = local && AccessibleFolder(Path.GetDirectoryName(path)) && RegularFile(path);
            ShellFileInfo info;
            SHGetFileInfo(real ? path : "application.exe", 0x80, out info, (uint)Marshal.SizeOf(typeof(ShellFileInfo)), real ? 0x100u : 0x110u);
            if (info.icon != IntPtr.Zero) return TakeIcon(info.icon);
            var fallback = new DrawingGroup();
            using (var dc = fallback.Open())
            {
                dc.DrawRoundedRectangle(Brushes.SteelBlue, null, new Rect(1, 2, 30, 28), 4, 4);
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(6, 8, 20, 3));
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(6, 15, 9, 8));
            }
            var result = new DrawingImage(fallback);
            result.Freeze();
            return result;
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int EnumPreferred(IntPtr factory, uint index, uint preference, ref Guid iid, out IntPtr adapter);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int GetDesc1(IntPtr adapter, out AdapterDesc1 info);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AdapterDesc1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string name;
            public uint vendor, device, subsystem, revision;
            public UIntPtr dedicatedVideo, dedicatedSystem, shared;
            public uint luidLow;
            public int luidHigh;
            public uint flags;
        }
        static Delegate Method(IntPtr com, int slot, Type signature)
        {
            return Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size), signature);
        }
        public static string[] Adapters()
        {
            string[] generic = { "Power saving", "High performance" };
            IntPtr factory = IntPtr.Zero;
            try
            {
                var factoryId = new Guid("c1b6694f-ff09-44a9-b03c-77900a0a1d17");
                var adapterId = new Guid("29038f61-3839-4626-91fd-086879011a05");
                if (CreateDXGIFactory1(ref factoryId, out factory) < 0) return generic;
                // SDK COM slots for IDXGIFactory6::EnumAdapterByGpuPreference and IDXGIAdapter1::GetDesc1.
                var enumerate = (EnumPreferred)Method(factory, 29, typeof(EnumPreferred));
                var descriptions = new AdapterDesc1[2];
                for (int i = 0; i < 2; i++)
                {
                    IntPtr adapter;
                    if (enumerate(factory, 0, (uint)i + 1, ref adapterId, out adapter) < 0) return generic;
                    try
                    {
                        var describe = (GetDesc1)Method(adapter, 10, typeof(GetDesc1));
                        if (describe(adapter, out descriptions[i]) < 0 || (descriptions[i].flags & 2) != 0) return generic;
                    }
                    finally { Marshal.Release(adapter); }
                }
                return descriptions[0].luidLow == descriptions[1].luidLow && descriptions[0].luidHigh == descriptions[1].luidHigh
                    ? generic : descriptions.Select(d => d.name.TrimEnd('\0').Trim()).ToArray();
            }
            catch (DllNotFoundException) { return generic; }
            catch (EntryPointNotFoundException) { return generic; }
            finally { if (factory != IntPtr.Zero) Marshal.Release(factory); }
        }
    }
}
