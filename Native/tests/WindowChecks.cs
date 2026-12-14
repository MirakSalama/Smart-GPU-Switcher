using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SmartGpu;

// Run with /main:WindowChecks and the same embedded XAML as the shipping executable.
internal static class WindowChecks
{
    sealed class NoArtwork : System.Net.Http.HttpMessageHandler
    {
        protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request,System.Threading.CancellationToken cancel)
        {
            return System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) {Content=new System.Net.Http.StringContent("{\"items\":[]}")});
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string className,string caption);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wparam,IntPtr lparam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr desktop);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartInfo
    {
        public int size;
        public string reserved, desktop, title;
        public int x,y,width,height,xChars,yChars,fill,flags;
        public short show, reservedCount;
        public IntPtr reservedPtr, input, output, error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Child { public IntPtr process, thread; public int processId, threadId; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcess(string app, StringBuilder command, IntPtr processAttrs, IntPtr threadAttrs, bool inherit, int flags,
        IntPtr env, string dir, ref StartInfo startup, out Child process);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr handle, uint millis);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr handle, out int code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr handle, int code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int n = 0; n < VisualTreeHelper.GetChildrenCount(parent); n++)
        {
            var child = VisualTreeHelper.GetChild(parent, n);
            if (child is T) yield return (T)child;
            foreach (var descendant in Visuals<T>(child)) yield return descendant;
        }
    }
    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    static void WaitFor(Func<bool> condition, string reason)
    {
        var time = Stopwatch.StartNew();
        do { Pump(); if (condition()) return; Thread.Sleep(8); } while (time.ElapsedMilliseconds < 6000);
        throw new TimeoutException(reason);
    }
    static void Click(Button button)
    {
        Check(button.IsEnabled && button.IsVisible, "Button unavailable: " + button.Name + " " + button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button)); Pump();
    }
    static T Named<T>(Window w, string name) where T : class { return (T)w.FindName(name); }
    static string VisibleChoice(ComboBox combo)
    {
        combo.ApplyTemplate(); combo.UpdateLayout();
        return String.Join(" | ", Visuals<TextBlock>(combo).Where(t => t.IsVisible).Select(t => t.Text));
    }
    static string[] Sorted(IEnumerable<string> paths) { return paths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray(); }
    static void Review(Window owner, Button button, string[] paths, bool agree, Action whileOpen = null)
    {
        bool answered = false;
        Exception failure = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += delegate {
            var dialog = owner.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.Name == "RemovalReview" && w.IsVisible);
            if (dialog == null) return;
            timer.Stop();
            try
            {
                dialog.UpdateLayout();
                var list = Visuals<ListBox>(dialog).Single();
                Check(Sorted(list.Items.Cast<string>()).SequenceEqual(Sorted(paths)), "Unexpected removal review paths.");
                var buttons = Visuals<Button>(dialog).ToArray();
                var cancel = buttons.Single(b => b.Name == "CancelRemoval");
                var yes = buttons.Single(b => b.Name == "ConfirmRemoval");
                Check(cancel.IsDefault && cancel.IsCancel && !yes.IsDefault, "Cancellation should be the default.");
                Check((string)yes.Content == "Remove " + paths.Length + (paths.Length == 1 ? " entry" : " entries"), "Incorrect confirmation count.");
                if (whileOpen != null) whileOpen();
                var answer = agree ? yes : cancel;
                answer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, answer));
            }
            catch (Exception e) { failure = e; if (dialog.IsVisible) dialog.DialogResult = false; }
            finally { answered = true; }
        };
        timer.Start();
        try { Click(button); WaitFor(() => answered, "Removal review was never shown."); }
        finally { timer.Stop(); }
        if (failure != null) throw failure;
    }
    static TitleEntry Group(string name, bool game, params string[] paths)
    {
        return new TitleEntry {Name = name, Root = Path.GetDirectoryName(paths[0]), Files = paths.ToList(), IsGame = game, IconPath = paths[0]};
    }
    static byte[] IconPixels(ImageSource source)
    {
        var bitmap = new FormatConvertedBitmap((BitmapSource)source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }
    static void CheckNetworkViews(Window window, LibraryWindow shell, ListBox list)
    {
        string samples = Environment.GetEnvironmentVariable("SMARTGPU_NETWORK_ICON_EXE");
        if (String.IsNullOrWhiteSpace(samples)) return;
        var paths = samples.Split(Path.PathSeparator);
        var generic = IconPixels(Catalog.Icon(null));
        Named<RadioButton>(window, "AllFilter").IsChecked = true;
        shell.Display(paths.Select(path => Group(Path.GetFileName(path), true, path)).ToList());
        var initial = list.Items.Cast<LibraryTitle>().Select(t => t.Icon).ToArray();
        foreach (string view in new[] { "GridButton", "ListButton" })
        {
            Click(Named<Button>(window, view));
            for (int i = 0; i < paths.Length; i++)
            {
                var title = (LibraryTitle)list.Items[i];
                list.ScrollIntoView(title);
                window.UpdateLayout();
                WaitFor(() => title.Icon != initial[i], "Network icon did not load for " + title.Name);
                var item = list.ItemContainerGenerator.ContainerFromIndex(i);
                Check(Visuals<Image>(item).Any(img => img.IsVisible && img.Source == title.Icon) &&
                    !IconPixels(title.Icon).SequenceEqual(generic), view + " showed a generic icon for " + title.Name);
            }
        }
    }
    static void Exercise(Window window, LibraryStore store, RegistryKey key, string temp)
    {
        string game = Path.Combine(temp,"game.exe"), launcher = Path.Combine(temp,"launcher.exe"),
            tool = Path.Combine(temp,"tool.exe"), missing = Path.Combine(temp,"gone.exe"), recovered = Path.Combine(temp,"recovered.exe");
        foreach (var path in new[]{game,launcher,tool}) File.WriteAllText(path,"fixture");
        key.SetValue(game,"Other=keep;GpuPreference=2;");
        key.SetValue(launcher,"GpuPreference=1;Flag=preserve;");
        key.SetValue(tool,"GpuPreference=2;HDR=preserve;");
        key.SetValue(missing,"GpuPreference=1;Unrelated=keep;");
        key.SetValue(recovered,"GpuPreference=2;");
        var groups = new List<TitleEntry>{Group("Test game",true,game,launcher),Group("Test tool",false,tool),Group("Recovered app",false,missing,recovered)};
        store.Remember(groups.SelectMany(t => t.Files));
        var scanGate = new ManualResetEventSlim(true);
        var shell = new LibraryWindow(window,store,Path.Combine(temp,"snapshot.xml"), () => {
            if (!scanGate.Wait(5000)) throw new TimeoutException("Fixture scan did not resume.");
            var builder = new Catalog.Builder(new string[0],store.HiddenPaths());
            builder.Manual(store.ManualRoots());
            return groups.Concat(builder.Finish()).ToList();
        },new GameArtwork(Path.Combine(temp,"artwork"),new System.Net.Http.HttpClient(new NoArtwork())));
        var raw = key.GetValueNames().ToDictionary(p => p, p => (string)key.GetValue(p));
        shell.Display(groups); Pump(); window.UpdateLayout();
        var list = Named<ListBox>(window,"TitleList");
        var rows = Named<ItemsControl>(window,"FileList");
        var group = Named<ComboBox>(window,"GroupPicker");
        Func<string,Button> button = name => Named<Button>(window,name);
        Func<string,string> preference = path => store.GetPreference(path);
        Func<string,string> text = name => Named<TextBlock>(window,name).Text;
        Func<string,ComboBox> file = path => Visuals<ComboBox>(rows).Single(p => ((ExecutableRow)p.DataContext).FullPath == path);
        Func<string,Button> removeFile = path => Visuals<Button>(rows).Single(b => Equals(b.Tag,"RemoveFile") && ((ExecutableRow)b.DataContext).FullPath == path);
        Action<string> select = name => { list.SelectedItem = list.Items.Cast<LibraryTitle>().Single(t => t.Name == name); Pump(); window.UpdateLayout(); };
        Check(list.Items.Count == 3 && rows.Items.Count == 2 && text("SelectedName") == "Test game", "Initial selected title/tree.");
        Check(button("LaunchButton").Content.ToString().Contains("Play"),"Play on games.");
        var gamesFilter = Named<RadioButton>(window,"GamesFilter");
        var appsFilter = Named<RadioButton>(window,"AppsFilter");
        gamesFilter.IsChecked = true; Pump();
        Check(list.Items.Count == 1 && text("SelectedName") == "Test game", "Games filter and inspector.");
        Click(button("ListButton"));
        appsFilter.IsChecked = true; Pump();
        Check(list.Items.Count == 2 && text("SelectedName") == "Test tool", "Apps filter in list view.");
        shell.Display(groups); Click(button("GridButton"));
        Check(list.Items.Count == 2 && appsFilter.IsChecked == true, "Category survived refresh and view switch.");
        shell.Display(groups.Take(1).ToList()); Pump();
        Check(list.Items.Count == 0 && rows.Items.Count == 0 && !button("RemoveTitleButton").IsEnabled, "Empty category clears inspector.");
        shell.Display(groups); Named<RadioButton>(window,"AllFilter").IsChecked = true;
        select("Test game");
        var card = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
        Check(list.Items.Count == 3 && card.ActualWidth > card.ActualHeight * 1.9, "All titles and landscape cards.");
        double originalWidth = window.Width;
        foreach (double width in new[] {window.MinWidth, originalWidth}) {
            window.Width = width; Pump(); window.UpdateLayout();
            var container = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0);
            var art = Visuals<Border>(container).Single(b => b.Background is ImageBrush);
            Check(((ImageBrush)art.Background).Stretch == Stretch.UniformToFill &&
                Math.Abs(art.ActualHeight - art.ActualWidth * 215 / 460) <= 2, "Edge-to-edge Steam header at width " + width);
        }
        var filterRight = appsFilter.TranslatePoint(new Point(appsFilter.ActualWidth,0),window).X;
        Check(filterRight < button("GridButton").TranslatePoint(new Point(0,0),window).X, "Filter fits beside view controls.");
        Check((string)group.SelectedValue == "mixed" && VisibleChoice(group).Contains("Mixed preferences"), "Mixed label: " + VisibleChoice(group));
        Check(VisibleChoice(file(game)).Contains("High performance") && VisibleChoice(file(launcher)).Contains("Power saving"), "Per-file closed choice labels.");
        select("Test tool"); select("Test game");
        Click(button("ListButton")); Check(Equals(button("ListButton").Tag,"Active") && list.ItemTemplate == window.FindResource("ListCard"), "List view.");
        Click(button("GridButton")); Check(Equals(button("GridButton").Tag,"Active") && list.ItemTemplate == window.FindResource("GridCard"), "Grid view.");
        Click(button("ThemeButton")); Check(store.Theme == "light" && button("ThemeButton").Content.ToString().Contains("Dark mode"), "Theme control.");
        Check(raw.Count == key.GetValueNames().Length && raw.All(pair => (string)key.GetValue(pair.Key) == pair.Value), "Viewing or binding changed the GPU registry.");
        group.IsDropDownOpen = true; Pump();
        var mixedOption = (ComboBoxItem)group.ItemContainerGenerator.ContainerFromIndex(0);
        Check(mixedOption != null && !mixedOption.IsEnabled, "Mixed placeholder is disabled.");
        group.SelectedValue = "discrete"; group.IsDropDownOpen = false; Pump();
        Check(preference(game) == "discrete" && preference(launcher) == "discrete" && VisibleChoice(group).Contains("High performance"), "Group assignment.");
        var editFile = file(launcher); editFile.IsDropDownOpen = true; Pump(); editFile.SelectedValue = "integrated"; editFile.IsDropDownOpen = false; Pump();
        Check(preference(game) == "discrete" && preference(launcher) == "integrated" && VisibleChoice(group).Contains("Mixed preferences"), "File override and mixed title.");
        Click(button("UndoButton"));
        Check(preference(launcher) == "discrete" && VisibleChoice(file(launcher)).Contains("High performance"), "Undo changed selected file.");
        Review(window,button("RemoveTitleButton"),new[]{game,launcher},false,() => Check(store.HiddenPaths().Length == 0,"Removed before consent."));
        Check(rows.Items.Count == 2 && store.HiddenPaths().Length == 0 && preference(launcher) == "discrete","Cancel title removal.");
        Review(window,removeFile(launcher),new[]{launcher},true); Pump();
        Check(rows.Items.Count == 1 && list.Items.Count == 3 && ((ExecutableRow)rows.Items[0]).FullPath == game &&
            (string)key.GetValue(launcher) == "Flag=preserve;" && File.ReadAllText(launcher) == "fixture","Remove only the reviewed file entry.");
        select("Test tool");
        Review(window,button("RemoveTitleButton"),new[]{tool},true); Pump();
        Check(list.Items.Count == 2 && File.Exists(tool) && (string)key.GetValue(tool) == "HDR=preserve;","Remove reviewed title.");
        var scan = button("ScanButton");
        Review(window,scan,new[]{missing,recovered},false);
        WaitFor(() => scan.IsEnabled,"Cancelled scan did not finish.");
        Check(!store.HiddenPaths().Contains(missing) && preference(missing) == "integrated" && preference(recovered) == "discrete","Cancel broken-entry cleanup.");
        Review(window,scan,new[]{missing,recovered},true,() => File.WriteAllText(recovered,"restored while reviewing"));
        WaitFor(() => scan.IsEnabled,"Confirmed scan did not finish.");
        select("Recovered app");
        Check(rows.Items.Count == 1 && ((ExecutableRow)rows.Items[0]).FullPath == recovered &&
            (string)key.GetValue(missing) == "Unrelated=keep;" && preference(recovered) == "discrete" &&
            File.Exists(game) && File.Exists(recovered) && text("StatusText").Contains("1 skipped after rechecking"),"Cleanup rechecked recovered file and kept remaining rows.");
        Click(scan); WaitFor(() => scan.IsEnabled,"Empty broken scan did not finish.");
        Check(text("StatusText").Contains("No confirmed missing files"),"Clean scan result.");
        bool pickerOpened = false;
        var watcher = new DispatcherTimer {Interval = TimeSpan.FromMilliseconds(100)};
        watcher.Tick += delegate {
            IntPtr dialog = FindWindow("#32770","Add an app, game or games library folder");
            if (dialog == IntPtr.Zero) return;
            pickerOpened = true; watcher.Stop(); PostMessage(dialog,0x10,IntPtr.Zero,IntPtr.Zero);
        };
        watcher.Start(); Click(button("AddButton")); watcher.Stop();
        Check(pickerOpened && store.ManualRoots().Length == 0,"Native folder picker opens and cancels without changes.");
        string imported = Path.Combine(temp,"Imported app"), probe = Path.Combine(imported,"LaunchFixture.exe");
        Directory.CreateDirectory(imported); File.Copy(Assembly.GetExecutingAssembly().Location,probe);
        gamesFilter.IsChecked = true;
        scanGate.Reset();
        Click(button("RefreshButton"));
        Check(button("AddButton").IsEnabled,"Folder import remains available during refresh.");
        shell.ImportFolder(imported);
        WaitFor(() => store.ManualRoots().Contains(imported),"Folder selection was lost during refresh.");
        scanGate.Set();
        WaitFor(() => text("SelectedName") == "Imported app" && text("StatusText").Contains("Folder indexed"),"New folder was not revealed after import.");
        Check(store.ManualRoots().Contains(imported) && button("LaunchButton").Content.ToString().Contains("Run"),"Folder persistence and app Run button.");
        Environment.SetEnvironmentVariable("SMARTGPU_CHECK_LAUNCH",probe);
        try { Click(button("LaunchButton")); WaitFor(() => File.Exists(Path.Combine(imported,"launched.txt")),"Run did not launch the imported fixture."); }
        finally { Environment.SetEnvironmentVariable("SMARTGPU_CHECK_LAUNCH",null); }
        CheckNetworkViews(window, shell, list);
    }
    static int RunOnPrivateDesktop(string id)
    {
        string temp = Path.Combine(Path.GetTempPath(),"SmartGpuWindowChecks-" + id);
        string keyName = @"Software\SmartGpuWindowChecks-" + id;
        Exception issue = null;
        using (var key = Registry.CurrentUser.CreateSubKey(keyName))
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = Program.LoadWindow();
            window.ShowInTaskbar = false; window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -16000; window.Top = -16000;
            window.Show();
            app.Dispatcher.BeginInvoke(new Action(() => {
                try { Exercise(window,new LibraryStore(temp,Registry.CurrentUser,keyName),key,temp); }
                catch (Exception ex) { issue = ex; }
                finally { window.Close(); app.Shutdown(); }
            }));
            app.Run();
        }
        if (issue != null) { File.WriteAllText(Path.Combine(temp,"error.txt"),issue.ToString()); return 1; }
        return 0;
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (String.Equals(Environment.GetEnvironmentVariable("SMARTGPU_CHECK_LAUNCH"),Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase)) {
            File.WriteAllText(Path.Combine(Environment.CurrentDirectory,"launched.txt"),"Started"); return 0;
        }
        Guid guid;
        if (args.Length == 2 && args[0] == "--private-desktop" && Guid.TryParseExact(args[1],"N",out guid)) return RunOnPrivateDesktop(args[1]);
        string id = Guid.NewGuid().ToString("N"), desktopName = "SmartGpuWindowChecks-" + id;
        string temp = Path.Combine(Path.GetTempPath(),desktopName), keyName = @"Software\" + desktopName;
        IntPtr desktop = CreateDesktop(desktopName,IntPtr.Zero,IntPtr.Zero,0,0x00cf,IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        Child child = new Child();
        try
        {
            Directory.CreateDirectory(temp);
            var start = new StartInfo {size = Marshal.SizeOf(typeof(StartInfo)), desktop = desktopName};
            string exe = Assembly.GetExecutingAssembly().Location;
            var command = new StringBuilder("\"" + exe + "\" --private-desktop " + id);
            if (!CreateProcess(exe,command,IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,null,ref start,out child))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (WaitForSingleObject(child.process,25000) != 0)
            {
                TerminateProcess(child.process,1); WaitForSingleObject(child.process,2000);
                throw new TimeoutException("WPF fixture timed out on its private desktop.");
            }
            int exitCode;
            if (!GetExitCodeProcess(child.process,out exitCode) || exitCode != 0)
            {
                string log = Path.Combine(temp,"error.txt");
                throw new Exception(File.Exists(log) ? File.ReadAllText(log) : "Private desktop fixture exit code " + exitCode);
            }
            Console.WriteLine("Window checks passed for the native folder picker, import during refresh, Run, categories, GPU preferences, display modes and removal confirmations.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            if (child.process != IntPtr.Zero) CloseHandle(child.process);
            if (child.thread != IntPtr.Zero) CloseHandle(child.thread);
            CloseDesktop(desktop);
            Registry.CurrentUser.DeleteSubKeyTree(keyName,false);
            var imported = Path.Combine(temp,"Imported app");
            if (Directory.Exists(imported)) { File.Delete(Path.Combine(imported,"launched.txt")); File.Delete(Path.Combine(imported,"LaunchFixture.exe")); Directory.Delete(imported); }
            foreach (var file in new[]{"game.exe","launcher.exe","tool.exe","recovered.exe","catalog.xml","error.txt","snapshot.xml"}) File.Delete(Path.Combine(temp,file));
            Directory.Delete(temp);
        }
    }
}
