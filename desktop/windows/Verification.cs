using System;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace ProxyPortManager
{
    // Only --verify uses the launching test runner's private stdin/stdout.
    // Exercise the actual window, menu handlers and shutdown path without stealing focus.
    internal static class Verification
    {
        public static void Report(string action, int worker, int core, string detail)
        {
            Console.WriteLine(new JavaScriptSerializer().Serialize(new { action, worker, core, detail }));
            Console.Out.Flush();
        }

        public static async void Attach(Window window, Forms.ContextMenuStrip menu)
        {
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -15000;
            window.Top = -15000;
            while (true)
            {
                var command = await Task.Run(() => Console.ReadLine());
                switch (command)
                {
                    case "tray-open": menu.Items[0].PerformClick(); break;
                    case "tray-exit": menu.Items[4].PerformClick(); return;
                    case "probe": Click(window, "Probe"); break;
                    case "toggle": Click(window, "Toggle"); break;
                    case "minimize": Click(window, "ToTray"); break;
                    case "capture": Capture(window); break;
                    default: window.Close(); return;
                }
            }
        }

        static void Click(Window window, string name)
        {
            var button = (Button)window.FindName(name);
            if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        static void Capture(Window window)
        {
            window.UpdateLayout();
            var body = (FrameworkElement)window.Content;
            var image = new RenderTargetBitmap((int)body.ActualWidth, (int)body.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(body);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var file = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "profile", "verify.png")))
                encoder.Save(file);
            Report("captured", 0, 0, "");
        }
    }
}
