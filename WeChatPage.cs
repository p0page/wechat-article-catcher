using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

internal sealed class WeChatPage
{
    private const string ProfilePath = "weixin://resourceid/SubscriptionProfile/profile.html";
    private const double ScrollFraction = 0.65;
    private const int WheelDelta = 120;
    private readonly nint _window;
    private readonly AutomationElement _document;
    private readonly string _address;
    private readonly CacheRequest _cache = new() { TreeScope = TreeScope.Subtree };
    private AutomationElement? _scrollAnchor;
    private (uint Dpi, double Pixels)? _wheelStep;

    private WeChatPage(nint window, AutomationElement document, string address)
    {
        _window = window;
        _document = document;
        _address = address;
        _cache.Add(AutomationElement.NameProperty);
        _cache.Add(AutomationElement.ControlTypeProperty);
        _cache.Add(AutomationElement.BoundingRectangleProperty);
    }

    public string Account => _document.Current.Name;
    public static bool EscapePressed => (GetAsyncKeyState(0x1B) & 0x8000) != 0;
    public static void UsePhysicalPixels() => SetProcessDpiAwarenessContext(-4);

    public static WeChatPage? OpenForeground()
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out var pid);
        if (pid == 0)
            return null;

        using var process = Process.GetProcessById((int)pid);
        if (process.ProcessName is not ("WeChatAppEx" or "Weixin"))
            return null;

        var documents = AutomationElement.FromHandle(window).FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea"));
        foreach (AutomationElement document in documents)
        {
            var address = Address(document);
            if (address is not null && !document.Current.IsOffscreen &&
                (address == ProfilePath || address.StartsWith(ProfilePath + "?", StringComparison.Ordinal)))
                return new(window, document, address);
        }

        return null;
    }

    internal sealed record Snapshot(List<ArticleList.Entry> Entries, int Position,
        Dictionary<int, AutomationElement> FoldControls);

    public Snapshot Read()
    {
        EnsureActive();
        var app = _document.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "app"));
        if (app is null)
            throw new InvalidOperationException("微信没有提供文章列表的无障碍信息。");

        var entries = new List<ArticleList.Entry>();
        var controls = new Dictionary<int, AutomationElement>();
        var position = new HashCode();
        var afterTabs = false;
        _scrollAnchor = null;
        foreach (AutomationElement item in app.GetUpdatedCache(_cache).CachedChildren)
        {
            var node = item.Cached;
            if (!afterTabs)
            {
                afterTabs = IsArticleNavigation(item);
                continue;
            }

            var index = entries.Count;
            if ((node.ControlType == ControlType.Text || node.ControlType == ControlType.Hyperlink)
                && !string.IsNullOrWhiteSpace(node.Name))
            {
                var entry = new ArticleList.Entry(node.Name.Trim(), []);
                if (node.ControlType == ControlType.Hyperlink && entry.FoldCount is null)
                    continue;
                entries.Add(entry);
            }
            else if (node.ControlType == ControlType.Group || node.ControlType == ControlType.Button)
            {
                var lines = new List<string>();
                ReadCardText(item, lines);
                if (lines.Count > 0)
                    entries.Add(new("", lines));
                if (lines.Count >= 2 && !node.BoundingRectangle.IsEmpty)
                    _scrollAnchor ??= item;
            }

            if (entries.Count > index && entries[index].FoldCount is not null)
                controls.Add(index, item);
            position.Add(node.BoundingRectangle.Y);
        }

        if (entries.Count == 0)
            throw new InvalidOperationException("微信未显示可读取的文章列表，请等页面加载完成后再运行。");

        position.Add(entries.Count);
        return new(entries, position.ToHashCode(), controls);
    }

    public void Expand(Snapshot snapshot, ArticleList.Fold fold)
    {
        EnsureActive();
        var control = snapshot.FoldControls[fold.Index];
        var label = control.Current.Name.Trim();
        if (control.Current.ControlType == ControlType.Group && label.Length == 0)
        {
            // Older WeChat versions put the label inside an unnamed clickable group.
            var child = control.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, snapshot.Entries[fold.Index].Text[0]));
            if (child is null)
                throw new InvalidOperationException("折叠入口已变化，请重新采集。");
            label = child.Current.Name.Trim();
            if (child.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                control = child;
        }

        if (ArticleList.ParseFoldCount(label) != fold.Count || !control.Current.IsEnabled ||
            !control.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
            throw new InvalidOperationException($"微信无法自动展开「余下 {fold.Count} 篇」，请手动展开后重试。");

        EnsureActive();
        ((InvokePattern)action).Invoke();
    }

    public void ScrollDown()
    {
        EnsureActive();
        var viewport = _document.Current.BoundingRectangle;
        if (viewport.IsEmpty || viewport.Width < 1 || viewport.Height < 1)
            throw new InvalidOperationException("微信文章列表当前不可见。");
        if (!GetWindowRect(_window, out var windowBounds) || windowBounds.Bottom <= windowBounds.Top)
            throw new InvalidOperationException("无法读取微信窗口的高度。");

        var windowHeight = windowBounds.Bottom - windowBounds.Top;
        var target = windowHeight * ScrollFraction;
        var dpi = GetDpiForWindow(_window);
        var probeSteps = 0;
        if (_wheelStep is not { } wheel || wheel.Dpi != dpi)
        {
            var before = AnchorOffset(viewport);
            SendWheel(viewport, 1);
            if (before is null)
                return;

            // Let the wheel animation finish before using the same article to measure its displacement.
            Thread.Sleep(350);
            if (EscapePressed)
                return;
            EnsureActive();
            var currentViewport = _document.Current.BoundingRectangle;
            if (currentViewport.Size != viewport.Size || GetDpiForWindow(_window) != dpi)
                return;
            var pixels = before - AnchorOffset(currentViewport);
            if (pixels is not >= 16 || pixels > windowHeight)
                return;

            wheel = (dpi, pixels.Value);
            _wheelStep = wheel;
            probeSteps = 1;
            viewport = currentViewport;
        }

        // Use the closest whole wheel step, counting the calibration movement toward this scroll.
        var steps = Math.Max(1, (int)Math.Round(target / wheel.Pixels, MidpointRounding.AwayFromZero)) - probeSteps;
        SendWheel(viewport, steps);
    }

    private double? AnchorOffset(Rect viewport)
    {
        try
        {
            var bounds = _scrollAnchor?.Current.BoundingRectangle;
            return bounds is { IsEmpty: false } ? bounds.Value.Top - viewport.Top : null;
        }
        catch (ElementNotAvailableException)
        {
            // The provider may replace the article while loading more entries.
            return null;
        }
    }

    private void SendWheel(Rect viewport, int steps)
    {
        var point = new ScreenPoint((int)(viewport.Left + viewport.Width / 2),
            (int)(viewport.Top + viewport.Height * 0.68));

        // WeChat can cap a combined wheel event, so send each measured step separately.
        for (var step = 0; step < steps && !EscapePressed; step++)
        {
            EnsureActive();
            if (GetAncestor(WindowFromPoint(point), 2) != _window || GetForegroundWindow() != _window)
                throw new InvalidOperationException("微信文章列表被其他窗口遮挡或已失去焦点。");
            if (!SetCursorPos(point.X, point.Y))
                throw new InvalidOperationException("无法把鼠标移到微信文章列表上。");

            mouse_event(0x0800, 0, 0, -WheelDelta, 0);
            if (step + 1 < steps)
                Thread.Sleep(120);
        }
    }

    private void EnsureActive()
    {
        if (GetForegroundWindow() != _window)
            throw new InvalidOperationException("已切离微信窗口。");
        if (_document.Current.IsOffscreen || Address(_document) != _address)
            throw new InvalidOperationException("已离开原来的公众号页面。");
    }

    private static string? Address(AutomationElement document) =>
        document.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ? ((ValuePattern)pattern).Current.Value : null;

    private static bool IsArticleNavigation(AutomationElement element)
    {
        var node = element.Cached;
        if (node.ControlType == ControlType.Hyperlink && node.Name is "文章" or "视频号")
            return true;
        if (node.ControlType == ControlType.TabItem)
            return node.Name == "文章";

        return node.ControlType == ControlType.Tab && element.CachedChildren.Cast<AutomationElement>()
            .Any(tab => tab.Cached.ControlType == ControlType.TabItem && tab.Cached.Name == "文章");
    }

    private static void ReadCardText(AutomationElement element, List<string> output)
    {
        var node = element.Cached;
        if (node.ControlType == ControlType.Text && !string.IsNullOrWhiteSpace(node.Name))
        {
            output.Add(node.Name.Trim());
            return;
        }

        var children = element.CachedChildren;
        if (node.ControlType == ControlType.Button)
        {
            var lines = ArticleList.SplitCardLabel(node.Name);
            if (lines.Count > 1 || children.Count == 0)
            {
                output.AddRange(lines);
                return;
            }
        }

        foreach (AutomationElement child in children)
            ReadCardText(child, output);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ScreenPoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct WindowBounds(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out WindowBounds bounds);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int virtualKey);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(nint value);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, nuint extraInfo);
}
