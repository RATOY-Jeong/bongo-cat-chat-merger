using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BongoChat;

public static class HeaderLayoutTests
{
    static int checks;
    static void Check(bool value, string description) { if (!value) throw new Exception(description); Console.WriteLine("PASS " + description); checks++; }
    static void Layout(Grid root, double height) { root.Measure(new Size(420, height)); root.Arrange(new Rect(0, 0, 420, height)); root.UpdateLayout(); }
    static void Capture(Grid root, string path, int height)
    {
        Layout(root, height);
        var bitmap = new RenderTargetBitmap(420, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(path)) encoder.Save(file);
    }
    [STAThread] public static int Main(string[] args)
    {
        try
        {
            AppStorage.Root = Path.GetFullPath(args[0]); Directory.CreateDirectory(AppStorage.Root);
            TabletCompatibility.Configure();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (string language in new[] { "ko", "en", "ja" })
            {
                File.WriteAllText(AppStorage.PathFor("header-layout.txt"), "collapsed");
                var window = new ChatWindow(true, null, true, language);
                var root = (Grid)window.Content;
                var settings = (Grid)root.FindName("HeaderSettings");
                var toggle = (Button)root.FindName("HeaderToggle");
                var composer = (TextBox)root.FindName("Composer");
                var scroll = (ScrollViewer)root.FindName("Scroll");
                var pin = (CheckBox)root.FindName("Pin"); bool? pinned = pin.IsChecked;
                composer.Text = "입력 중인 draft 日本語"; composer.Select(2, 4);
                Layout(root, 744); double collapsedViewport = scroll.ActualHeight;
                Check(settings.Visibility == Visibility.Collapsed && toggle.IsVisible == false && window.MinHeight == 480,
                    language + " compact layout loads without raising the window minimum");
                // IsVisible is false for an offscreen window. Visibility and layout verify the actual affordance.
                Check(toggle.Visibility == Visibility.Visible && toggle.ActualWidth > 60 && toggle.ActualHeight >= 24,
                    language + " expand button remains laid out when settings are hidden");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(root, 744);
                Check(settings.Visibility == Visibility.Visible && collapsedViewport - scroll.ActualHeight > 150,
                    language + " folding releases over 150 pixels for chat at the same window size");
                Check(composer.Text == "입력 중인 draft 日本語" && composer.SelectionStart == 2 && composer.SelectionLength == 4 && pin.IsChecked == pinned,
                    language + " toggling preserves the editor selection and existing options");
                Check((string)toggle.Content == UiText.Get(language, "설정 접기 ▴"), language + " expanded label is localized");
                Capture(root, AppStorage.PathFor("expanded-" + language + ".png"), 744);
                var reopened = new ChatWindow(true, null, true, language);
                Check(((Grid)((Grid)reopened.Content).FindName("HeaderSettings")).Visibility == Visibility.Visible,
                    language + " expanded choice survives reopening"); reopened.Close();
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                typeof(ChatWindow).GetField("updateShowNotice", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, true);
                typeof(ChatWindow).GetMethod("RefreshUpdateLabels", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
                Layout(root, 520);
                Point editor = composer.TransformToAncestor(root).Transform(new Point(0, 0));
                Check(window.MinHeight == 520 && scroll.ActualHeight >= 100 && editor.Y + composer.ActualHeight <= 520,
                    language + " small layout retains a readable chat viewport and editor with an update notice");
                Check((string)toggle.Content == UiText.Get(language, "설정 펼치기 ▾"), language + " collapsed label is localized");
                Capture(root, AppStorage.PathFor("compact-" + language + ".png"), 520);
                reopened = new ChatWindow(true, null, false, language);
                Check(((Grid)((Grid)reopened.Content).FindName("HeaderSettings")).Visibility == Visibility.Collapsed,
                    language + " collapsed preference also survives reopening in light mode"); reopened.Close(); window.Close();
            }
            Console.WriteLine("All " + checks + " header layout checks passed."); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
