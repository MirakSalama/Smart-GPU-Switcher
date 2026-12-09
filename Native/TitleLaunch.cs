using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SmartGpu
{
    internal static class TitleLaunch
    {
        static readonly Regex SupportProgram = new Regex(@"unins|setup|crash|updater|reporter|helper|redist|service|installer|^update$|^remove$|feed-host\d*|^vc_redist",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static string Key(string name) { return Regex.Replace(name ?? "",@"[^\p{L}\p{Nd}]","").ToLowerInvariant(); }
        internal static List<string> Candidates(TitleEntry title)
        {
            string prefix = title.Root.TrimEnd('\\') + "\\";
            return title.Files.Where(p => Path.IsPathRooted(p) && p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                Path.GetFullPath(p).StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
                !SupportProgram.IsMatch(Path.GetFileNameWithoutExtension(p))).ToList();
        }
        internal static string Primary(TitleEntry title, List<string> choices)
        {
            if (choices.Count == 1) return choices[0];
            string rootKey = Key(Path.GetFileName(title.Root)), titleKey = Key(title.Name);
            var names = choices.Where(p => { string name = Key(Path.GetFileNameWithoutExtension(p)); return name == rootKey || name == titleKey; }).ToList();
            if (names.Count == 1) return names[0];
            if (choices.Contains(title.LaunchHint,StringComparer.OrdinalIgnoreCase)) return title.LaunchHint;
            var top = choices.Where(p => String.Equals(Path.GetDirectoryName(p),title.Root,StringComparison.OrdinalIgnoreCase)).ToList();
            return top.Count == 1 ? top[0] : null;
        }
        internal static ProcessStartInfo StartInfo(TitleEntry title, string path)
        {
            if (title.SteamInstall && title.StoreId != 0)
                return new ProcessStartInfo("steam://rungameid/" + title.StoreId) {UseShellExecute=true};
            if (path == null || !Candidates(title).Contains(path,StringComparer.OrdinalIgnoreCase) || !File.Exists(path))
                throw new FileNotFoundException("The executable is unavailable. Refresh the catalog or reconnect its drive.",path);
            return new ProcessStartInfo(path) {UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(path)};
        }
    }
}
