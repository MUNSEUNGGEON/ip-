using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using IpFinder.Services;

namespace IpFinder;

public partial class App : Application
{
    public static bool Demo { get; private set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int diagnose = Array.IndexOf(e.Args, "--diagnose");
        if (diagnose >= 0 && diagnose + 1 < e.Args.Length)
        {
            try
            {
                int count = WindowsNetwork.GetAdapters().Count;
                long? latency = NativeNetwork.Echo("127.0.0.1", "127.0.0.1");
                if (latency is null) throw new InvalidOperationException("Loopback ICMP did not reply.");
                File.WriteAllText(e.Args[diagnose + 1], JsonSerializer.Serialize(new { Success = true, AdapterCount = count, LoopbackLatency = latency, NetworkSettingsModified = false }));
                Shutdown(0);
            }
            catch (Exception ex) { File.WriteAllText(e.Args[diagnose + 1], JsonSerializer.Serialize(new { Success = false, Error = ex.Message })); Shutdown(1); }
            return;
        }
        Demo = e.Args.Contains("--demo");
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        int capture = Array.IndexOf(e.Args, "--capture");
        if (Demo && capture >= 0 && capture + 1 < e.Args.Length)
        {
            window.ContentRendered += async (_, _) =>
            {
                await Task.Delay(600);
                await Dispatcher.InvokeAsync(() =>
                {
                    window.UpdateLayout();
                    window.CheckDemoUi();
                    if (e.Args.Contains("--demo-add")) window.ShowAdditionPreview();
                    var root = (FrameworkElement)window.Content;
                    var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string path = Path.GetFullPath(e.Args[capture + 1]);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var file = File.Create(path);
                    encoder.Save(file);
                }, DispatcherPriority.Render);
                window.Close();
            };
        }
    }
}
