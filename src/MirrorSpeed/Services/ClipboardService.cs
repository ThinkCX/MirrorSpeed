using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace MirrorSpeed.Services;

/// <summary>剪贴板文本读取结果。Success=false 表示剪贴板暂时被其他程序占用。</summary>
public readonly record struct ClipboardReadResult(bool Success, string Text)
{
    public static ClipboardReadResult Busy => new(false, "");
    public static ClipboardReadResult Empty => new(true, "");
}

/// <summary>
/// 在独立 STA 后台线程上访问系统剪贴板。
/// 自动识别与界面线程只等待任务结果，不执行 Wait/Sleep 或跨进程调用；重试和退避全部发生在后台线程。
/// </summary>
public static class ClipboardService
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int ReadAttempts = 3;
    private const int WriteAttempts = 5;
    private const int RetryDelayMs = 40;

    private static readonly Lazy<StaClipboardWorker> Worker = new(
        () => new StaClipboardWorker(), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>剪贴板内容变化计数；只读查询，不打开剪贴板。</summary>
    public static uint SequenceNumber => GetClipboardSequenceNumber();

    public static Task<ClipboardReadResult> ReadTextAsync(CancellationToken ct = default) =>
        Worker.Value.Enqueue(() => ReadTextCore(ct), ct);

    public static Task<bool> SetTextAsync(string text, CancellationToken ct = default) =>
        Worker.Value.Enqueue(() => SetTextCore(text, ct), ct);

    private static ClipboardReadResult ReadTextCore(CancellationToken ct)
    {
        for (int attempt = 0; attempt < ReadAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) return ClipboardReadResult.Busy;
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!IsClipboardFormatAvailable(CfUnicodeText)) return ClipboardReadResult.Empty;
                    var handle = GetClipboardData(CfUnicodeText);
                    if (handle == IntPtr.Zero) return ClipboardReadResult.Empty;
                    var pointer = GlobalLock(handle);
                    if (pointer == IntPtr.Zero) return ClipboardReadResult.Busy;
                    try
                    {
                        return new ClipboardReadResult(true, Marshal.PtrToStringUni(pointer) ?? "");
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }

            if (attempt + 1 < ReadAttempts) WaitBeforeRetry(attempt);
        }
        return ClipboardReadResult.Busy;
    }

    private static bool SetTextCore(string text, CancellationToken ct)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(text + '\0');
        for (int attempt = 0; attempt < WriteAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) return false;
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    if (!EmptyClipboard()) return false;
                    var handle = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
                    if (handle == IntPtr.Zero) return false;
                    var pointer = GlobalLock(handle);
                    if (pointer == IntPtr.Zero)
                    {
                        GlobalFree(handle);
                        return false;
                    }
                    try
                    {
                        Marshal.Copy(bytes, 0, pointer, bytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(handle);
                    }

                    if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero)
                    {
                        GlobalFree(handle);
                        return false;
                    }
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }

            if (attempt + 1 < WriteAttempts) WaitBeforeRetry(attempt);
        }
        return false;
    }

    private static void WaitBeforeRetry(int attempt) =>
        Thread.Sleep(RetryDelayMs * (attempt + 1));

    private sealed class StaClipboardWorker
    {
        private readonly BlockingCollection<Action> _queue = new();

        public StaClipboardWorker()
        {
            var thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "MirrorSpeed.Clipboard"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public Task<T> Enqueue<T>(Func<T> operation, CancellationToken ct)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (ct.IsCancellationRequested)
            {
                completion.SetCanceled(ct);
                return completion.Task;
            }

            try
            {
                _queue.Add(() =>
                {
                    if (ct.IsCancellationRequested)
                    {
                        completion.TrySetCanceled(ct);
                        return;
                    }
                    try
                    {
                        completion.TrySetResult(operation());
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                }, ct);
            }
            catch (OperationCanceledException)
            {
                completion.TrySetCanceled(ct);
            }
            catch (Exception ex)
            {
                completion.TrySetException(ex);
            }
            return completion.Task;
        }

        private void Run()
        {
            foreach (var operation in _queue.GetConsumingEnumerable())
                operation();
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
