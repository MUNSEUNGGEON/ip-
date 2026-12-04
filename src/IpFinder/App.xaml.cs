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
    internal bool WidgetMode { get; private set; }
    internal bool IsExiting { get; private set; }
    private DesktopWidget? widget;
    private MainWindow? workspace;
    private SingleInstanceService? singleInstance;
    internal string? PreferredAdapterId => widget?.AdapterId;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        int instanceCheck = Array.IndexOf(e.Args, "--instance-check");
        if (instanceCheck >= 0 && instanceCheck + 1 < e.Args.Length)
        {
            try
            {
                string scope = Guid.NewGuid().ToString("N");
                using var owner = new SingleInstanceService(scope);
                if (!owner.Acquire(false)) throw new InvalidOperationException("검증용 실행 잠금을 얻지 못했습니다.");
                var activated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                owner.Listen(() => activated.TrySetResult(true));
                await Task.Run(async () =>
                {
                    using var client = new SingleInstanceService(scope);
                    if (client.Acquire(false)) throw new InvalidOperationException("중복 실행이 차단되지 않았습니다.");
                    await client.ActivateExistingAsync();
                });
                await activated.Task.WaitAsync(TimeSpan.FromSeconds(5));
                File.WriteAllText(e.Args[instanceCheck + 1], "{\"Success\":true,\"SecondInstanceBlocked\":true,\"ActivationReceived\":true}");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                File.WriteAllText(e.Args[instanceCheck + 1], JsonSerializer.Serialize(new { Success = false, Error = ex.ToString() })); Shutdown(1);
            }
            return;
        }
        if (e.Args.Contains("--remove-startup"))
        {
            try { WidgetSettingsService.SetStartup(false); Shutdown(0); } catch { Shutdown(1); }
            return;
        }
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
        WidgetMode = !Demo || e.Args.Contains("--widget");
        if (WidgetMode)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!Demo)
            {
                try
                {
                    singleInstance = new();
                    if (!singleInstance.Acquire(e.Args.Contains("--elevated")))
                    {
                        await singleInstance.ActivateExistingAsync(); Shutdown(); return;
                    }
                    singleInstance.Listen(() => Dispatcher.BeginInvoke(new Action(OpenWorkspace)));
                }
                catch (Exception ex)
                {
                    MessageBox.Show("실행 중인 IP Finder에 연결하지 못했습니다.\n" + ex.Message, "IP Finder");
                    Shutdown(1); return;
                }
            }
            widget = new DesktopWidget();
            MainWindow = widget;
            ConfigureCapture(widget, e.Args, true);
            widget.Show();
            if (e.Args.Contains("--open")) OpenWorkspace();
        }
        else
        {
            workspace = new MainWindow();
            MainWindow = workspace;
            ConfigureCapture(workspace, e.Args, false);
            workspace.Show();
        }
    }

    internal void OpenWorkspace()
    {
        if (IsExiting) return;
        if (workspace is null)
        {
            workspace = new MainWindow();
            workspace.Closed += (_, _) => { workspace = null; if (IsExiting) Shutdown(); };
        }
        workspace.Show();
        if (workspace.WindowState == WindowState.Minimized) workspace.WindowState = WindowState.Normal;
        workspace.Activate();
        widget?.RefreshAddress();
    }
    internal void SelectWidgetAdapter(string id) => widget?.SelectAdapter(id);
    internal void RequestExit()
    {
        IsExiting = true;
        widget?.MarkExitPending();
        if (workspace is null) Shutdown();
        else { workspace.Show(); workspace.RequestApplicationExit(); }
    }
    private void ConfigureCapture(Window window, string[] args, bool captureWidget)
    {
        int capture = Array.IndexOf(args, "--capture");
        if (!Demo || capture < 0 || capture + 1 >= args.Length) return;
        window.ContentRendered += async (_, _) =>
        {
            try
            {
                await Task.Delay(400);
                if (captureWidget)
                {
                    OpenWorkspace();
                    var first = workspace ?? throw new InvalidOperationException("위젯에서 검색 창을 열지 못했습니다.");
                    first.CheckDemoUi(); first.Close();
                    if (first.IsVisible || !widget!.IsVisible || workspace != first) throw new InvalidOperationException("검색 창 숨김 / 위젯 유지 검증 실패");
                    OpenWorkspace();
                    if (workspace != first || !first.IsVisible) throw new InvalidOperationException("검색 창 재사용 검증 실패");
                    first.Close();
                    bool pinned = widget.Topmost; widget.Topmost = !pinned; widget.Topmost = pinned;
                }
                else if (workspace is not null)
                {
                    workspace.CheckDemoUi();
                    if (args.Contains("--demo-settings")) workspace.ShowSettingsPreview();
                    if (args.Contains("--demo-add")) workspace.ShowAdditionPreview();
                }
                await Dispatcher.InvokeAsync(() =>
                {
                    window.UpdateLayout();
                    var root = (FrameworkElement)window.Content;
                    var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    var drawing = new DrawingVisual();
                    using (var context = drawing.RenderOpen())
                        context.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    bitmap.Render(drawing);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    string path = Path.GetFullPath(args[capture + 1]); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var file = File.Create(path); encoder.Save(file);
                }, DispatcherPriority.Render);
                if (captureWidget) RequestExit(); else window.Close();
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.GetFullPath(args[capture + 1]) + ".error.txt", ex.ToString());
                IsExiting = true; Shutdown(1);
            }
        };
    }
    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        singleInstance?.Dispose();
        base.OnExit(e);
    }
}
