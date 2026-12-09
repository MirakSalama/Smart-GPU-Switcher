using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SmartGpu
{
    public static class NativeAppearance
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        private static Color ColorValue(string value)
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }

        private static void BrushPair(Window window, bool dark, string key, string lightValue, string darkValue, Color highContrast)
        {
            Color color = SystemParameters.HighContrast ? highContrast : ColorValue(dark ? darkValue : lightValue);
            SolidColorBrush brush = new SolidColorBrush(color);
            brush.Freeze();
            window.Resources[key] = brush;
        }

        public static void Apply(Window window, bool dark)
        {
            Color surface = SystemColors.WindowColor, ink = SystemColors.WindowTextColor;
            Color border = SystemColors.ActiveBorderColor, highlight = SystemColors.HighlightColor;
            BrushPair(window, dark, "Base", "#EEF3F3", "#111719", surface);
            BrushPair(window, dark, "Glass", "#E8EFF4F4", "#E910171A", surface);
            BrushPair(window, dark, "Surface", "#FAFCFC", "#192125", surface);
            BrushPair(window, dark, "Raised", "#FFFFFF", "#222B2F", surface);
            BrushPair(window, dark, "Stroke", "#B9C8C9", "#3D4A4E", border);
            BrushPair(window, dark, "SoftStroke", "#D7E2E1", "#2D393D", border);
            BrushPair(window, dark, "Ink", "#15282A", "#ECF3F2", ink);
            BrushPair(window, dark, "Muted", "#4C656A", "#ABBDC1", ink);
            BrushPair(window, dark, "Accent", "#056548", "#96EBCB", ink);
            BrushPair(window, dark, "AccentSurface", "#D1EDE4", "#25443A", surface);
            BrushPair(window, dark, "OnMark", "#103F31", "#123629", SystemColors.HighlightTextColor);
            BrushPair(window, dark, "Mark", "#A7E5CC", "#96EBCB", highlight);
            BrushPair(window, dark, "Danger", "#9F3430", "#F3AAA2", ink);
            BrushPair(window, dark, "Discrete", "#5548A4", "#C5BDFE", ink);
            BrushPair(window, dark, "Integrated", "#216D50", "#94E0BA", ink);
            BrushPair(window, dark, "Mixed", "#805713", "#F0CA87", ink);
            BrushPair(window, dark, "Badge", "#C8F5FBF8", "#C320352D", surface);
            BrushPair(window, dark, "HeroText", "#FFFFFF", "#FFFFFF", ink);
            Color headStart = SystemParameters.HighContrast ? surface : ColorValue(dark ? "#192B2B" : "#E3F1EB");
            Color headEnd = SystemParameters.HighContrast ? surface : ColorValue(dark ? "#26463B" : "#BFDCD1");
            window.Resources["HeadStart"] = headStart;
            window.Resources["HeadEnd"] = headEnd;
            window.Resources["ArtStart"] = SystemParameters.HighContrast ? surface : ColorValue(dark ? "#263B47" : "#395C68");
            window.Resources["ArtEnd"] = SystemParameters.HighContrast ? surface : ColorValue(dark ? "#29493E" : "#477C66");
            window.Resources["HeroShade"] = SystemParameters.HighContrast ? surface : ColorValue("#D0101A1C");
            WindowInteropHelper interop = new WindowInteropHelper(window);
            if (interop.Handle != IntPtr.Zero) { ApplyBackdrop(window, dark); return; }
            EventHandler ready = null;
            ready = delegate { window.SourceInitialized -= ready; ApplyBackdrop(window, dark); };
            window.SourceInitialized += ready;
        }

        private static void ApplyBackdrop(Window window, bool dark)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            HwndSource source = HwndSource.FromHwnd(handle);
            if (source == null || source.CompositionTarget == null) return;
            try
            {
                int darkFrame = dark && !SystemParameters.HighContrast ? 1 : 0;
                DwmSetWindowAttribute(handle, 20, ref darkFrame, sizeof(int));
                int backdrop = SystemParameters.HighContrast ? 1 : 2; // DWMSBT_NONE or DWMSBT_MAINWINDOW.
                int result = DwmSetWindowAttribute(handle, 38, ref backdrop, sizeof(int));
                bool mica = result >= 0 && backdrop == 2;
                int extent = mica ? -1 : 0;
                Margins margins = new Margins { Left = extent, Right = extent, Top = extent, Bottom = extent };
                mica = DwmExtendFrameIntoClientArea(handle, ref margins) >= 0 && mica;
                if (mica)
                {
                    source.CompositionTarget.BackgroundColor = Colors.Transparent;
                    window.Background = Brushes.Transparent;
                    return;
                }
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            window.SetResourceReference(Window.BackgroundProperty, "Base");
            source.CompositionTarget.BackgroundColor = ((SolidColorBrush)window.Resources["Base"]).Color;
        }
    }
}
