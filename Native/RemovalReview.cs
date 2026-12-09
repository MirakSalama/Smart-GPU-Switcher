using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SmartGpu
{
    internal static class RemovalReview
    {
        internal static bool Confirm(Window owner, string heading, string explanation, IEnumerable<string> paths, bool dark)
        {
            string[] files = paths.ToArray();
            if (files.Length == 0) return false;
            var dialog = new Window { Name = "RemovalReview", Title = heading, Owner = owner, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = Math.Min(610, SystemParameters.WorkArea.Width),
                Height = Math.Min(390, SystemParameters.WorkArea.Height), MinWidth = Math.Min(340, SystemParameters.WorkArea.Width),
                MinHeight = Math.Min(260, SystemParameters.WorkArea.Height), FontFamily = owner.FontFamily };
            dialog.Resources = new ResourceDictionary { MergedDictionaries = { owner.Resources } };
            dialog.SetResourceReference(Control.BackgroundProperty, "Surface");
            dialog.SetResourceReference(Control.ForegroundProperty, "Ink");
            var layout = new Grid { Margin = new Thickness(18) };
            foreach (var size in new[] {GridLength.Auto, GridLength.Auto, new GridLength(1,GridUnitType.Star), GridLength.Auto})
                layout.RowDefinitions.Add(new RowDefinition {Height = size});
            var title = new TextBlock { Text = heading, FontSize = 21, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            layout.Children.Add(title);
            var note = new TextBlock { Text = explanation + " This clears your GPU preference for the listed paths and removes them from the catalog. Your files stay on disk.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,12) };
            Grid.SetRow(note,1); layout.Children.Add(note);
            var list = new ListBox { ItemsSource = files, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("."));
            text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            text.SetValue(FrameworkElement.MarginProperty,new Thickness(5,3,5,3));
            list.ItemTemplate = new DataTemplate {VisualTree = text};
            list.SetResourceReference(Control.BackgroundProperty,"Raised");
            list.SetResourceReference(Control.ForegroundProperty,"Ink");
            list.SetResourceReference(Control.BorderBrushProperty,"Stroke");
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list,"Executable paths to remove");
            Grid.SetRow(list,2); layout.Children.Add(list);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,14,0,0) };
            var cancel = new Button { Name = "CancelRemoval", Content = "Cancel", IsCancel = true, IsDefault = true, MinWidth = 80 };
            var remove = new Button { Name = "ConfirmRemoval", Content = "Remove " + files.Length + (files.Length == 1 ? " entry" : " entries"),
                Margin = new Thickness(8,0,0,0), MinWidth = 100 };
            remove.SetResourceReference(FrameworkElement.StyleProperty,"DangerButton");
            remove.Click += delegate { dialog.DialogResult = true; };
            cancel.Click += delegate { dialog.DialogResult = false; };
            bar.Children.Add(cancel); bar.Children.Add(remove);
            Grid.SetRow(bar,3); layout.Children.Add(bar);
            dialog.Content = layout;
            dialog.ContentRendered += delegate { Keyboard.Focus(cancel); };
            NativeAppearance.Apply(dialog, dark);
            return dialog.ShowDialog() == true;
        }
    }
}
