using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Diagnostics;

namespace SmartGpu
{
    internal sealed class LibraryWindow
    {
        readonly Window window;
        readonly LibraryStore store;
        readonly ListBox list;
        readonly ItemsControl files;
        readonly ComboBox group;
        readonly string snapshot;
        List<LibraryTitle> titles = new List<LibraryTitle>();
        Dictionary<string,string> prefs = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        bool started, scanning, checking, binding, closed, committing, closeAfterCommit;
        bool? showGames;
        bool addingFolder;
        readonly HashSet<string> pendingRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Func<List<TitleEntry>> discover;
        readonly GameArtwork artwork;
        bool changingArt;

        internal LibraryWindow(Window window, LibraryStore store, string snapshotPath = null, Func<List<TitleEntry>> discovery = null, GameArtwork artworkSource = null)
        {
            this.window = window; this.store = store;
            artwork=artworkSource ?? GameArtwork.Create();
            discover = discovery ?? (() => Catalog.Scan(store.KnownPaths(),store.HiddenPaths(),store.ManualRoots()));
            snapshot = snapshotPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SmartGPUSwitcher", "last-library.xml");
            list = Get<ListBox>("TitleList"); files = Get<ItemsControl>("FileList"); group = Get<ComboBox>("GroupPicker");
            list.SizeChanged += delegate {
                double span = Math.Max(1,list.ActualWidth - 18);
                double width = Math.Floor(span / Math.Max(1, Math.Round(span / 285)));
                window.Resources["GridTileWidth"] = width;
                // Match Steam's 460 x 215 header inside the item margin and border.
                window.Resources["GridCardHeight"] = Math.Max(1, Math.Round((width - 9) * 215 / 460));
            };
            group.DisplayMemberPath = "Label"; group.SelectedValuePath = "Value"; group.IsSynchronizedWithCurrentItem = false;
            list.SelectionChanged += delegate(object sender, SelectionChangedEventArgs e) { if (e.OriginalSource == list && !binding) ShowSelection(); };
            group.SelectionChanged += delegate {
                var title = Selected; var option = group.SelectedItem as PreferenceOption;
                if (!binding && title != null && option != null && option.Enabled && option.Value != title.Preference)
                    SetPreference(title.Entry.Files, option.Value);
            };
            files.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(FilePreferenceChanged));
            files.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(FileButtonClicked));
            On("GridButton", () => SetView("grid", true)); On("ListButton", () => SetView("list", true));
            Get<RadioButton>("AllFilter").Checked += delegate { SetCategory(null); };
            Get<RadioButton>("GamesFilter").Checked += delegate { SetCategory(true); };
            Get<RadioButton>("AppsFilter").Checked += delegate { SetCategory(false); };
            On("ThemeButton", () => { store.Theme = IsDark ? "light" : "dark"; ApplyTheme(); store.SaveSettings(); });
            On("RefreshButton", () => RefreshCatalog()); On("ScanButton", () => CheckBroken());
            On("AddButton", AddFolder);
            On("LaunchButton", LaunchSelected);
            On("ArtworkButton", ArtworkMenu);
            On("RemoveTitleButton", () => {
                var title = Selected;
                if (title != null) RemoveManually(title.Entry.Files, "Remove " + title.Name + "?", "Review the entries for this title.");
            });
            On("UndoButton", () => { store.Undo(); ReloadPreferences(); Status("Previous GPU preferences restored. Relaunch the affected apps."); });
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) {
                if (committing) { e.Cancel = true; closeAfterCommit = true; Status("Finishing confirmed cleanup before closing…"); }
            };
            window.Closed += delegate { closed = true; foreach (var title in titles) title.Retired = true; };
            ApplyTheme(); SetView(store.View, false); UpdateCommands(); ShowSelection();
            Status("Opening your graphics library…");
        }

        T Get<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
        void On(string name, Action action) { Get<Button>(name).Click += delegate { try { action(); } catch (Exception ex) { ReportError(ex); } }; }
        bool IsDark { get { return store.Theme != "light"; } }
        LibraryTitle Selected { get { return list.SelectedItem as LibraryTitle; } }
        void Status(string message) { Get<TextBlock>("StatusText").Text = message; }
        void ReportError(Exception ex)
        {
            if (closed) return;
            string message = ex is AggregateException ? ex.Message : ex.GetBaseException().Message;
            Status(message);
            MessageBox.Show(window, message, "Smart GPU Switcher", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        void ApplyTheme()
        {
            NativeAppearance.Apply(window, IsDark);
            Get<Button>("ThemeButton").Content = IsDark ? "☀  Light mode" : "◐  Dark mode";
        }
        void SetView(string view, bool persist)
        {
            bool grid = view != "list";
            list.ItemsPanel = (ItemsPanelTemplate)window.FindResource(grid ? "GridPanel" : "ListPanel");
            list.ItemTemplate = (DataTemplate)window.FindResource(grid ? "GridCard" : "ListCard");
            Get<Button>("GridButton").Tag = grid ? "Active" : null; Get<Button>("ListButton").Tag = grid ? null : "Active";
            store.View = grid ? "grid" : "list";
            if (persist) store.SaveSettings();
        }
        void UpdateCommands()
        {
            bool available = !scanning && !checking && !changingArt;
            Get<Button>("ArtworkButton").IsEnabled=available && Selected!=null;
            foreach (string name in new[]{"RefreshButton","ScanButton"}) Get<Button>(name).IsEnabled = available && !addingFolder;
            Get<Button>("AddButton").IsEnabled = !addingFolder && !checking;
            var undo = Get<Button>("UndoButton");
            undo.Visibility = store.CanUndo ? Visibility.Visible : Visibility.Collapsed;
            undo.IsEnabled = !checking && store.CanUndo;
            Get<Button>("RemoveTitleButton").IsEnabled = Selected != null && !checking;
            Get<FrameworkElement>("Inspector").IsEnabled = Selected != null && !checking;
        }
        internal async void Start()
        {
            if (started) return; started = true;
            try
            {
                var cached = await Task.Run(() => CatalogSnapshot.Load(snapshot,store.HiddenPaths()));
                if (closed) return;
                if (cached.Count != 0) Display(cached);
            }
            catch (Exception ex) { Status("Opening without the saved catalog. " + ex.GetBaseException().Message); }
            if (!closed) { RefreshCatalog(); LoadAdapters(); }
        }
        async void LoadAdapters()
        {
            try {
                var names = await Task.Run(() => Catalog.Adapters());
                if (!closed && names != null && names.Length >= 2) {
                    Get<TextBlock>("GpuLow").Text = names[0]; Get<TextBlock>("GpuHigh").Text = names[1];
                    PreferenceOption.UseAdapterNames(names); ShowSelection();
                }
            } catch { /* The Windows preference categories remain available. */ }
        }
        async void RefreshCatalog()
        {
            if (closed || scanning || checking || changingArt) return;
            var added = new HashSet<string>(pendingRoots,StringComparer.OrdinalIgnoreCase); pendingRoots.Clear();
            scanning = true; UpdateCommands(); Status("Scanning installations and checking game and app categories…");
            try
            {
                var entries = await Task.Run(discover);
                if (closed) return;
                // A cached title may have been removed while discovery was running.
                entries = VisibleEntries(entries);
                foreach (var entry in entries) artwork.Restore(entry);
                store.Remember(entries.SelectMany(t => t.Files));
                Display(entries);
                string summary = entries.Count == 0 ? "Your library is empty. Add an app or game folder to get started." : "Library and categories up to date.";
                if (added.Count != 0) {
                    var matches = titles.Where(t => added.Contains(t.Entry.Root) || added.Any(root => t.Entry.Root.StartsWith(root.TrimEnd('\\') + "\\",StringComparison.OrdinalIgnoreCase))).ToList();
                    if (matches.Count == 0) summary = "No accessible executable files found in the selected folder.";
                    else {
                        var first = matches[0];
                        if (showGames.HasValue && showGames.Value != first.Entry.IsGame) Get<RadioButton>("AllFilter").IsChecked = true;
                        list.SelectedItem = first; list.ScrollIntoView(first);
                        summary = matches.Count == 1 ? "Folder indexed. Showing " + first.Name + "." : "Folder indexed. Found " + Count(matches.Count,"title") + ".";
                    }
                }
                var games=VisibleEntries(entries).Where(e=>e.IsGame).ToList();
                if (games.Any(e=>!GameArtwork.HasHero(e))) {
                    Status("Fetching missing game hero artwork…");
                    await Task.Run(() => Parallel.ForEach(games,new ParallelOptions {MaxDegreeOfParallelism=3}, game => {
                        try { artwork.Fetch(game,false).GetAwaiter().GetResult(); }
                        catch (Exception ex) { if (!ArtworkFailure(ex)) throw; }
                    }));
                    if (closed) return;
                    // Keep any removals or filter changes made while the downloads were running.
                    entries=VisibleEntries(entries);
                    foreach (var entry in entries) artwork.Restore(entry);
                    Display(entries);
                    int missing=entries.Count(e=>e.IsGame && !GameArtwork.HasHero(e));
                    summary += missing==0 ? " All game heroes are available." : " " + Count(missing,"game") + " without hero art. Use Artwork for a specific title.";
                }
                await SaveSnapshot(entries);
                if (!closed) Status(summary);
            }
            catch (Exception ex) { ReportError(ex); }
            finally { scanning = false; if (!closed) { UpdateCommands(); if (pendingRoots.Count != 0) RefreshCatalog(); } }
        }
        async Task SaveSnapshot(List<TitleEntry> entries)
        {
            try { await Task.Run(() => CatalogSnapshot.Save(snapshot, entries)); }
            catch (IOException) { /* The next launch can rebuild this disposable index. */ }
            catch (UnauthorizedAccessException) { }
        }
        List<TitleEntry> VisibleEntries(IEnumerable<TitleEntry> entries)
        {
            var hidden = new HashSet<string>(store.HiddenPaths(), StringComparer.OrdinalIgnoreCase);
            return entries.Select(t => {
                var files = t.Files.Where(p => !hidden.Contains(p)).ToList();
                return new TitleEntry { Name = t.Name, Root = t.Root, ArtPath = t.ArtPath, HeroPath=t.HeroPath, IsGame = t.IsGame, Files = files,
                    StoreId = t.StoreId, SteamInstall = t.SteamInstall, LaunchHint = t.LaunchHint,
                    IconPath = !String.IsNullOrEmpty(t.IconPath) && !hidden.Contains(t.IconPath) ? t.IconPath : files.FirstOrDefault() };
            }).Where(t => t.Files.Count != 0).ToList();
        }
        internal void Display(List<TitleEntry> entries)
        {
            var previous = Selected;
            prefs = store.ReadPreferences();
            foreach (var title in titles) title.Retired = true;
            var manualRoots = store.ManualRoots();
            titles = entries.Where(t => t.Files.Count > 0).Select(t => new LibraryTitle(t, window.Dispatcher, manualRoots)).ToList();
            foreach (var title in titles) title.Refresh(prefs);
            int games = titles.Count(t => t.Entry.IsGame), apps = titles.Count - games;
            Get<TextBlock>("CountText").Text = Count(games,"game") + "   ·   " + Count(apps,"app") + "   ·   " + Count(titles.Sum(t => t.Entry.Files.Count),"executable");
            BindCategory(previous);
        }
        void SetCategory(bool? games)
        {
            showGames = games;
            BindCategory(Selected);
        }
        void BindCategory(LibraryTitle previous)
        {
            var visible = showGames.HasValue ? titles.Where(t => t.Entry.IsGame == showGames.Value).ToList() : titles;
            string previousFile = previous == null ? null : previous.Entry.Files.FirstOrDefault();
            binding = true;
            try {
                list.ItemsSource = visible;
                list.SelectedItem = visible.FirstOrDefault(t => previous != null && String.Equals(t.Entry.Root, previous.Entry.Root, StringComparison.OrdinalIgnoreCase) && t.Name == previous.Name)
                    ?? visible.FirstOrDefault(t => previousFile != null && t.Entry.Files.Contains(previousFile,StringComparer.OrdinalIgnoreCase)) ?? visible.FirstOrDefault();
            } finally { binding = false; }
            Get<TextBlock>("EmptyCatalog").Text = showGames.HasValue
                ? (showGames.Value ? "No games in your catalog." : "No apps in your catalog.")
                : "No titles found. Add an installation folder to get started.";
            ShowSelection();
        }
        static string Count(int number, string noun)
        {
            string plural = noun.EndsWith("entry", StringComparison.Ordinal) ? noun.Substring(0,noun.Length - 1) + "ies" : noun + "s";
            return number + " " + (number == 1 ? noun : plural);
        }
        void ShowSelection()
        {
            var title = Selected; binding = true;
            try {
                Get<FrameworkElement>("Inspector").DataContext = title;
                Get<TextBlock>("SelectedName").Text = title == null ? "Select a title" : title.Name;
                Get<TextBlock>("SelectedKind").Text = title == null ? "" : title.Entry.IsGame ? "Game" : "Desktop app";
                var launch = Get<Button>("LaunchButton");
                launch.Content = title != null && title.Entry.IsGame ? "▶ Play" : "▶ Run";
                var choices = title == null ? new List<string>() : TitleLaunch.Candidates(title.Entry);
                launch.IsEnabled = title != null && (title.Entry.SteamInstall || choices.Count != 0);
                launch.ToolTip = title == null ? "Select a title" : title.Entry.SteamInstall ? "Launch through Steam" :
                    TitleLaunch.Primary(title.Entry,choices) ?? (choices.Count == 0 ? "No launchable executable in this group" : "Choose an executable to launch");
                group.ItemsSource = title == null ? null : PreferenceOption.For(title.Preference);
                group.SelectedValue = title == null ? null : title.Preference;
                files.ItemsSource = title == null ? null : title.Entry.Files.Select(p => new ExecutableRow(p,title.Entry.Root,LibraryTitle.FilePreference(prefs,p))).ToList();
            } finally { binding = false; }
            UpdateCommands();
        }
        void ReloadPreferences()
        {
            prefs = store.ReadPreferences();
            foreach (var title in titles) title.Refresh(prefs);
            ShowSelection();
        }
        void FilePreferenceChanged(object sender, SelectionChangedEventArgs args)
        {
            var picker = args.OriginalSource as ComboBox;
            if (binding || picker == null || !Equals(picker.Tag,"FilePreference") || (!picker.IsKeyboardFocusWithin && !picker.IsDropDownOpen)) return;
            var row = picker.DataContext as ExecutableRow;
            var option = picker.SelectedItem as PreferenceOption;
            if (row != null && Selected != null && Selected.Entry.Files.Contains(row.FullPath,StringComparer.OrdinalIgnoreCase) &&
                option != null && option.Enabled && option.Value != row.Value) SetPreference(new[]{row.FullPath},option.Value);
        }
        void FileButtonClicked(object sender, RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            if (button == null || !Equals(button.Tag,"RemoveFile")) return;
            var row = button.DataContext as ExecutableRow;
            if (row == null) return;
            try { RemoveManually(new[]{row.FullPath},"Remove " + row.FileName + "?", "Review the selected executable."); }
            catch (Exception ex) { ReportError(ex); }
        }
        void SetPreference(IEnumerable<string> paths, string preference)
        {
            try
            {
                var chosen = paths.ToArray();
                store.SetPreference(chosen,preference); ReloadPreferences();
                Status(PreferenceOption.LabelFor(preference) + " saved for " + Count(chosen.Length,"executable") + ". Relaunch the affected apps.");
            }
            catch (Exception ex) {
                try { ReloadPreferences(); } catch { ShowSelection(); }
                ReportError(ex);
            }
        }
        void AddFolder()
        {
            string path = FolderPicker.Choose(window);
            if (path != null) ImportFolder(path);
        }
        internal async void ImportFolder(string path)
        {
            addingFolder = true; UpdateCommands(); Status("Checking the selected folder…");
            try {
                var roots = await Task.Run(() => Catalog.ImportRoots(path));
                if (closed) return;
                if (roots.Length == 0) throw new IOException("Select an accessible app or game installation folder, or a Games library containing installations.");
                store.AddRoots(roots); pendingRoots.UnionWith(roots);
                if (scanning) Status("Folder added. It will be indexed after the current scan.");
                else RefreshCatalog();
            } catch (Exception ex) { ReportError(ex); }
            finally { addingFolder = false; if (!closed) UpdateCommands(); }
        }
        void LaunchSelected()
        {
            if (Selected == null) return;
            var title = Selected.Entry;
            var choices = TitleLaunch.Candidates(title);
            string primary = TitleLaunch.Primary(title,choices);
            if (title.SteamInstall || primary != null) { Run(title,primary); return; }
            var menu = new ContextMenu { PlacementTarget = Get<Button>("LaunchButton"), Placement = PlacementMode.Bottom };
            foreach (string path in choices) {
                string selectedPath = path;
                var item = new MenuItem {Header = path.Substring(title.Root.TrimEnd('\\').Length).TrimStart('\\'), ToolTip=path};
                item.Click += delegate { try { Run(title,selectedPath); } catch (Exception ex) { ReportError(ex); } };
                menu.Items.Add(item);
            }
            if (choices.Count > 0) menu.IsOpen = true;
        }
        static bool ArtworkFailure(Exception e)
        {
            return e is IOException || e is InvalidDataException || e is UnauthorizedAccessException ||
                e is System.Net.Http.HttpRequestException || e is OperationCanceledException || e is FormatException ||
                e is NotSupportedException || e is ArgumentException || e is InvalidOperationException;
        }
        void ArtworkMenu()
        {
            if (Selected==null || scanning || changingArt) return;
            var entry=Selected.Entry;
            var menu=new ContextMenu {PlacementTarget=Get<Button>("ArtworkButton"),Placement=PlacementMode.Bottom};
            var fetch=new MenuItem {Header="Fetch Steam hero"};
            fetch.Click+=delegate { ChangeArtwork(entry,0,null); };
            var useId=new MenuItem {Header="Use Steam app ID or store link…"};
            useId.Click+=delegate {
                var dialog=new Window {Owner=window,Title="Steam artwork for " + entry.Name,SizeToContent=SizeToContent.Height,
                    Width=Math.Min(400,SystemParameters.WorkArea.Width),ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
                var body=new StackPanel {Margin=new Thickness(15)};
                var input=new TextBox {Margin=new Thickness(0,6,0,10)};
                AutomationProperties.SetAutomationId(input,"ArtworkSource");
                var submit=new Button {Content="Fetch hero",IsDefault=true,IsEnabled=false,HorizontalAlignment=HorizontalAlignment.Right};
                AutomationProperties.SetAutomationId(submit,"FetchSource");
                var cancel=new Button {Content="Cancel",IsCancel=true,Margin=new Thickness(0,0,6,0)};
                var actions=new StackPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
                actions.Children.Add(cancel); actions.Children.Add(submit);
                input.TextChanged+=delegate {submit.IsEnabled=GameArtwork.ParseSource(input.Text)!=0;};
                submit.Click+=delegate {dialog.DialogResult=true;};
                body.Children.Add(new TextBlock {Text="Steam app ID or store link"}); body.Children.Add(input); body.Children.Add(actions);
                body.Background=(System.Windows.Media.Brush)window.FindResource("Surface");
                dialog.Foreground=(System.Windows.Media.Brush)window.FindResource("Ink"); dialog.Content=body;
                dialog.ContentRendered+=delegate {input.Focus();};
                if (dialog.ShowDialog()==true) ChangeArtwork(entry,GameArtwork.ParseSource(input.Text),null);
            };
            var local=new MenuItem {Header="Choose landscape image…"};
            local.Click+=delegate {
                var picker=new Microsoft.Win32.OpenFileDialog {Title="Choose hero artwork for " + entry.Name,Filter="Landscape images|*.jpg;*.jpeg;*.png"};
                if (picker.ShowDialog(window)==true) ChangeArtwork(entry,0,picker.FileName);
            };
            menu.Items.Add(fetch); menu.Items.Add(useId); menu.Items.Add(local); menu.IsOpen=true;
        }
        async void ChangeArtwork(TitleEntry selected,uint id,string local)
        {
            if (changingArt || scanning || checking) return;
            changingArt=true; UpdateCommands(); Status("Getting artwork for " + selected.Name + "…");
            try {
                var working=VisibleEntries(new[]{selected}).First();
                string result=await Task.Run(async () => {
                    if (local==null) return await artwork.Fetch(working,true,id);
                    artwork.Choose(working,local); return "Local hero saved.";
                });
                if (closed) return;
                var entries=VisibleEntries(titles.Select(t=>t.Entry));
                foreach (var entry in entries.Where(e=>String.Equals(e.Root,selected.Root,StringComparison.OrdinalIgnoreCase))) {
                    entry.HeroPath=working.HeroPath; entry.ArtPath=working.ArtPath;
                }
                Display(entries); await SaveSnapshot(entries); if (!closed) Status(selected.Name + " · " + result);
            } catch(Exception ex) { ReportError(ex); }
            finally { changingArt=false; if (!closed) { UpdateCommands(); if (pendingRoots.Count!=0) RefreshCatalog(); } }
        }
        void Run(TitleEntry title,string path)
        {
            using (var process = Process.Start(TitleLaunch.StartInfo(title,path))) { }
            Status("Launch requested for " + title.Name + ".");
        }
        void RemoveManually(IEnumerable<string> paths, string heading, string explanation)
        {
            var selectedPaths = paths.ToArray();
            if (!RemovalReview.Confirm(window, heading, explanation, selectedPaths, IsDark)) { Status("Removal canceled."); return; }
            store.RemoveEntries(selectedPaths);
            AfterRemoval();
            Status("Removed " + Count(selectedPaths.Length,"catalog entry") + ". Add the install folder to restore the catalog listing.");
        }
        void AfterRemoval()
        {
            Display(VisibleEntries(titles.Select(t => t.Entry)));
            // Durable exclusions already filter the saved snapshot at the next launch.
        }
        internal async void CheckBroken()
        {
            if (scanning || checking || closed) return;
            checking = true; UpdateCommands(); Status("Checking executable paths…");
            try
            {
                var paths = titles.SelectMany(t => t.Entry.Files).Concat(store.KnownPaths()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var missing = new List<string>(); int unavailable = 0;
                await Task.Run(() => {
                    foreach (string path in paths) {
                        var status = LibraryStore.Probe(path);
                        if (status == PathStatus.Missing) missing.Add(path);
                        else if (status == PathStatus.Unavailable) unavailable++;
                    }
                });
                if (closed) return;
                string skipped = unavailable == 0 ? "" : " " + Count(unavailable,"unavailable path") + " skipped.";
                if (missing.Count == 0) { Status("Checked " + Count(paths.Length,"executable") + ". No confirmed missing files." + skipped); return; }
                missing.Sort(StringComparer.OrdinalIgnoreCase);
                if (!RemovalReview.Confirm(window,"Remove broken entries?",Count(missing.Count,"executable") + (missing.Count == 1 ? " is" : " are") + " missing." + skipped,missing,IsDark))
                { Status("Check complete. Removal canceled." + skipped); return; }
                committing = true;
                Status("Rechecking and removing confirmed missing entries…");
                int removed = await Task.Run(() => store.RemoveBroken(missing));
                if (closed) return;
                AfterRemoval();
                string recovered = removed == missing.Count ? "" : " " + (missing.Count - removed) + " skipped after rechecking.";
                Status("Removed " + Count(removed,"broken entry") + "." + recovered + skipped);
            }
            catch (Exception ex) { ReportError(ex); }
            finally {
                committing = false; checking = false;
                if (closeAfterCommit) window.Close(); else if (!closed) UpdateCommands();
            }
        }
    }
}
