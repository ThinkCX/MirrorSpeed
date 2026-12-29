using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MirrorSpeed.Models;
using MirrorSpeed.Services;
using MirrorSpeed.ViewModels;

namespace MirrorSpeed;

public partial class MainWindow
{
    // ===================== 设置界面同步 =====================

    private void SaveSettings() => _settingsService.Save(_settings);

    private void LoadSettingsIntoUi()
    {
        _loadingSettings = true;
        try
        {
            DownloadDirBox.Text = _settings.DownloadDir;
            AutoFallbackToggle.IsChecked = _settings.AutoFallback;
            AutoCopyVisitedToggle.IsChecked = _settings.AutoCopyVisitedRepoLink;
            UpdateUrlBox.Text = _settings.UpdateUrl ?? "";
            LastUpdateText.Text = string.IsNullOrWhiteSpace(_settings.LastUpdateLocal)
                ? ""
                : $"更新于 {_settings.LastUpdateLocal}";
            AddMirrorStatus.Text = "";
            SetUpdateStatus("", StatusKind.Normal);

            _mirrorRows.Clear();
            foreach (var m in _settings.Mirrors) _mirrorRows.Add(new MirrorRowViewModel(m));
            UpdateMirrorSummary();
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    private void RefreshMirrorRows()
    {
        bool prev = _loadingSettings;
        _loadingSettings = true;
        try
        {
            _mirrorRows.Clear();
            foreach (var m in _settings.Mirrors) _mirrorRows.Add(new MirrorRowViewModel(m));
        }
        finally
        {
            _loadingSettings = prev;
        }
        UpdateMirrorSummary();
    }

    private void UpdateMirrorSummary()
    {
        int enabled = _settings.Mirrors.Count(m => m.Enabled);
        int total = _settings.Mirrors.Count;
        MirrorSummaryText.Text = $"{enabled} / {total}";
    }

    private static string DefaultDownloadDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MirrorSpeed");

    private void UpdateDownloadsFooter()
    {
        DownloadsFooterDir.Text = "保存至 " + DownloadManager.ResolveDownloadDir(_settings);
    }

    // ===================== 下载设置 =====================

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = "选择下载保存目录", Multiselect = false };
            if (Directory.Exists(_settings.DownloadDir)) dlg.InitialDirectory = _settings.DownloadDir;
            if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            {
                var dir = dlg.FolderName.Trim();
                DownloadDirBox.Text = dir;
                if (string.Equals(dir, _settings.DownloadDir, StringComparison.OrdinalIgnoreCase)) return;
                _settings.DownloadDir = dir;
                SaveSettings();
                UpdateDownloadsFooter();
                ShowToast("已保存", ToastKind.Success);
            }
        }
        catch (Exception ex)
        {
            ShowToast("无法选择文件夹：" + ex.Message, ToastKind.Error);
        }
    }

    private void OnDownloadDirLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var dir = (DownloadDirBox.Text ?? "").Trim().Trim('"');
        if (dir.Length == 0) dir = DefaultDownloadDir();
        try { dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir)); } catch { }
        DownloadDirBox.Text = dir;
        if (string.Equals(dir, _settings.DownloadDir, StringComparison.OrdinalIgnoreCase)) return;
        _settings.DownloadDir = dir;
        SaveSettings();
        UpdateDownloadsFooter();
        ShowToast("已保存", ToastKind.Success);
    }

    private void OnAutoFallbackChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        bool on = AutoFallbackToggle.IsChecked == true;
        if (_settings.AutoFallback == on) return;
        _settings.AutoFallback = on;
        SaveSettings();
    }

    // ===================== 镜像管理 =====================

    private void OnMirrorToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        if (sender is not CheckBox cb || cb.DataContext is not MirrorRowViewModel row) return;
        bool on = cb.IsChecked == true;
        if (row.Enabled == on) return;
        row.Enabled = on;
        SaveSettings();
        UpdateMirrorSummary();
    }

    private void OnRemoveMirrorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not MirrorRowViewModel row) return;
        if (!row.IsCustom) return;
        _settings.Mirrors.Remove(row.Config);
        SaveSettings();
        RefreshMirrorRows();
        AddMirrorStatus.Text = "";
        ShowToast($"已移除 {row.Name}", ToastKind.Info);
    }

    private void OnToggleAddMirrorClick(object sender, RoutedEventArgs e)
    {
        bool show = AddMirrorForm.Visibility != Visibility.Visible;
        AddMirrorForm.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AddMirrorToggleText.Text = show ? "收起" : "添加镜像";
        AddMirrorStatus.Text = "";
        if (show)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    AddMirrorForm.BringIntoView();
                    AddPrefixBox.Focus();
                }
                catch { }
            }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SetAddStatus(string text, bool isError)
    {
        AddMirrorStatus.Text = text;
        AddMirrorStatus.Foreground = isError ? Res("DangerBrush") : Res("SuccessBrush");
    }

    private void OnAddMirrorClick(object sender, RoutedEventArgs e)
    {
        var raw = (AddPrefixBox.Text ?? "").Trim();
        if (raw.Length == 0)
        {
            SetAddStatus("请输入前缀", true);
            return;
        }
        if (!raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(uri.Host))
        {
            SetAddStatus("地址无效", true);
            return;
        }
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            SetAddStatus("地址不能包含凭据", true);
            return;
        }
        if (_settings.Mirrors.Any(m => string.Equals(m.Host, uri.Host, StringComparison.OrdinalIgnoreCase)))
        {
            SetAddStatus("该镜像已存在", true);
            return;
        }

        bool r = CbRelease.IsChecked == true, rw = CbRaw.IsChecked == true, ar = CbArchive.IsChecked == true,
            cl = CbClone.IsChecked == true, gi = CbGist.IsChecked == true, api = CbApi.IsChecked == true;
        if (!(r || rw || ar || cl || gi || api))
        {
            SetAddStatus("至少选择一项能力", true);
            return;
        }

        var prefix = $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}";
        if (!prefix.EndsWith('/')) prefix += "/";

        var name = (AddNameBox.Text ?? "").Trim();
        if (name.Length == 0) name = uri.Host;

        var mirror = new MirrorConfig
        {
            Id = uri.Host.Replace('.', '-'),
            Name = name,
            Prefix = prefix,
            Enabled = true,
            Release = r, Raw = rw, Archive = ar, Clone = cl, Gist = gi, Api = api,
            Custom = true,
            Note = "手动添加 · 尚未实测，若不稳定请停用"
        };
        _settings.Mirrors.Add(mirror);
        SettingsService.Normalize(_settings);
        SaveSettings();
        RefreshMirrorRows();

        AddPrefixBox.Text = "";
        AddNameBox.Text = "";
        AddMirrorStatus.Text = "";
        AddMirrorForm.Visibility = Visibility.Collapsed;
        AddMirrorToggleText.Text = "添加镜像";
        ShowToast($"已添加 {name}", ToastKind.Success);
    }

    private void OnRestoreDefaultsClick(object sender, RoutedEventArgs e)
    {
        var customs = _settings.Mirrors.Where(m => m.Custom).ToList();
        var defaults = DefaultMirrors.Create();
        foreach (var d in defaults)
        {
            var old = _settings.Mirrors.FirstOrDefault(m => string.Equals(m.Host, d.Host, StringComparison.OrdinalIgnoreCase));
            if (old != null) d.Enabled = old.Enabled;
        }
        defaults.AddRange(customs);
        _settings.Mirrors = defaults;
        SettingsService.Normalize(_settings);
        SaveSettings();
        RefreshMirrorRows();
        SetUpdateStatus("已恢复默认", StatusKind.Success);
    }

    // ===================== 在线更新 =====================

    private void SetUpdateStatus(string text, StatusKind kind)
    {
        UpdateStatusText.Text = text;
        UpdateStatusText.Foreground = kind switch
        {
            StatusKind.Success => Res("SuccessBrush"),
            StatusKind.Error => Res("DangerBrush"),
            _ => Res("TextMutedBrush")
        };
    }

    private void OnUpdateUrlLostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var url = (UpdateUrlBox.Text ?? "").Trim();
        if (string.Equals(url, _settings.UpdateUrl, StringComparison.Ordinal)) return;
        _settings.UpdateUrl = url;
        SaveSettings();
    }

    private async void OnUpdateMirrorsClick(object sender, RoutedEventArgs e)
    {
        var url = (UpdateUrlBox.Text ?? "").Trim();
        if (!string.Equals(url, _settings.UpdateUrl, StringComparison.Ordinal))
        {
            _settings.UpdateUrl = url;
            SaveSettings();
        }

        try { _updateCts?.Cancel(); } catch { }
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        UpdateButton.IsEnabled = false;
        SetUpdateStatus("更新中…", StatusKind.Normal);

        try
        {
            var res = await _updater.UpdateAsync(_settings, url, ct);
            if (ct.IsCancellationRequested) return;
            if (res.Success)
            {
                SaveSettings();
                RefreshMirrorRows();
                LastUpdateText.Text = $"更新于 {_settings.LastUpdateLocal}";
                SetUpdateStatus(res.Message, StatusKind.Success);
                ShowToast("镜像已更新", ToastKind.Success);
            }
            else
            {
                SetUpdateStatus(res.Message, StatusKind.Error);
            }
        }
        catch (OperationCanceledException)
        {
            // 被新的更新请求取代
        }
        catch (Exception ex)
        {
            SetUpdateStatus("更新失败：" + ex.Message, StatusKind.Error);
        }
        finally
        {
            UpdateButton.IsEnabled = true;
        }
    }

    // ===================== 下载队列 =====================

    private void OnDownloadEnqueued(DownloadTask task)
    {
        task.PropertyChanged += OnDownloadTaskPropertyChanged;
        UpdateDownloadsUi();
    }

    private void OnDownloadTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadTask.Status) or nameof(DownloadTask.CurrentChannel))
            UpdateDownloadsUi();
    }

    private void OnDownloadFinished(DownloadTask task)
    {
        UpdateDownloadsUi();
        if (task.Status == DownloadStatus.Completed)
        {
            var verify = task.VerificationState switch
            {
                VerificationState.Verified => " · SHA-256 已验证",
                VerificationState.Unverified => " · 未验证",
                _ => ""
            };
            ShowToast($"下载完成 · {task.FileName}{verify}", ToastKind.Success);
        }
        else if (task.Status == DownloadStatus.Failed)
        {
            var reason = string.IsNullOrWhiteSpace(task.ErrorMessage) ? "" : $" · {task.ErrorMessage}";
            ShowToast($"下载失败 · {task.FileName}{reason}", ToastKind.Error);
        }
    }

    private void UpdateDownloadsUi()
    {
        int total = _downloads.Tasks.Count;
        int active = _downloads.Tasks.Count(t => t.Status is DownloadStatus.Queued or DownloadStatus.Downloading);
        DownloadsBadge.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadsBadgeText.Text = total.ToString();
        DownloadsCountText.Text = total == 0 ? "" : active > 0 ? $"{active} 个进行中" : $"{total} 个任务";
        DownloadsEmpty.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDownloadsFooter();
    }

    private void OnCancelDownloadClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<DownloadTask>(sender) is { } task) _downloads.Cancel(task);
    }

    private void OnResumeDownloadClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<DownloadTask>(sender) is { } task)
        {
            _downloads.Resume(task);
            UpdateDownloadsUi();
        }
    }

    private void OnOpenDownloadFolderClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<DownloadTask>(sender) is { } task) OpenFolder(task.SavePath);
    }

    private void OnOpenDownloadFolderHeaderClick(object sender, RoutedEventArgs e) => OpenFolder();

    private void OnRemoveDownloadClick(object sender, RoutedEventArgs e)
    {
        if (GetTag<DownloadTask>(sender) is { } task)
        {
            _downloads.Remove(task);
            UpdateDownloadsUi();
        }
    }

    private void OnClearCompletedClick(object sender, RoutedEventArgs e)
    {
        int n = _downloads.Tasks.Count(t => t.Status == DownloadStatus.Completed);
        if (n == 0)
        {
            ShowToast("暂无可清理任务", ToastKind.Info);
            return;
        }
        _downloads.ClearCompleted();
        UpdateDownloadsUi();
        ShowToast($"已清理 {n} 项", ToastKind.Success);
    }
}
