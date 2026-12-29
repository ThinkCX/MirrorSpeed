namespace MirrorSpeed.Services;

/// <summary>
/// 控制浏览器地址栏 UI Automation 探测的节奏：成功后低频刷新，失败后指数退避，
/// 切换窗口后重置。避免对不暴露地址栏或响应缓慢的浏览器反复做全树搜索。
/// </summary>
public sealed class AddressProbePolicy
{
    public static readonly TimeSpan FreshnessWindow = TimeSpan.FromMilliseconds(4500);
    public static readonly TimeSpan DefaultSuccessRefresh = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan DefaultFirstFailureDelay = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan DefaultMaxFailureDelay = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultMinStartInterval = TimeSpan.FromMilliseconds(350);

    private readonly TimeSpan _successRefresh;
    private readonly TimeSpan _firstFailureDelay;
    private readonly TimeSpan _maxFailureDelay;
    private readonly TimeSpan _minStartInterval;

    private IntPtr _hwnd;
    private bool _inFlight;
    private int _failureCount;
    private DateTime _nextAttemptUtc = DateTime.MinValue;
    private DateTime _lastStartUtc = DateTime.MinValue;
    private string _lastTitle = "";

    public AddressProbePolicy(
        TimeSpan? successRefresh = null,
        TimeSpan? firstFailureDelay = null,
        TimeSpan? maxFailureDelay = null,
        TimeSpan? minStartInterval = null)
    {
        _successRefresh = successRefresh ?? DefaultSuccessRefresh;
        _firstFailureDelay = firstFailureDelay ?? DefaultFirstFailureDelay;
        _maxFailureDelay = maxFailureDelay ?? DefaultMaxFailureDelay;
        _minStartInterval = minStartInterval ?? DefaultMinStartInterval;
    }

    public bool IsInFlight => _inFlight;

    /// <summary>判断当前窗口是否应发起一次读取；返回 true 时同时占用本次探测名额。</summary>
    public bool TryBegin(IntPtr hwnd, string? title, DateTime utcNow)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (hwnd != _hwnd)
        {
            _hwnd = hwnd;
            _failureCount = 0;
            _nextAttemptUtc = DateTime.MinValue;
            _lastTitle = "";
        }
        if (_inFlight) return false;
        if (_lastStartUtc != DateTime.MinValue && utcNow - _lastStartUtc < _minStartInterval) return false;

        bool titleChanged = _lastTitle.Length > 0 &&
                            !string.Equals(_lastTitle, title ?? "", StringComparison.Ordinal);
        // 只有地址栏读取可用（上次成功）时才让标题变化提前触发刷新；
        // 读取失败时始终遵守退避，避免在夸克这类不暴露地址栏的浏览器里被页面跳转反复触发。
        if (!(titleChanged && _failureCount == 0) && utcNow < _nextAttemptUtc) return false;

        _inFlight = true;
        _lastStartUtc = utcNow;
        _lastTitle = title ?? "";
        return true;
    }

    /// <summary>结束一次探测；旧窗口迟到的结果不会影响当前窗口的退避状态。</summary>
    public void Complete(IntPtr hwnd, bool success, DateTime utcNow)
    {
        _inFlight = false;
        if (hwnd != _hwnd) return;

        if (success)
        {
            _failureCount = 0;
            _nextAttemptUtc = utcNow + _successRefresh;
            return;
        }

        _failureCount = Math.Min(_failureCount + 1, 30);
        double delayMs = _firstFailureDelay.TotalMilliseconds * Math.Pow(2, _failureCount - 1);
        _nextAttemptUtc = utcNow + TimeSpan.FromMilliseconds(
            Math.Min(_maxFailureDelay.TotalMilliseconds, delayMs));
    }

    public void Reset()
    {
        _hwnd = IntPtr.Zero;
        _inFlight = false;
        _failureCount = 0;
        _nextAttemptUtc = DateTime.MinValue;
        _lastStartUtc = DateTime.MinValue;
        _lastTitle = "";
    }
}
