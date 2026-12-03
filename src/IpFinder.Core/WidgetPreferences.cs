namespace IpFinder.Core;

public sealed record WidgetPreferences(int? Left = null, int? Top = null, bool KeepOnTop = true, string? AdapterId = null);

public static class WidgetPlacement
{
    public static (int Left, int Top) Fit(int? left, int? top, int width, int height, int workLeft, int workTop, int workRight, int workBottom)
    {
        if (width <= 0 || height <= 0 || workRight <= workLeft || workBottom <= workTop)
            throw new ArgumentException("위젯 또는 화면 크기가 올바르지 않습니다.");
        int maxLeft = Math.Max(workLeft, workRight - width);
        int maxTop = Math.Max(workTop, workBottom - height);
        return (Math.Clamp(left ?? maxLeft - 20, workLeft, maxLeft), Math.Clamp(top ?? maxTop - 20, workTop, maxTop));
    }
}
