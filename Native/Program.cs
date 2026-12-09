using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Markup;

namespace SmartGpu
{
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            bool first;
            using (var single = new Mutex(true, @"Local\SmartGpuSwitcher.Catalog.v1", out first))
            {
                if (!first)
                {
                    MessageBox.Show("Smart GPU Switcher is already open in this session.", "Smart GPU Switcher");
                    return 0;
                }
                try
                {
                    var app = new Application();
                    var store = new LibraryStore();
                    Window window = LoadWindow();
                    var shell = new LibraryWindow(window, store);
                    window.ContentRendered += delegate { shell.Start(); };
                    return app.Run(window);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.GetBaseException().Message, "Smart GPU Switcher", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

        internal static Window LoadWindow()
        {
            using (Stream layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("SmartGpu.MainWindow.xaml"))
            {
                var window = (Window)XamlReader.Load(layout);
                Rect work = SystemParameters.WorkArea;
                window.MinWidth = Math.Min(window.MinWidth, work.Width);
                window.MinHeight = Math.Min(window.MinHeight, work.Height);
                window.Width = Math.Min(window.Width, work.Width);
                window.Height = Math.Min(window.Height, work.Height);
                return window;
            }
        }
    }
}
