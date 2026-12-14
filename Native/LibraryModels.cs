using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SmartGpu
{
    public class PreferenceOption
    {
        public string Value { get; private set; }
        public string Label { get; private set; }
        public bool Enabled { get; private set; }
        private PreferenceOption(string value, string label, bool enabled = true) { Value = value; Label = label; Enabled = enabled; }
        private static readonly PreferenceOption[] choices = {
            new PreferenceOption("system", "Let Windows decide"), new PreferenceOption("integrated", "Power saving"),
            new PreferenceOption("discrete", "High performance")
        };
        internal static void UseAdapterNames(string[] names)
        {
            choices[1].Label = names[0] == "Power saving" ? names[0] : "Power saving · " + names[0];
            choices[2].Label = names[1] == "High performance" ? names[1] : "High performance · " + names[1];
        }
        internal static PreferenceOption[] For(string value)
        {
            if (value == "mixed" || value == "custom")
                return new[] {new PreferenceOption(value, value == "mixed" ? "Mixed preferences" : "Custom Windows preference", false)}.Concat(choices).ToArray();
            return choices;
        }
        internal static string LabelFor(string value)
        {
            switch (value) {
                case "system": return "Windows default";
                case "integrated": return "Power saving";
                case "discrete": return "High performance";
                case "mixed": return "Mixed";
                default: return "Custom";
            }
        }
    }

    public class ExecutableRow
    {
        public string FullPath { get; private set; }
        public string FileName { get { return Path.GetFileName(FullPath); } }
        public string DirectoryLabel { get; private set; }
        public string Value { get; private set; }
        public PreferenceOption[] Options { get { return PreferenceOption.For(Value); } }
        public string PreferenceLabel { get { return PreferenceOption.LabelFor(Value); } }
        internal ExecutableRow(string path, string root, string value)
        {
            FullPath = path;
            string dir = Path.GetDirectoryName(path) ?? "";
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            DirectoryLabel = String.Equals(dir.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? "Install folder" : dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? dir.Substring(prefix.Length) : dir;
            Value = value;
        }
    }

    public class LibraryTitle : INotifyPropertyChanged
    {
        private readonly Dispatcher dispatcher;
        private static readonly TaskScheduler images = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;
        // A slow share must not queue local banners and hero art behind network reads.
        private static readonly TaskScheduler icons = new ConcurrentExclusiveSchedulerPair(TaskScheduler.Default, 2).ConcurrentScheduler;
        private readonly string[] manualRoots;
        private static readonly ImageSource defaultIcon = CreateDefaultIcon();
        private ImageSource icon, art, hero;
        private bool loadingIcon, loadingArt, loadingHero;
        private string preference;
        internal TitleEntry Entry { get; private set; }
        public string Name { get { return Entry.Name; } }
        public string FileCountLabel { get { return Entry.Files.Count + (Entry.Files.Count == 1 ? " EXE" : " EXEs"); } }
        public string PreferenceLabel { get { return PreferenceOption.LabelFor(preference); } }
        internal string Preference { get { return preference; } }
        public ImageSource Icon { get { LoadImage("Icon"); return icon ?? defaultIcon; } }
        public ImageSource Art { get { LoadImage("Art"); return art; } }
        public bool HasArt { get { return Art != null; } }
        public ImageSource Hero { get { LoadImage("Hero"); return hero ?? Art; } }
        internal volatile bool Retired;
        public event PropertyChangedEventHandler PropertyChanged;
        internal LibraryTitle(TitleEntry entry, Dispatcher dispatcher, string[] manualRoots)
        {
            Entry = entry;
            this.dispatcher = dispatcher;
            this.manualRoots = manualRoots;
        }
        internal static string FilePreference(IDictionary<string,string> prefs, string file)
        {
            string value;
            return prefs.TryGetValue(file, out value) ? value : "system";
        }
        internal void Refresh(IDictionary<string,string> prefs)
        {
            string first = FilePreference(prefs, Entry.Files[0]);
            preference = Entry.Files.All(p => FilePreference(prefs, p) == first) ? first : "mixed";
            Notify("PreferenceLabel");
        }
        private void Notify(string name) { var handler = PropertyChanged; if (handler != null) handler(this, new PropertyChangedEventArgs(name)); }
        private static ImageSource CreateDefaultIcon()
        {
            var img = Imaging.CreateBitmapSourceFromHIcon(System.Drawing.SystemIcons.Application.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32,32));
            img.Freeze();
            return img;
        }
        private void LoadImage(string property)
        {
            if (Retired) return;
            string path;
            if (property=="Icon") {
                if (loadingIcon) return;
                loadingIcon=true;
                path=Entry.Files.Contains(Entry.IconPath, StringComparer.OrdinalIgnoreCase) ? Entry.IconPath : Entry.Files[0];
            }
            else if (property=="Hero") { if (loadingHero) return; loadingHero=true; path=Entry.HeroPath; }
            else { if (loadingArt) return; loadingArt=true; path=Entry.ArtPath;
                if (String.IsNullOrEmpty(path) || (path.EndsWith(".cover.png",StringComparison.OrdinalIgnoreCase) && !String.IsNullOrEmpty(Entry.HeroPath))) path=Entry.HeroPath;
            }
            if (String.IsNullOrEmpty(path)) return;
            var scheduler = property == "Icon" ? icons : images;
            Task.Factory.StartNew(() => {
                if (Retired) return;
                ImageSource image;
                try { image = property=="Icon" ? Catalog.Icon(path, manualRoots) : Catalog.Art(path,property=="Hero" ? 920 : 520); } catch { return; }
                if (image == null || Retired || dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
                    if (Retired) return;
                    if (property=="Art") { art = image; Notify("HasArt"); Notify("Hero"); }
                    else if (property=="Hero") hero=image;
                    else icon=image;
                    Notify(property);
                }));
            }, System.Threading.CancellationToken.None, TaskCreationOptions.None, scheduler);
        }
    }
}
