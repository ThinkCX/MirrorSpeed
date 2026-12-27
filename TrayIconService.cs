using System.Drawing;
using System.Windows.Forms;

namespace MirrorSpeed;

/// <summary>系统托盘图标与菜单（使用 WinForms NotifyIcon，仅负责托盘 UI）。</summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _projectItem;
    private bool _busy;
    private bool _disposed;

    public TrayIconService(Action onShow, Action onToggle, Action onExit)
    {
        _menu = new ContextMenuStrip();
        var showItem = new ToolStripMenuItem("显示 MirrorSpeed");
        showItem.Click += (_, _) => onShow();
        _toggleItem = new ToolStripMenuItem("加速访问 GitHub");
        _toggleItem.Click += (_, _) =>
        {
            if (!_busy) onToggle();
        };
        _projectItem = new ToolStripMenuItem("尚未识别 GitHub 工程") { Enabled = false };
        var exitItem = new ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => onExit();
        _menu.Items.Add(showItem);
        _menu.Items.Add(_toggleItem);
        _menu.Items.Add(_projectItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        Icon? icon = null;
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe)) icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            // 使用默认系统图标
        }

        _notifyIcon = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Text = "MirrorSpeed",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => onShow();
    }

    public void Update(bool active, bool busy, string? projectSlug, bool isCurrent)
    {
        if (_disposed) return;
        _busy = busy;
        _toggleItem.Enabled = !busy;
        _toggleItem.Checked = active;
        _toggleItem.Text = busy ? "正在处理…" : active ? "关闭 GitHub 访问加速" : "加速访问 GitHub";

        var projectText = string.IsNullOrEmpty(projectSlug)
            ? "尚未识别 GitHub 工程"
            : $"{(isCurrent ? "当前访问" : "最近访问")}：{projectSlug}";
        if (projectText.Length > 60) projectText = projectText[..59] + "…";
        _projectItem.Text = projectText;

        var tip = !string.IsNullOrEmpty(projectSlug)
            ? $"MirrorSpeed · {projectSlug}"
            : active ? "MirrorSpeed · GitHub 访问加速中" : "MirrorSpeed";
        if (tip.Length > 63) tip = tip[..62] + "…";
        try { _notifyIcon.Text = tip; } catch { _notifyIcon.Text = "MirrorSpeed"; }
    }

    public void ShowBalloon(string title, string text)
    {
        if (_disposed) return;
        try { _notifyIcon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
        }
        catch
        {
            // 退出阶段忽略托盘清理异常
        }
    }
}
