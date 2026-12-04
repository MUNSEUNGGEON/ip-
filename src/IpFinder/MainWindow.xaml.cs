using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using IpFinder.Core;
using IpFinder.Services;
using Microsoft.Win32;

namespace IpFinder;

public partial class MainWindow : Window
{
    private readonly WindowsNetwork network = new();
    private readonly ObservableCollection<DeviceResult> devices = [];
    private readonly ObservableCollection<NetworkProfile> profiles = [];
    private CancellationTokenSource? scanCancellation;
    private bool busy, closeRequested, allowClose;
    private bool applicationExitRequested;
    internal void RequestApplicationExit() { applicationExitRequested = true; Close(); }
    private AdapterInfo? SelectedAdapter => AdapterCombo.SelectedItem as AdapterInfo;

    public MainWindow()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = devices;
        ProfilesList.ItemsSource = profiles;
        var view = CollectionViewSource.GetDefaultView(devices);
        view.SortDescriptions.Add(new(nameof(DeviceResult.SortAddress), ListSortDirection.Ascending));
        view.Filter = row => row is DeviceResult d && (string.IsNullOrWhiteSpace(FilterBox.Text) ||
            $"{d.Address} {d.HostName} {d.Mac} {d.Method} {d.DeviceType}".Contains(FilterBox.Text, StringComparison.OrdinalIgnoreCase));
        devices.CollectionChanged += (_, _) => { EmptyState.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed; ResultCountLabel.Text = $"장비 {devices.Count(d => !d.IsLocal)}개 · 내 PC {devices.Count(d => d.IsLocal)}개"; };
        if (App.Demo) LoadDemo();
        else
        {
            RefreshAdapters();
            try { foreach (var profile in SettingsService.LoadProfiles()) profiles.Add(profile); }
            catch (Exception ex) { Log("프로필 파일을 읽지 못했습니다: " + ex.Message); }
        }
        bool admin = WindowsNetwork.IsAdministrator;
        ElevateButton.Visibility = admin || App.Demo ? Visibility.Collapsed : Visibility.Visible;
        PrivilegeLabel.Text = App.Demo ? "화면 미리보기 · 예시 데이터" : admin ? "관리자 권한으로 실행 중" : "일반 권한 · 같은 대역 검색 가능";
        if (App.Demo) FooterText.Text = "미리보기 · 모든 주소와 장비는 예시입니다";
        else FooterText.Text = $"IP Finder {typeof(App).Assembly.GetName().Version?.ToString(3)}  /  IPv4 LAN 유틸리티";
        Log(App.Demo ? "화면 미리보기 모드 — 실제 네트워크 작업 없음" : "프로그램 시작. 자동 추가 IP는 검색 종료 시 삭제합니다.");
    }

    private void LoadDemo()
    {
        AdapterCombo.ItemsSource = new[] { new AdapterInfo("demo", 4, "Ethernet", "Intel Ethernet Controller · 유선 네트워크", true, false,
            new[] { new AdapterAddress("192.168.10.20", 24), new AdapterAddress("192.168.0.20", 24) }, "192.168.10.1", new[] { "192.168.10.1" }, "12-34-56-78-9A-BC") };
        AdapterCombo.SelectedIndex = 0;
        SubnetBox.Text = "192.168.0.0/24";
        devices.Add(new("192.168.0.1", "Gateway", "00-1A-2B-3C-4D-01", 1, "ICMP 응답"));
        devices.Add(new("192.168.0.31", "TEST-DEVICE-01", "00-1A-2B-3C-4D-31", 2, "ICMP 응답"));
        devices.Add(new("192.168.0.32", "TEST-DEVICE-02", "00-1A-2B-3C-4D-32", 3, "ICMP 응답"));
        devices.Add(new("192.168.0.45", "—", "00-1A-2B-3C-4D-45", null, "ARP 확인"));
        devices.Add(new("192.168.0.20", "MY-PC", "12-34-56-78-9A-BC", null, "로컬 등록", true));
        ScanState.Text = "검색 완료 · 장비 4개 · 내 PC 1개 · 임시 IP 192.168.0.254 삭제 완료";
        ScanProgressBar.Value = 100;
        LastScanLabel.Text = "최근 검색 14:32";
        profiles.Add(new("사무실", false, "192.168.10.20", "255.255.255.0", "192.168.10.1", "192.168.10.1", ""));
        profiles.Add(new("자동 DHCP", true, "", "", "", "", ""));
    }

    internal void CheckDemoUi()
    {
        if (!App.Demo) return;
        FilterBox.Text = "192.168.0.31";
        if (CollectionViewSource.GetDefaultView(devices).Cast<object>().Count() != 1) throw new InvalidOperationException("결과 필터 검증 실패");
        FilterBox.Clear();
        var demoAdapters = ((IEnumerable<AdapterInfo>)AdapterCombo.ItemsSource).ToArray();
        string requestedSubnet = SubnetBox.Text;
        SetAdapters(demoAdapters.Select(a => a with { Description = a.Description + " · 새로 고침" }).ToArray());
        if (SubnetBox.Text != requestedSubnet) throw new InvalidOperationException("새로 고침 후 검색 대역 보존 검증 실패");
        SetAdapters(demoAdapters);
        FilterBox.Text = "내 PC";
        if (CollectionViewSource.GetDefaultView(devices).Cast<object>().Count() != 1) throw new InvalidOperationException("내 PC 검색 결과 구분 검증 실패");
        FilterBox.Clear();
        LocalIpCombo.SelectedIndex = 1;
        if (LocalIpCombo.SelectedItem is not AdapterAddress selected || selected.Address != "192.168.0.20" || !DeleteIpButton.IsEnabled) throw new InvalidOperationException("삭제할 IP 선택 검증 실패");
        LocalIpCombo.SelectedIndex = 0;
        if (ReadScanOptions() != new ScanOptions()) throw new InvalidOperationException("기본 검색 설정 검증 실패");
        ConcurrencyCombo.SelectedIndex = 2; TimeoutCombo.SelectedIndex = 0; ArpCheck.IsChecked = false;
        if (ReadScanOptions() != new ScanOptions(64, 350, false)) throw new InvalidOperationException("검색 속도 설정 검증 실패");
        ConcurrencyCombo.SelectedIndex = 1; TimeoutCombo.SelectedIndex = 1; ArpCheck.IsChecked = true;
        DhcpRadio.IsChecked = true;
        if (StaticFields.IsEnabled) throw new InvalidOperationException("DHCP 입력 모드 검증 실패");
        StaticRadio.IsChecked = true;
        if (!StaticFields.IsEnabled) throw new InvalidOperationException("고정 IP 입력 모드 검증 실패");
        OperationCombo.SelectedIndex = 1;
        if (DhcpRadio.IsEnabled || GatewayFields.IsEnabled || DnsFields.IsEnabled || (string)ApplyButton.Content != "IP 추가") throw new InvalidOperationException("IP 추가 모드 검증 실패");
        OperationCombo.SelectedIndex = 0;
        if (!DhcpRadio.IsEnabled || !GatewayFields.IsEnabled || !DnsFields.IsEnabled) throw new InvalidOperationException("IP 변경 모드 복귀 검증 실패");
        ShowView("profiles");
        if (ProfilesView.Visibility != Visibility.Visible || SearchView.Visibility != Visibility.Collapsed) throw new InvalidOperationException("프로필 화면 검증 실패");
        ShowView("logs");
        if (LogsView.Visibility != Visibility.Visible) throw new InvalidOperationException("기록 화면 검증 실패");
        ShowView("search");
        ShowView("settings");
        if (SettingsView.Visibility != Visibility.Visible || SearchView.Visibility != Visibility.Collapsed) throw new InvalidOperationException("IP 설정 탭 검증 실패");
        ShowView("search");
        UpdateLayout();
    }

    internal void ShowAdditionPreview()
    {
        if (!App.Demo) return;
        ShowView("settings");
        OperationCombo.SelectedIndex = 1;
        IpBox.Text = "192.168.2.20";
        UpdateLayout();
    }

    internal void ShowSettingsPreview()
    {
        if (App.Demo) { ShowView("settings"); UpdateLayout(); }
    }

    private void RefreshAdapters()
    {
        string? id = SelectedAdapter?.Id ?? ((App)Application.Current).PreferredAdapterId;
        try
        {
            var adapters = WindowsNetwork.GetAdapters();
            SetAdapters(adapters, id);
            if (adapters.Count == 0) StatusText.Text = "IPv4 네트워크 어댑터를 찾지 못했습니다.";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void SetAdapters(IReadOnlyList<AdapterInfo> adapters, string? preferredId = null)
    {
        string? previousId = SelectedAdapter?.Id;
        string requestedSubnet = SubnetBox.Text;
        AdapterCombo.ItemsSource = adapters;
        AdapterCombo.SelectedItem = adapters.FirstOrDefault(a => a.Id == (previousId ?? preferredId)) ?? adapters.FirstOrDefault();
        if (previousId is not null && SelectedAdapter?.Id == previousId)
            SubnetBox.Text = requestedSubnet;
    }

    private void Adapter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedAdapter is not { } adapter || IpBox is null) return;
        OperationCombo.SelectedIndex = 0;
        LocalIpCombo.ItemsSource = adapter.Addresses;
        LocalIpCombo.SelectedIndex = adapter.Addresses.Count > 0 ? 0 : -1;
        SidebarAdapter.Text = "● " + adapter.Name;
        if (((App)Application.Current).WidgetMode) ((App)Application.Current).SelectWidgetAdapter(adapter.Id);
        SidebarAddress.Text = adapter.AddressSummary;
        AdapterDescription.Text = adapter.Description;
        ConnectionLabel.Text = adapter.IsUp ? "● 연결됨" : "○ 연결 안 됨";
        ConnectionLabel.Foreground = (Brush)new BrushConverter().ConvertFromString(adapter.IsUp ? "#208257" : "#758198")!;
        AddressLabel.Text = adapter.AddressSummary + (adapter.Dhcp ? "  ·  DHCP" : "  ·  고정 IP");
        var address = adapter.Addresses.FirstOrDefault(a => a.Preferred) ?? adapter.Addresses.FirstOrDefault();
        IpBox.Text = address?.Address ?? "";
        MaskBox.Text = address?.Mask ?? "255.255.255.0";
        GatewayBox.Text = adapter.Gateway;
        Dns1Box.Text = adapter.Dns.FirstOrDefault() ?? "";
        Dns2Box.Text = adapter.Dns.Skip(1).FirstOrDefault() ?? "";
        DhcpRadio.IsChecked = adapter.Dhcp;
        StaticRadio.IsChecked = !adapter.Dhcp;
        if (address is not null && address.Prefix is >= 20 and <= 30)
            SubnetBox.Text = Ipv4Subnet.Parse($"{address.Address}/{address.Prefix}").ToString();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (busy) { scanCancellation?.Cancel(); ScanButton.IsEnabled = false; ScanState.Text = "중지 요청 · 진행 중인 응답 대기 및 임시 IP 정리 중…"; return; }
        if (App.Demo) { DemoMessage(); return; }
        try
        {
            var adapter = SelectedAdapter ?? throw new InvalidOperationException("검색할 네트워크 어댑터를 먼저 선택하세요.");
            var subnet = Ipv4Subnet.Parse(SubnetBox.Text);
            if (network.HasPendingCleanup) throw new InvalidOperationException("남은 임시 IP를 먼저 정리하세요.");
            SubnetBox.Text = subnet.ToString();
            bool autoAdd = AutoAddCheck.IsChecked == true, resolve = ResolveCheck.IsChecked == true;
            var options = ReadScanOptions();
            var elapsed = Stopwatch.StartNew();
            devices.Clear(); FilterBox.Clear(); ScanProgressBar.Value = 0;
            scanCancellation = new();
            SetBusy(true, true);
            Log($"양끝 병렬 검색 시작 · {adapter.Name} · {subnet} · 동시 {options.MaxConcurrency}개 · ICMP {options.TimeoutMs}ms · ARP {(options.IncludeArp ? "켬" : "끔")} · 자동 추가 {(autoAdd ? "켬" : "끔")}");
            var progress = new Progress<ScanProgress>(p =>
            {
                ScanProgressBar.Value = p.Total == 0 ? 0 : p.Completed * 100.0 / p.Total;
                ScanState.Text = p.Message;
                if (p.Completed == 0) Log(p.Message);
            });
            var resultProgress = new Progress<DeviceResult>(d => devices.Add(d));
            var summary = await new ScanCoordinator(network).ScanAsync(adapter, subnet, autoAdd, resolve, resultProgress, progress, scanCancellation.Token, options);
            // Flush queued Progress callbacks before the final status is shown.
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            string cleanup = summary.TemporaryAddress is null ? "기존 IP 사용" : $"임시 IP {summary.TemporaryAddress} 삭제 완료";
            ScanState.Text = $"{(summary.Cancelled ? "검색 중지" : "검색 완료")} · 장비 {summary.Found - summary.LocalFound}개 · 내 PC {summary.LocalFound}개 · {elapsed.Elapsed.TotalSeconds:F1}초 · {cleanup}";
            Log(ScanState.Text);
            if (!options.IncludeArp)
                Log("ARP 확인이 꺼져 있습니다. ICMP 응답이 없는 장비를 찾으려면 ‘ARP / MAC 확인’을 켜고 다시 검색하세요.");
            LastScanLabel.Text = $"최근 검색 {DateTime.Now:HH:mm}";
            StatusText.Text = "● " + ScanState.Text;
        }
        catch (Exception ex) { ScanState.Text = "검색을 완료하지 못했습니다. 작업 기록을 확인하세요."; ShowError(ex); }
        finally
        {
            scanCancellation?.Dispose(); scanCancellation = null;
            SetBusy(false);
            CleanupButton.Visibility = network.HasPendingCleanup ? Visibility.Visible : Visibility.Collapsed;
            if (closeRequested) FinishClose();
        }
    }

    private void SetBusy(bool value, bool searching = false)
    {
        busy = value;
        AdapterCombo.IsEnabled = !value; RefreshButton.IsEnabled = !value;
        SettingsForm.IsEnabled = !value; SubnetBox.IsEnabled = !value;
        AutoAddCheck.IsEnabled = !value; ResolveCheck.IsEnabled = !value;
        ConcurrencyCombo.IsEnabled = !value; TimeoutCombo.IsEnabled = !value; ArpCheck.IsEnabled = !value;
        SettingsNav.IsEnabled = !value; ProfilesNav.IsEnabled = !value; LogsNav.IsEnabled = !value;
        ScanButton.Content = value && searching ? "검색 중지" : "검색 시작";
        ScanButton.IsEnabled = !value || searching;
        ExportButton.IsEnabled = !value; ElevateButton.IsEnabled = !value; CleanupButton.IsEnabled = !value;
        DeleteIpButton.IsEnabled = !value && LocalIpCombo.SelectedItem is AdapterAddress { CanDelete: true };
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (ResultsGrid?.ItemsSource is not null) CollectionViewSource.GetDefaultView(devices).Refresh();
    }
    private ScanOptions ReadScanOptions() => new(
        int.Parse(((ComboBoxItem)ConcurrencyCombo.SelectedItem).Content.ToString()!),
        int.Parse(((ComboBoxItem)TimeoutCombo.SelectedItem).Tag.ToString()!), ArpCheck.IsChecked == true);
    private void Refresh_Click(object sender, RoutedEventArgs e) { if (App.Demo) return; RefreshAdapters(); }
    private void LocalIp_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DeleteIpButton is null) return;
        DeleteIpButton.IsEnabled = !busy && LocalIpCombo.SelectedItem is AdapterAddress { CanDelete: true };
        if (LocalIpCombo.SelectedItem is AdapterAddress address && !AddingIp) { IpBox.Text = address.Address; MaskBox.Text = address.Mask; }
    }
    private async void DeleteIp_Click(object sender, RoutedEventArgs e)
    {
        if (App.Demo) { DemoMessage(); return; }
        bool attempted = false;
        try
        {
            var adapter = SelectedAdapter ?? throw new InvalidOperationException("어댑터를 먼저 선택하세요.");
            var address = LocalIpCombo.SelectedItem as AdapterAddress ?? throw new InvalidOperationException("삭제할 내 PC IP를 선택하세요.");
            LocalAddressDeletion.Validate(adapter, address);
            if (network.HasPendingCleanup) throw new InvalidOperationException("검색용 임시 IP를 먼저 정리하세요.");
            if (!WindowsNetwork.IsAdministrator) throw new InvalidOperationException("IP 삭제에는 관리자 권한이 필요합니다. 상단의 ‘관리자 실행’을 누르세요.");
            if (MessageBox.Show(this, $"어댑터: {adapter.Name}\n삭제 IP: {address.Address}/{address.Prefix}\n\n이 IP를 현재 설정과 재부팅 후 설정에서 삭제합니다.\n해당 IP를 사용하는 연결은 끊어질 수 있습니다.\n마지막 IP를 삭제해도 DHCP로 자동 전환하지 않습니다.\n\n선택한 IP를 삭제할까요?", "내 PC IP 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            SetBusy(true); attempted = true;
            Log($"IP 삭제 시작 · {adapter.Name} · {address.Address}/{address.Prefix}");
            await SettingsService.DeleteAsync(adapter, address);
            StatusText.Text = $"● {address.Address} 삭제 완료"; Log(StatusText.Text);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { if (attempted) RefreshAdapters(); SetBusy(false); if (closeRequested) FinishClose(); }
    }
    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (StaticFields is null) return;
        bool dhcp = DhcpRadio.IsChecked == true;
        StaticFields.IsEnabled = !dhcp;
        SettingsNote.Text = dhcp ? "IP와 DNS를 모두 자동 할당으로 변경합니다. DHCP 서버가 없는 환경에서는 주소를 받지 못할 수 있습니다." : "선택한 내 PC 어댑터에 적용합니다.\n적용 시 관리자 권한이 필요합니다.";
    }

    private bool AddingIp => OperationCombo.SelectedIndex == 1;
    private void Operation_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ApplyButton is null) return;
        bool adding = AddingIp;
        if (adding) StaticRadio.IsChecked = true;
        DhcpRadio.IsEnabled = !adding;
        GatewayFields.IsEnabled = !adding;
        DnsFields.IsEnabled = !adding;
        ApplyButton.Content = adding ? "IP 추가" : "설정 적용";
        if (adding) SettingsNote.Text = "기존 IP·게이트웨이·DNS를 유지하고 IP를 추가합니다. 재부팅 후에도 유지되며 검색 후 자동 삭제하지 않습니다.";
        else Mode_Changed(this, new RoutedEventArgs());
    }

    private NetworkProfile ReadProfile(string name = "") => new(name, !AddingIp && DhcpRadio.IsChecked == true,
        IpBox.Text.Trim(), MaskBox.Text.Trim(), AddingIp ? "" : GatewayBox.Text.Trim(), AddingIp ? "" : Dns1Box.Text.Trim(), AddingIp ? "" : Dns2Box.Text.Trim(), AddingIp);

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (App.Demo) { DemoMessage(); return; }
        try
        {
            var adapter = SelectedAdapter ?? throw new InvalidOperationException("어댑터를 먼저 선택하세요.");
            bool adding = AddingIp;
            var profile = ReadProfile();
            if (adding) profile = profile with { Dhcp = false, Gateway = "", Dns1 = "", Dns2 = "" };
            ProfileValidation.Validate(profile);
            if (network.HasPendingCleanup) throw new InvalidOperationException("임시 IP를 먼저 정리하세요.");
            if (!WindowsNetwork.IsAdministrator) throw new InvalidOperationException("상단의 ‘관리자 실행’을 눌러 다시 실행하세요.");
            string details = adding ? $"추가 IP: {profile.Address}\n마스크: {profile.Mask}\n\n기존 IP·DHCP·게이트웨이·DNS는 유지합니다.\n추가한 IP는 재부팅 후에도 유지합니다." : profile.Dhcp ? "IP 및 DNS 자동 할당(DHCP)" : $"IP: {profile.Address}\n마스크: {profile.Mask}\n게이트웨이: {(profile.Gateway.Length == 0 ? "없음" : profile.Gateway)}\nDNS: {(profile.Dns1.Length == 0 ? "자동" : profile.Dns1 + " " + profile.Dns2)}";
            string operation = adding ? "IP 추가" : "네트워크 설정 적용";
            string notice = adding ? (adapter.Dhcp ? "DHCP와 고정 IP의 공존 옵션을 활성화합니다." : "") : "기존 고정 IP와 게이트웨이를 교체하며 연결이 잠시 끊길 수 있습니다.";
            if (MessageBox.Show(this, $"{adapter.Name}\n\n{details}\n\n{notice}", operation, MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
            SetBusy(true);
            StatusText.Text = operation + " 중…";
            Log($"{operation} 시작 · {adapter.Name} · {(profile.Dhcp ? "DHCP" : profile.Address)}");
            if (adding) await SettingsService.AddAsync(adapter, profile);
            else await SettingsService.ApplyAsync(adapter, profile);
            RefreshAdapters();
            StatusText.Text = adding ? $"● {profile.Address} 추가 완료 · 기존 IP 및 네트워크 설정 유지" : profile.Dhcp ? "● DHCP와 DNS 자동 설정 완료 · 주소 할당에는 시간이 걸릴 수 있습니다." : "● 고정 IP 설정 적용 및 확인 완료";
            Log(StatusText.Text);
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); if (closeRequested) FinishClose(); }
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (App.Demo) { DemoMessage(); return; }
        try
        {
            var profile = ReadProfile(); ProfileValidation.Validate(profile);
            string? name = PromptName(); if (name is null) return;
            var existing = profiles.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && MessageBox.Show(this, "같은 이름의 프로필을 덮어쓸까요?", "프로필 저장", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var updated = profiles.Where(p => p != existing).Append(profile with { Name = name }).ToList();
            SettingsService.SaveProfiles(updated);
            profiles.Clear(); foreach (var item in updated) profiles.Add(item);
            Log($"프로필 저장 · {name}"); StatusText.Text = $"● ‘{name}’ 프로필 저장 완료";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private string? PromptName()
    {
        var input = new TextBox { Margin = new(0,12,0,18), MaxLength = 60 };
        var button = new Button { Content = "저장", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Width = 90 };
        var panel = new StackPanel { Margin = new(22) };
        panel.Children.Add(new TextBlock { Text = "프로필 이름 (예: 사무실, 장비 시험실)" }); panel.Children.Add(input); panel.Children.Add(button);
        var dialog = new Window { Owner = this, Title = "프로필 저장", Width = 400, Height = 210, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel, FontFamily = FontFamily };
        button.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private void LoadProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not NetworkProfile p) return;
        OperationCombo.SelectedIndex = p.AddIp ? 1 : 0;
        IpBox.Text = p.Address; MaskBox.Text = p.Mask; GatewayBox.Text = p.Gateway; Dns1Box.Text = p.Dns1; Dns2Box.Text = p.Dns2;
        DhcpRadio.IsChecked = !p.AddIp && p.Dhcp; StaticRadio.IsChecked = p.AddIp || !p.Dhcp;
        ShowView("settings"); StatusText.Text = $"● ‘{p.Name}’ 불러옴 · 아직 어댑터에 적용하지 않았습니다.";
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (App.Demo) { DemoMessage(); return; }
        if (ProfilesList.SelectedItem is not NetworkProfile p) return;
        if (MessageBox.Show(this, $"‘{p.Name}’ 프로필을 삭제할까요?", "프로필 삭제", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { SettingsService.SaveProfiles(profiles.Where(item => item != p)); profiles.Remove(p); Log($"프로필 삭제 · {p.Name}"); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (devices.Count == 0) { StatusText.Text = "저장할 검색 결과가 없습니다."; return; }
        var dialog = new SaveFileDialog { Filter = "CSV 파일 (*.csv)|*.csv", FileName = $"IP검색_{DateTime.Now:yyyyMMdd_HHmmss}.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
            // Prefix spreadsheet formula characters in network-provided host names.
            static string Safe(string value) => value.Length > 0 && "=+-@\t\r\n".Contains(value[0]) ? "'" + value : value;
            var lines = new List<string> { "IP 주소,구분,호스트명,MAC 주소,지연,확인 방식" };
            foreach (var d in devices.OrderBy(d => d.SortAddress)) lines.Add(string.Join(",", new[] { d.Address, d.DeviceType, d.HostName, d.Mac, d.LatencyText, d.Method }.Select(v => Csv(Safe(v)))));
            File.WriteAllLines(dialog.FileName, lines, new UTF8Encoding(true)); Log($"CSV 저장 · {dialog.FileName}");
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Cleanup_Click(object sender, RoutedEventArgs e)
    {
        try { SetBusy(true); await network.CleanupAsync(); StatusText.Text = "● 임시 IP 삭제 완료"; Log(StatusText.Text); }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); CleanupButton.Visibility = network.HasPendingCleanup ? Visibility.Visible : Visibility.Collapsed; if (closeRequested) FinishClose(); }
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string path = Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 찾을 수 없습니다.");
            if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("게시된 IpFinder.exe를 관리자 권한으로 실행하세요.");
            if (network.HasPendingCleanup) throw new InvalidOperationException("남은 임시 IP를 먼저 정리한 뒤 관리자 권한으로 실행하세요.");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "runas", Arguments = "--elevated --open" });
            ((App)Application.Current).RequestExit();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { StatusText.Text = "관리자 권한 실행을 취소했습니다."; }
        catch (Exception ex) { ShowError(ex); }
    }

    private void SearchNav_Click(object sender, RoutedEventArgs e) => ShowView("search");
    private void SettingsNav_Click(object sender, RoutedEventArgs e) => ShowView("settings");
    private void ProfilesNav_Click(object sender, RoutedEventArgs e) => ShowView("profiles");
    private void LogsNav_Click(object sender, RoutedEventArgs e) => ShowView("logs");
    private void ShowView(string view)
    {
        SearchView.Visibility = view == "search" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;
        ProfilesView.Visibility = view == "profiles" ? Visibility.Visible : Visibility.Collapsed;
        LogsView.Visibility = view == "logs" ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = view == "profiles" ? "설정 프로필" : view == "logs" ? "작업 기록" : "IP 검색 및 변경";
        foreach (var (button, key) in new[] { (SearchNav, "search"), (SettingsNav, "settings"), (ProfilesNav, "profiles"), (LogsNav, "logs") })
        {
            button.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(key == view ? "#EDF3FF" : "#FFFFFF"));
            button.Foreground = (Brush)FindResource(key == view ? "Accent" : "Ink");
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (allowClose) return;
        if (((App)Application.Current).WidgetMode && !applicationExitRequested)
        {
            e.Cancel = true; Hide(); return;
        }
        if (busy)
        {
            e.Cancel = true; closeRequested = true; scanCancellation?.Cancel();
            StatusText.Text = "진행 중인 작업과 임시 IP 정리가 끝나면 종료합니다…";
        }
        else if (network.HasPendingCleanup)
        {
            e.Cancel = true; closeRequested = true; Cleanup_Click(this, new RoutedEventArgs());
        }
    }

    private void FinishClose()
    {
        closeRequested = false;
        if (network.HasPendingCleanup)
        {
            StatusText.Text = "임시 IP가 남아 있어 종료를 보류했습니다. ‘임시 IP 정리’를 다시 실행하세요.";
            return;
        }
        allowClose = true; Close();
    }
    private void Log(string text) { LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {text}\n"); LogBox.ScrollToEnd(); }
    private void ShowError(Exception ex) { Log("오류 · " + ex.Message); StatusText.Text = "● " + ex.Message.Split('\n')[0]; MessageBox.Show(this, ex.Message, "작업 확인", MessageBoxButton.OK, MessageBoxImage.Warning); }
    private void DemoMessage() => MessageBox.Show(this, "미리보기 모드에서는 실제 네트워크를 변경하거나 검색하지 않습니다. 프로그램을 일반 실행해 사용하세요.", "화면 미리보기");
}
