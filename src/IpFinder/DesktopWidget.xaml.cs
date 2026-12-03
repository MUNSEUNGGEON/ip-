using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using IpFinder.Core;
using IpFinder.Services;

namespace IpFinder;

public partial class DesktopWidget : Window
{
    private WidgetPreferences preferences;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private bool started;
    private App OwnerApp => (App)Application.Current;
    internal string? AdapterId => preferences.AdapterId;
    public DesktopWidget()
    {
        InitializeComponent();
        preferences = App.Demo ? new() : WidgetSettingsService.Load();
        Topmost = preferences.KeepOnTop;
        refreshTimer.Tick += (_, _) => RefreshAddress();
        Closed += (_, _) => refreshTimer.Stop();
    }
    private void Widget_Loaded(object sender, RoutedEventArgs e)
    {
        if (started) return;
        started = true;
        WidgetPositionService.Restore(this, preferences);
        RefreshAddress();
        if (!App.Demo) refreshTimer.Start();
    }
    internal void RefreshAddress()
    {
        if (App.Demo)
        {
            AdapterText.Text = "Ethernet · 사무실"; AddressText.Text = "192.168.10.20"; DetailText.Text = "고정 IP · /24 · 클릭하면 설정 열기"; return;
        }
        try
        {
            var adapters = WindowsNetwork.GetAdapters();
            var nic = adapters.FirstOrDefault(a => a.Id == preferences.AdapterId) ?? adapters.FirstOrDefault(a => a.IsUp) ?? adapters.FirstOrDefault();
            AdapterText.Text = nic?.Name ?? "네트워크 어댑터 없음";
            ConnectionText.Text = nic?.IsUp == true ? "● 연결됨" : "○ 연결 안 됨";
            ConnectionText.Foreground = new SolidColorBrush(nic?.IsUp == true ? Color.FromRgb(25,134,96) : Color.FromRgb(145,124,75));
            var address = nic?.Addresses.FirstOrDefault(a => a.Preferred) ?? nic?.Addresses.FirstOrDefault();
            AddressText.Text = address?.Address ?? "IPv4 주소 없음";
            DetailText.Text = nic is null ? "클릭하면 네트워크 설정 열기" : $"{(nic.Dhcp ? "자동 DHCP" : "고정 IP")} · /{address?.Prefix.ToString() ?? "—"}" + (nic.Addresses.Count > 1 ? $" · 추가 IP {nic.Addresses.Count - 1}개" : "");
        }
        catch (Exception) { AddressText.Text = "조회할 수 없음"; DetailText.Text = "검색 · IP 설정에서 확인하세요"; }
    }
    internal void SelectAdapter(string id)
    {
        preferences = preferences with { AdapterId = id };
        SavePreferences(); RefreshAddress();
    }
    private void SavePreferences()
    {
        if (App.Demo) return;
        try { preferences = WidgetPositionService.Capture(this, preferences); WidgetSettingsService.Save(preferences); }
        catch (Exception ex) { DetailText.Text = "위젯 설정 저장 실패"; DetailText.ToolTip = ex.Message; }
    }
    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindButton(source)) return;
        if (e.ClickCount == 2) { OwnerApp.OpenWorkspace(); return; }
        try { DragMove(); WidgetPositionService.Restore(this, WidgetPositionService.Capture(this, preferences)); SavePreferences(); }
        catch (InvalidOperationException) { }
    }
    private static bool FindButton(DependencyObject element)
    {
        for (DependencyObject? node = element; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node)) if (node is Button) return true;
        return false;
    }
    private void OpenWorkspace(object sender, RoutedEventArgs e) => OwnerApp.OpenWorkspace();
    private void ShowMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "검색 · IP 설정 열기" }; open.Click += (_, _) => OwnerApp.OpenWorkspace(); menu.Items.Add(open);
        var pin = new MenuItem { Header = "항상 위에 표시", IsCheckable = true, IsChecked = Topmost };
        pin.Click += (_, _) => { Topmost = pin.IsChecked; SavePreferences(); }; menu.Items.Add(pin);
        var startup = new MenuItem { Header = "Windows 시작 시 자동 실행", IsCheckable = true, IsEnabled = !App.Demo };
        try { startup.IsChecked = !App.Demo && WidgetSettingsService.StartsWithWindows; } catch { startup.IsEnabled = false; }
        startup.Click += (_, _) =>
        {
            try { WidgetSettingsService.SetStartup(startup.IsChecked); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "자동 실행 설정"); }
        };
        menu.Items.Add(startup);
        var reset = new MenuItem { Header = "위치 초기화" }; reset.Click += (_, _) => { preferences = preferences with { Left = null, Top = null }; WidgetPositionService.Restore(this, preferences); SavePreferences(); }; menu.Items.Add(reset);
        menu.Items.Add(new Separator());
        var exit = new MenuItem { Header = "IP Finder 완전 종료" }; exit.Click += (_, _) => OwnerApp.RequestExit(); menu.Items.Add(exit);
        menu.PlacementTarget = MenuButton; menu.IsOpen = true;
    }
    internal void MarkExitPending() { DetailText.Text = "검색 중지 및 임시 IP 정리 후 종료합니다…"; }
    private void Widget_Closing(object? sender, CancelEventArgs e)
    {
        if (!OwnerApp.IsExiting) { e.Cancel = true; Dispatcher.BeginInvoke(new Action(OwnerApp.RequestExit)); }
        else SavePreferences();
    }
}
