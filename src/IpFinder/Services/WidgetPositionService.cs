using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using IpFinder.Core;

namespace IpFinder.Services;

internal static class WidgetPositionService
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    internal static void Restore(Window window, WidgetPreferences preferences)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var current)) return;
        int width = Math.Max(1, current.Right - current.Left), height = Math.Max(1, current.Bottom - current.Top);
        var target = new Rect { Left = preferences.Left ?? 0, Top = preferences.Top ?? 0 };
        target.Right = (int)Math.Clamp((long)target.Left + width, int.MinValue, int.MaxValue);
        target.Bottom = (int)Math.Clamp((long)target.Top + height, int.MinValue, int.MaxValue);
        var monitor = MonitorFromRect(ref target, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        var position = WidgetPlacement.Fit(preferences.Left, preferences.Top, width, height, info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom);
        SetWindowPos(handle, IntPtr.Zero, position.Left, position.Top, 0, 0, 0x0015); // no resize, no z-order change, no activation
    }
    internal static WidgetPreferences Capture(Window window, WidgetPreferences preferences)
    {
        return GetWindowRect(new WindowInteropHelper(window).Handle, out var rect) ? preferences with { Left = rect.Left, Top = rect.Top, KeepOnTop = window.Topmost } : preferences;
    }
}
