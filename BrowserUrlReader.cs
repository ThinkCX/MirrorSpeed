using System.Windows.Automation;

namespace MirrorSpeed;

/// <summary>通过 Windows UI Automation 读取前台浏览器地址栏中的当前网址。</summary>
internal static class BrowserUrlReader
{
    private static readonly string[] AddressAutomationIds =
    {
        "addressEditBox",      // Chrome / Edge
        "view_1017",           // 新版 Edge（Chromium）地址栏
        "view_1012",           // Quark
        "urlbar-input",        // Firefox
        "addressBar",
        "omnibox"
    };

    private static readonly string[] AddressNames =
    {
        "地址和搜索栏",
        "地址栏和搜索框",
        "地址和搜索框",
        "Address and search bar",
        "Search or enter address",
        "Search with Google or enter address",
        "搜索或输入网址",
        "地址栏"
    };

    // 把全部 AutomationId / Name 合并为一次条件查询：最多两次跨进程树搜索，
    // 而不是为每个候选各做一次全树遍历。
    private static readonly Condition AddressIdCondition = BuildEditCondition(
        AutomationElement.AutomationIdProperty, AddressAutomationIds);
    private static readonly Condition AddressNameCondition = BuildEditCondition(
        AutomationElement.NameProperty, AddressNames);

    private static Condition BuildEditCondition(AutomationProperty property, string[] values)
    {
        var matches = new Condition[values.Length];
        for (int i = 0; i < values.Length; i++) matches[i] = new PropertyCondition(property, values[i]);
        return new AndCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
            new OrCondition(matches));
    }

    public static string? TryGetAddress(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return null;

            var address = root.FindFirst(TreeScope.Descendants, AddressIdCondition) ??
                          root.FindFirst(TreeScope.Descendants, AddressNameCondition);

            if (address == null) return null;
            if (!address.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) ||
                pattern is not ValuePattern valuePattern)
                return null;
            var value = valuePattern.Current.Value?.Trim();
            return NormalizeAddress(value);
        }
        catch
        {
            // 浏览器未响应、地址栏未暴露或无权限时由窗口标题回退处理
            return null;
        }
    }

    private static string? NormalizeAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = value.Trim();
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return value;

        // 部分浏览器地址栏省略协议；只接受明确的 GitHub 域名，避免把搜索词当成网址。
        if (value.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("www.github.com/", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
            return "https://" + value;
        return null;
    }
}
