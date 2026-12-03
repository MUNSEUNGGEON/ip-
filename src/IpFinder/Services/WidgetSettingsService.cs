using System.IO;
using System.Text.Json;
using IpFinder.Core;
using Microsoft.Win32;

namespace IpFinder.Services;

internal static class WidgetSettingsService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "IpFinderDesktopWidget";
    private static string SettingsPath => Path.Combine(SettingsService.DataDirectory, "widget.json");
    internal static WidgetPreferences Load()
    {
        try { return File.Exists(SettingsPath) ? JsonSerializer.Deserialize<WidgetPreferences>(File.ReadAllText(SettingsPath)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    internal static void Save(WidgetPreferences preferences)
    {
        Directory.CreateDirectory(SettingsService.DataDirectory);
        string temp = SettingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(preferences));
        File.Move(temp, SettingsPath, true);
    }
    internal static bool StartsWithWindows
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(RunName) is string value && OwnsCommand(value); }
    }
    private static bool OwnsCommand(string value) => Environment.ProcessPath is string path && value.StartsWith('"' + path + '"', StringComparison.OrdinalIgnoreCase);
    internal static void SetStartup(bool enabled)
    {
        string path = Environment.ProcessPath ?? throw new InvalidOperationException("실행 파일 경로를 찾지 못했습니다.");
        if (Path.GetFileNameWithoutExtension(path).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("게시된 실행 파일에서 자동 실행을 설정하세요.");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(RunName, '"' + path + "\" --widget");
        else if (key.GetValue(RunName) is string value && OwnsCommand(value)) key.DeleteValue(RunName, false);
    }
}
