using System.Windows.Automation;

namespace MirrorSpeed;

/// <summary>通过 Windows UI Automation 读取前台浏览器地址栏中的当前网址。</summary>
internal static class BrowserUrlReader
{
    private static readonly string[] AddressAutomationIds =
    {
        "addressEditBox",      // Chrome / Edge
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
        "搜索或输入网址"
    };

    public static string? TryGetAddress(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return null;

            AutomationElement? address = null;
            foreach (var id in AddressAutomationIds)
            {
                address = root.FindFirst(TreeScope.Descendants, new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, id)));
                if (address != null) break;
            }

            if (address == null)
            {
                foreach (var name in AddressNames)
                {
                    address = root.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                        new PropertyCondition(AutomationElement.NameProperty, name)));
                    if (address != null) break;
                }
            }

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
