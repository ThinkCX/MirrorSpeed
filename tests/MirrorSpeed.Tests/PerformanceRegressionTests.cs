using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using MirrorSpeed.Services;

namespace MirrorSpeed.Tests;

internal static class PerformanceRegressionTests
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool condition, string name)
    {
        if (condition) { _passed++; Console.WriteLine($"  [PASS] {name}"); }
        else { _failed++; Console.WriteLine($"  [FAIL] {name}"); }
    }

    private static void Section(string title) => Console.WriteLine($"\n== {title} ==");

    public static async Task<(int Passed, int Failed)> RunAsync()
    {
        TestAddressProbePolicy();
        await TestClipboardAsync();
        TestBrowserUrlReader();
        return (_passed, _failed);
    }

    /// <summary>由测试子进程调用：占用系统剪贴板指定时长，用于稳定复现跨进程争用。</summary>
    public static int RunClipboardHoldProcess(int milliseconds)
    {
        // 使用真实窗口句柄占用剪贴板，才能可靠地阻止其他进程打开剪贴板；
        // 仅传 NULL 的 OpenClipboard 在本机无法复现跨进程争用。
        IntPtr owner = CreateWindowEx(0, "STATIC", "MirrorSpeedTestsClipboardHolder", 0, 0, 0, 0, 0,
            new IntPtr(-3), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (!OpenClipboard(owner))
        {
            Console.WriteLine("BUSY");
            if (owner != IntPtr.Zero) DestroyWindow(owner);
            return 3;
        }
        try
        {
            Console.WriteLine("HOLDING");
            Console.Out.Flush();
            Thread.Sleep(milliseconds);
            return 0;
        }
        finally
        {
            CloseClipboard();
            if (owner != IntPtr.Zero) DestroyWindow(owner);
        }
    }

    // ===================== 地址栏探测节流 =====================

    private static void TestAddressProbePolicy()
    {
        Section("卡顿回归：地址栏 UIA 探测退避");
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var a = new IntPtr(0x100);
        var b = new IntPtr(0x200);
        var policy = new AddressProbePolicy();

        Check(policy.TryBegin(a, "A", t0), "首次探测立即开始");
        Check(!policy.TryBegin(a, "A", t0.AddMilliseconds(900)), "探测进行中不重复发起");
        policy.Complete(a, true, t0.AddMilliseconds(20));
        Check(!policy.TryBegin(a, "A", t0.AddMilliseconds(1000)), "成功后刷新周期内不重复");
        Check(policy.TryBegin(a, "A", t0.AddMilliseconds(1521)), "成功后到刷新周期再次探测");

        policy.Complete(a, true, t0.AddMilliseconds(1540));
        Check(policy.TryBegin(a, "B", t0.AddMilliseconds(2000)), "读取可用时标题变化可提前刷新");
        policy.Complete(a, false, t0.AddMilliseconds(2020));
        Check(!policy.TryBegin(a, "C", t0.AddMilliseconds(2400)), "失败后即使标题变化也遵守退避");
        Check(policy.TryBegin(a, "C", t0.AddMilliseconds(5021)), "首次失败 3 秒后重试");
        policy.Complete(a, false, t0.AddMilliseconds(5040));
        Check(!policy.TryBegin(a, "C", t0.AddMilliseconds(8000)), "第二次失败按 6 秒退避");
        Check(policy.TryBegin(a, "C", t0.AddMilliseconds(11041)), "第二次失败 6 秒后重试");

        // 模拟 60 秒轮询：一直读取失败的浏览器（如夸克）只应探测个位数次，而不是每 1.2 秒一次。
        var failing = new AddressProbePolicy();
        int attempts = 0;
        for (int i = 0; i <= 66; i++)
        {
            var at = t0.AddMilliseconds(i * 900);
            if (failing.TryBegin(a, "owner/repo - 夸克", at))
            {
                attempts++;
                failing.Complete(a, false, at.AddMilliseconds(15));
            }
        }
        Check(attempts is >= 4 and <= 6, $"持续失败 60 秒仅探测 {attempts} 次（旧逻辑约 50 次）");

        var cap = new AddressProbePolicy();
        var now = t0;
        for (int i = 0; i < 5; i++)
        {
            Check(cap.TryBegin(a, "Q", now), $"连续失败第 {i + 1} 次可开启");
            cap.Complete(a, false, now);
            now += i == 0 ? TimeSpan.FromSeconds(3) : TimeSpan.FromSeconds(30);
        }
        Check(!cap.TryBegin(a, "Q", now - TimeSpan.FromMilliseconds(100)), "退避上限不超过 30 秒");
        Check(cap.TryBegin(a, "Q", now), "退避上限 30 秒后允许重试");

        var switching = new AddressProbePolicy();
        Check(switching.TryBegin(a, "A", t0), "窗口 A 开始探测");
        Check(!switching.TryBegin(b, "B", t0.AddMilliseconds(500)), "旧窗口探测未完成时不并行探测新窗口");
        switching.Complete(a, true, t0.AddMilliseconds(510));
        Check(switching.TryBegin(b, "B", t0.AddMilliseconds(900)), "切换窗口后重置退避并重新探测");
        switching.Complete(b, false, t0.AddMilliseconds(910));
        Check(switching.TryBegin(a, "A", t0.AddMilliseconds(1300)), "再次切换窗口不受上一窗口失败退避影响");
        switching.Complete(a, true, t0.AddMilliseconds(1310));
        switching.Reset();
        Check(switching.TryBegin(b, "B", t0.AddMilliseconds(1320)), "Reset 后状态清空");
    }

    // ===================== 剪贴板后台访问 =====================

    private static async Task TestClipboardAsync()
    {
        Section("卡顿回归：剪贴板不阻塞调用线程");

        var initial = await ReadClipboardEventuallyAsync();
        Check(initial.Success, "空闲时可在后台读取剪贴板");

        var callWatch = Stopwatch.StartNew();
        var pendingRead = ClipboardService.ReadTextAsync();
        callWatch.Stop();
        Check(callWatch.ElapsedMilliseconds < 150,
            $"ReadTextAsync 在调用线程立即返回（{callWatch.ElapsedMilliseconds} ms）");
        await pendingRead;

        using (new ClipboardHold(900))
        {
            var busyWatch = Stopwatch.StartNew();
            var busyTask = ClipboardService.ReadTextAsync();
            busyWatch.Stop();
            Check(busyWatch.ElapsedMilliseconds < 150,
                $"剪贴板被占用时调用不阻塞调用线程（{busyWatch.ElapsedMilliseconds} ms）");

            int heartbeats = 0;
            var waitWatch = Stopwatch.StartNew();
            while (!busyTask.IsCompleted && waitWatch.ElapsedMilliseconds < 2500)
            {
                heartbeats++;
                await Task.Delay(10);
            }
            var busyRead = await busyTask;
            Check(heartbeats > 0, $"等待期间调用线程仍可继续执行（{heartbeats} 次）");
            Check(!busyRead.Success, "剪贴板持续被占用时返回未成功，不误读旧内容");

            var writeWatch = Stopwatch.StartNew();
            var busyWriteTask = ClipboardService.SetTextAsync("MirrorSpeed.Tests/should-not-write");
            writeWatch.Stop();
            Check(writeWatch.ElapsedMilliseconds < 150,
                $"剪贴板被占用时写入调用不阻塞调用线程（{writeWatch.ElapsedMilliseconds} ms）");
            Check(!await busyWriteTask, "剪贴板持续被占用时写入返回失败");
        }

        Check(DispatcherStaysResponsiveWhileClipboardBusy(),
            "剪贴板被占用时 WPF Dispatcher 仍能正常处理定时器");

        if (ClipboardCanSafelyRestoreText())
        {
            var original = initial.Text;
            var unique = "MirrorSpeed.Tests/clipboard/" + Guid.NewGuid().ToString("N");
            bool restored = false;
            try
            {
                uint before = ClipboardService.SequenceNumber;
                Check(await ClipboardService.SetTextAsync(unique), "后台写入剪贴板成功");
                var back = await ClipboardService.ReadTextAsync();
                Check(back.Success && back.Text == unique, "写入后回读内容一致");
                Check(ClipboardService.SequenceNumber != before, "写入后剪贴板序列号变化");
            }
            finally
            {
                restored = await ClipboardService.SetTextAsync(original);
            }
            var restoreBack = await ClipboardService.ReadTextAsync();
            Check(restored && restoreBack.Success && restoreBack.Text == original, "测试后恢复原剪贴板文本");
        }
        else
        {
            Console.WriteLine("  [INFO] 当前剪贴板含非文本格式，跳过会改写剪贴板的写入往返测试");
        }
    }

    private static async Task<ClipboardReadResult> ReadClipboardEventuallyAsync()
    {
        for (int i = 0; i < 8; i++)
        {
            var read = await ClipboardService.ReadTextAsync();
            if (read.Success) return read;
            await Task.Delay(100);
        }
        return ClipboardReadResult.Busy;
    }

    private static bool ClipboardCanSafelyRestoreText()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    bool hasUnicodeText = false;
                    uint format = 0;
                    while ((format = EnumClipboardFormats(format)) != 0)
                    {
                        if (format == 13) hasUnicodeText = true;
                        else if (format is not (1u or 7u or 16u)) return false;
                    }
                    return hasUnicodeText;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    private static bool DispatcherStaysResponsiveWhileClipboardBusy()
    {
        using var hold = new ClipboardHold(900);
        int ticks = 0;
        var finished = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var dispatcher = Dispatcher.CurrentDispatcher;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(35) };
            timer.Tick += (_, _) => Interlocked.Increment(ref ticks);
            timer.Start();

            async void Run()
            {
                try { await ClipboardService.ReadTextAsync(); }
                catch { /* 只验证 Dispatcher 是否保持响应 */ }
                timer.Stop();
                finished.Set();
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            }

            dispatcher.BeginInvoke(new Action(Run));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        finished.Wait(4000);
        thread.Join(2000);
        return Volatile.Read(ref ticks) > 0;
    }

    private sealed class ClipboardHold : IDisposable
    {
        private readonly Process _process;

        public ClipboardHold(int milliseconds)
        {
            string exe = Environment.ProcessPath ??
                         throw new InvalidOperationException("无法定位测试进程路径");
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var entry = Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrEmpty(entry)) start.ArgumentList.Add(entry);
            }
            start.ArgumentList.Add("--clipboard-hold");
            start.ArgumentList.Add(milliseconds.ToString());
            _process = Process.Start(start) ??
                       throw new InvalidOperationException("无法启动剪贴板占用子进程");
            var ready = Task.Run(() => _process.StandardOutput.ReadLine());
            if (!ready.Wait(5000) || ready.Result != "HOLDING")
            {
                try { if (!_process.HasExited) _process.Kill(true); } catch { }
                _process.Dispose();
                throw new InvalidOperationException("剪贴板占用子进程未能取得剪贴板");
            }
        }

        public void Dispose()
        {
            try
            {
                if (!_process.WaitForExit(4000)) _process.Kill(true);
            }
            catch
            {
                // 子进程已退出
            }
            finally
            {
                _process.Dispose();
            }
        }
    }

    // ===================== 地址栏 UI Automation =====================

    private static void TestBrowserUrlReader()
    {
        Section("卡顿回归：地址栏 UIA 读取");
        var byId = ReadFromSyntheticWindow(
            "addressEditBox", "普通输入框", "github.com/octocat/Hello-World");
        Check(byId == "https://github.com/octocat/Hello-World",
            "按 AutomationId 读取地址栏并补全协议");

        var byEdgeId = ReadFromSyntheticWindow(
            "view_1017", "地址和搜索栏", "https://github.com/ThinkCX/MirrorSpeed/issues/12");
        Check(byEdgeId == "https://github.com/ThinkCX/MirrorSpeed/issues/12",
            "新版 Edge 地址栏 ID 可识别并保留具体页面 URL");

        var byName = ReadFromSyntheticWindow(
            "plainEdit", "地址和搜索栏", "https://github.com/ThinkCX/MirrorSpeed");
        Check(byName == "https://github.com/ThinkCX/MirrorSpeed",
            "按本地化名称回退读取地址栏");

        var notAddress = ReadFromSyntheticWindow(
            "searchBox", "搜索框", "https://github.com/foo/bar");
        Check(notAddress == null, "不把普通搜索框误判为地址栏");
    }

    private static string? ReadFromSyntheticWindow(string automationId, string? name, string text)
    {
        var ready = new ManualResetEventSlim(false);
        Window? window = null;
        Exception? startupError = null;
        var thread = new Thread(() =>
        {
            try
            {
                var box = new TextBox { Text = text, Width = 420, Height = 32 };
                AutomationProperties.SetAutomationId(box, automationId);
                if (name != null) AutomationProperties.SetName(box, name);
                window = new Window
                {
                    Content = box,
                    Title = "MirrorSpeed UIA Test",
                    Width = 480,
                    Height = 140,
                    Left = -30000,
                    Top = -30000,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    WindowStyle = WindowStyle.ToolWindow,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    ResizeMode = ResizeMode.NoResize
                };
                window.Show();
                window.UpdateLayout();
            }
            catch (Exception ex)
            {
                startupError = ex;
            }
            finally
            {
                ready.Set();
            }
            if (window != null) Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "MirrorSpeed.Tests.UiaWindow"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!ready.Wait(5000)) return null;
        if (startupError != null) throw new InvalidOperationException("无法创建 UIA 测试窗口", startupError);
        if (window is { } w)
        {
            try
            {
                IntPtr hwnd = w.Dispatcher.Invoke(() => new WindowInteropHelper(w).Handle);
                return BrowserUrlReader.TryGetAddress(hwnd);
            }
            finally
            {
                try { w.Dispatcher.Invoke(() => w.Close()); } catch { }
                try { w.Dispatcher.InvokeShutdown(); } catch { }
                thread.Join(2000);
            }
        }
        return null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(
        uint exStyle, string className, string windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);
}
