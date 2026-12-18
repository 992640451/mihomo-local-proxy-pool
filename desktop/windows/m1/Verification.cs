using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        string fixtureSource;
        void VerifyDialog(Window dialog, StackPanel fields, Button save)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = dialog.Top = -15000;
            dialog.ShowActivated = false;
            dialog.ContentRendered += delegate {
                var elements = Controls(fields).ToArray();
                var inputs = elements.OfType<TextBox>().ToArray();
                if (fixtureSource != null)
                {
                    inputs[0].Text = "离线测试";
                    inputs[1].Text = fixtureSource;
                }
                else
                {
                    inputs[0].Text = (FirstPort + 76).ToString();
                    inputs[1].Text = "本机测试 1";
                    elements.OfType<ListBox>().First().SelectedIndex = 0;
                    elements.OfType<Button>().First(b => b.Content as string == "添加所选")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (dialog.IsVisible) dialog.DialogResult = false;
            };
        }

        // A private harness for the packaged WPF build, never attached to the user's profile.
        async void VerifyLoop()
        {
            var json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
            var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
            while (true)
            {
                Console.WriteLine(json.Serialize(new { state,
#if M7
                    displayedVersion = Find<TextBlock>("Version").Text,
#endif
                    worker = session == null ? 0 : session.WorkerPid,
                    notice = Find<System.Windows.Controls.TextBlock>("Notice").Text }));
                var line = await Task.Run(() => input.ReadLine());
                if (line == null || line == "close") { MainWindow.Close(); return; }
                if (line.StartsWith("form "))
                {
                    fixtureSource = line == "form pool" ? null : line.Substring(5);
                    page = fixtureSource == null ? 1 : 2;
                    Render();
                    ((Button)toolbar.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (busy) await Task.Delay(20);
                }
                else if (line.StartsWith("capture "))
                {
                    page = Int32.Parse(line.Substring(8));
                    Render();
                    MainWindow.UpdateLayout();
                    var content = (FrameworkElement)MainWindow.Content;
                    var image = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96,96, PixelFormats.Pbgra32);
                    image.Render(content);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using (var file = File.Create(Path.Combine(directory,"page-" + page + ".png"))) png.Save(file);
                }
                else await Send(json.DeserializeObject(line));
            }
        }
    }
}
