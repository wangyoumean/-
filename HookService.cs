using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MouseDebounceV2
{
    /// <summary>
    /// 全局鼠标钩子服务。
    ///
    /// Windows 规定 WH_MOUSE_LL 回调必须在注册线程的消息循环里快速返回；
    /// 若把钩子装在 UI 线程上，一旦 UI 被绘制、模态框、磁盘 IO 等拖慢，
    /// 回调超时后系统会静默摘除钩子——表现为"运行久了失效，必须重启"。
    ///
    /// 本服务的对策：
    ///  1. 钩子运行在专用的高优先级消息循环线程上，该线程不做任何 UI 工作；
    ///  2. 钩子线程上的看门狗定时器：发现"光标在动、钩子却收不到事件"
    ///     （钩子被系统摘除的特征）时自动重装钩子；
    ///  3. 服务对外暴露心跳，UI 侧的第二层看门狗发现钩子线程整体挂死时
    ///     可强制重建整个工作线程。
    /// </summary>
    internal sealed class HookService : IDisposable
    {
        private const int WH_MOUSE_LL = 14;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const uint LLMHF_INJECTED = 0x00000001;

        private const uint INPUT_MOUSE = 0;
        private const uint MOUSEEVENTF_MOVE = 0x0001;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint InjectionMarker = 0x4D444252; // "MDBR"
        private const int ERROR_INVALID_HOOK_HANDLE = 1404;

        private const int WatchdogPeriodMilliseconds = 1000;
        private const int InvokeTimeoutMilliseconds = 4000;

        private readonly LowLevelMouseProc _callback;
        private readonly MouseDebounceEngine _engine;
        private readonly object _sync = new object();        // 引擎与注入状态
        private readonly object _workerSync = new object();  // 工作线程生命周期

        private Thread _thread;
        private Control _invoker;               // 在钩子线程上创建，用于跨线程调度
        private System.Windows.Forms.Timer _wakeTimer;      // 钩子线程：延迟释放
        private System.Windows.Forms.Timer _watchdogTimer;  // 钩子线程：心跳+自愈

        private IntPtr _hookHandle;
        private uint _timerGeneration;
        private bool _injectionAvailable;
        private bool _faulted;
        private volatile bool _disposed;
        private volatile bool _enabled;         // 期望状态：过滤是否应处于开启
        private volatile bool _hookInstalled;   // 实际状态镜像，供 UI 读取

        private long _heartbeatTick;            // 钩子线程心跳（Environment.TickCount）
        private long _lastHookEventTick;        // 钩子回调最近一次收到事件的时刻
        private Point _watchdogCursor;
        private bool _watchdogCursorValid;
        private int _watchdogSuspicion;         // 连续可疑周期数，>=2 才重装
        private long _recoveryCount;
        private volatile bool _forceRestartBusy;

        public event Action ClickBlocked;
        public event Action FilterFaulted;
        /// <summary>自动恢复完成（参数为恢复方式说明），可能在任意线程触发。</summary>
        public event Action<string> HookRecovered;

        public HookService()
        {
            Size doubleClickSize = SystemInformation.DoubleClickSize;
            Size dragSize = SystemInformation.DragSize;
            _engine = new MouseDebounceEngine(
                MouseDebounceEngine.DefaultIntervalMilliseconds,
                doubleClickSize.Width, doubleClickSize.Height,
                dragSize.Width, dragSize.Height);
            _callback = HookCallback;
        }

        public bool IsRunning { get { return _hookInstalled; } }

        public string LastErrorMessage { get; private set; }

        public long RecoveryCount { get { return Interlocked.Read(ref _recoveryCount); } }

        /// <summary>钩子线程最近一次心跳的 TickCount，供 UI 层看门狗判断线程是否挂死。</summary>
        public long HeartbeatTick { get { return Interlocked.Read(ref _heartbeatTick); } }

        public bool WorkerLooksHung
        {
            get
            {
                Thread thread;
                lock (_workerSync) thread = _thread;
                if (thread == null || !thread.IsAlive) return false;
                long beat = HeartbeatTick;
                if (beat == 0) return false;
                return unchecked(Environment.TickCount - (int)beat) > WatchdogPeriodMilliseconds * 6;
            }
        }

        public int IntervalMilliseconds
        {
            get { lock (_sync) return _engine.IntervalMilliseconds; }
            set { lock (_sync) _engine.IntervalMilliseconds = value; }
        }

        // ---------- 对外控制（UI 线程调用） ----------

        public bool Start()
        {
            if (_disposed) return false;
            if (_hookInstalled) return true;

            LastErrorMessage = null;
            _faulted = false;

            if (!EnsureWorker())
            {
                if (LastErrorMessage == null) LastErrorMessage = "无法创建钩子工作线程";
                return false;
            }

            bool ok = false;
            if (!TryInvokeOnWorker(delegate { ok = StartOnHookThread(); }))
            {
                return false;
            }
            if (ok) _enabled = true;
            return ok;
        }

        public bool Stop()
        {
            _enabled = false;
            if (_disposed) return true;

            Thread thread;
            lock (_workerSync) thread = _thread;
            if (thread == null || !thread.IsAlive)
            {
                _hookInstalled = false;
                return true;
            }

            bool ok = false;
            if (!TryInvokeOnWorker(delegate { ok = StopOnHookThread(); }))
            {
                // 钩子线程挂死：强制重建（重建过程会摘掉旧钩子）
                return ForceRestartWorker(false);
            }
            return ok;
        }

        /// <summary>
        /// UI 层看门狗发现钩子线程心跳停止时调用。摘掉旧钩子、
        /// 重建工作线程；若之前处于过滤状态则自动恢复过滤。
        /// 阻塞数秒，应在后台线程调用。
        /// </summary>
        public bool ForceRestartWorker(bool restoreFilter)
        {
            if (_disposed || _forceRestartBusy) return false;
            _forceRestartBusy = true;
            try
            {
                bool wasEnabled = _enabled || restoreFilter;

                lock (_workerSync)
                {
                    Thread oldThread = _thread;
                    Control oldInvoker = _invoker;
                    _thread = null;
                    _invoker = null;

                    if (oldInvoker != null)
                    {
                        try { oldInvoker.BeginInvoke((MethodInvoker)Application.ExitThread); }
                        catch { }
                    }
                    if (oldThread != null && oldThread.IsAlive && !oldThread.Join(1500))
                    {
                        try { oldThread.Abort(); } catch { }
                        oldThread.Join(500);
                    }

                    // 线程已死，钩子若仍挂着则跨线程尽力摘除；
                    // 1404 表示系统早已摘除，属正常。
                    IntPtr stale = _hookHandle;
                    _hookHandle = IntPtr.Zero;
                    _hookInstalled = false;
                    if (stale != IntPtr.Zero)
                    {
                        try { UnhookWindowsHookEx(stale); } catch { }
                    }
                    lock (_sync)
                    {
                        _engine.Reset();
                    }
                    Interlocked.Exchange(ref _heartbeatTick, 0);
                }

                if (!EnsureWorker()) return false;

                bool ok = true;
                if (wasEnabled)
                {
                    ok = false;
                    TryInvokeOnWorker(delegate { ok = StartOnHookThread(); });
                    if (ok) _enabled = true;
                }

                Interlocked.Increment(ref _recoveryCount);
                RaiseRecovered("钩子线程已重建" + (wasEnabled ? (ok ? "，过滤已恢复" : "，但过滤未能恢复") : ""));
                return ok;
            }
            finally
            {
                _forceRestartBusy = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _enabled = false;

            lock (_workerSync)
            {
                Thread thread = _thread;
                Control invoker = _invoker;
                _thread = null;
                _invoker = null;

                if (invoker != null && thread != null && thread.IsAlive)
                {
                    bool hung = false;
                    try
                    {
                        IAsyncResult ar = invoker.BeginInvoke((MethodInvoker)delegate
                        {
                            StopOnHookThread();
                            Application.ExitThread();
                        });
                        hung = !ar.AsyncWaitHandle.WaitOne(InvokeTimeoutMilliseconds);
                    }
                    catch { hung = true; }

                    if (!thread.Join(hung ? 0 : 2000))
                    {
                        try { thread.Abort(); } catch { }
                        thread.Join(500);
                    }
                }

                IntPtr stale = _hookHandle;
                _hookHandle = IntPtr.Zero;
                _hookInstalled = false;
                if (stale != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(stale); } catch { }
                }
            }
        }

        // ---------- 工作线程生命周期 ----------

        private bool EnsureWorker()
        {
            lock (_workerSync)
            {
                if (_disposed) return false;
                if (_thread != null && _thread.IsAlive && _invoker != null) return true;

                _invoker = null;
                ManualResetEvent ready = new ManualResetEvent(false);
                Control createdInvoker = null;
                Exception startupError = null;
                Thread thread = new Thread(delegate()
                {
                    System.Windows.Forms.Timer wake = null;
                    System.Windows.Forms.Timer dog = null;
                    Control invoker = null;
                    try
                    {
                        try
                        {
                            invoker = new Control();
                            IntPtr forced = invoker.Handle; // 强制创建句柄
                            createdInvoker = invoker;

                            wake = new System.Windows.Forms.Timer();
                            wake.Tick += WakeTimerCallback;
                            dog = new System.Windows.Forms.Timer();
                            dog.Interval = WatchdogPeriodMilliseconds;
                            dog.Tick += WatchdogTimerCallback;
                            _wakeTimer = wake;
                            _watchdogTimer = dog;
                            dog.Start();
                            Interlocked.Exchange(ref _heartbeatTick, Environment.TickCount);
                        }
                        catch (Exception ex)
                        {
                            startupError = ex;
                        }
                        finally
                        {
                            try { ready.Set(); }
                            catch (ObjectDisposedException) { }
                        }
                        if (startupError != null) return;

                        Application.Run();
                    }
                    finally
                    {
                        // 只清理本线程创建的实例；字段此时可能已指向
                        // 重建后的新计时器，不能按字段清理。
                        if (wake != null) wake.Dispose();
                        if (dog != null) dog.Dispose();
                        if (invoker != null) invoker.Dispose();
                    }
                });
                thread.Name = "MouseHookWorker";
                thread.IsBackground = true;
                thread.Priority = ThreadPriority.AboveNormal;
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                bool started = ready.WaitOne(InvokeTimeoutMilliseconds);
                ready.Close();
                if (!started || createdInvoker == null)
                {
                    LastErrorMessage = startupError != null
                        ? "钩子线程初始化失败：" + startupError.Message
                        : "钩子线程初始化超时";
                    return false;
                }

                _thread = thread;
                _invoker = createdInvoker;
                return true;
            }
        }

        private bool TryInvokeOnWorker(Action action)
        {
            Control invoker;
            lock (_workerSync) invoker = _invoker;
            if (invoker == null)
            {
                LastErrorMessage = "钩子工作线程不可用";
                return false;
            }

            try
            {
                IAsyncResult ar = invoker.BeginInvoke(action);
                if (!ar.AsyncWaitHandle.WaitOne(InvokeTimeoutMilliseconds))
                {
                    LastErrorMessage = "钩子线程无响应";
                    return false;
                }
                invoker.EndInvoke(ar);
                return true;
            }
            catch (Exception ex)
            {
                LastErrorMessage = ex.Message;
                return false;
            }
        }

        // ---------- 钩子线程内部：安装 / 卸载 ----------

        private bool StartOnHookThread()
        {
            if (_hookHandle != IntPtr.Zero) return true;

            lock (_sync)
            {
                _engine.Reset();
                _injectionAvailable = ProbeInputInjection();
                if (!_injectionAvailable) return false;
            }

            return InstallHookOnHookThread();
        }

        private bool InstallHookOnHookThread()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                using (ProcessModule module = process.MainModule)
                {
                    IntPtr moduleHandle = GetModuleHandle(module.ModuleName);
                    if (moduleHandle == IntPtr.Zero)
                    {
                        SetLastWin32Error("无法获取当前模块句柄");
                        return false;
                    }

                    IntPtr hook = SetWindowsHookEx(WH_MOUSE_LL, _callback, moduleHandle, 0);
                    if (hook == IntPtr.Zero)
                    {
                        SetLastWin32Error("SetWindowsHookEx 失败");
                        return false;
                    }

                    _hookHandle = hook;
                    _hookInstalled = true;
                    Interlocked.Exchange(ref _lastHookEventTick, Environment.TickCount);
                    _watchdogSuspicion = 0;
                    _watchdogCursorValid = false;
                }
                return true;
            }
            catch (Exception ex)
            {
                LastErrorMessage = ex.Message;
                _hookHandle = IntPtr.Zero;
                _hookInstalled = false;
                return false;
            }
        }

        private bool StopOnHookThread()
        {
            MouseDecision flush = MouseDecision.None(0);

            lock (_sync)
            {
                if (_hookHandle != IntPtr.Zero)
                {
                    IntPtr hook = _hookHandle;
                    bool unhooked;
                    try
                    {
                        unhooked = UnhookWindowsHookEx(hook);
                    }
                    catch (Exception ex)
                    {
                        LastErrorMessage = ex.Message;
                        return false;
                    }

                    if (!unhooked)
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error != ERROR_INVALID_HOOK_HANDLE)
                        {
                            LastErrorMessage = "UnhookWindowsHookEx 失败（错误码 " + error + "）";
                            return false;
                        }
                        // 1404：系统早已因超时摘除钩子，本地句柄已失效，直接清理。
                    }
                    _hookHandle = IntPtr.Zero;
                    _hookInstalled = false;
                }

                DisarmTimerLocked();
                flush = _engine.Stop();
            }

            if (flush.Kind == MouseDecisionKind.EmitRelease && !SendRelease())
            {
                _faulted = true;
                _injectionAvailable = false;
                LastErrorMessage = "退出时无法合成鼠标释放事件";
                return false;
            }
            return true;
        }

        // ---------- 钩子线程内部：看门狗（自愈第一层） ----------

        private void WatchdogTimerCallback(object sender, EventArgs e)
        {
            if (_disposed) return;
            Interlocked.Exchange(ref _heartbeatTick, Environment.TickCount);

            if (!_enabled || _hookHandle == IntPtr.Zero)
            {
                _watchdogCursorValid = false;
                _watchdogSuspicion = 0;
                return;
            }

            POINT p;
            if (!GetCursorPos(out p))
            {
                // 安全桌面（UAC、锁屏）期间读不到光标，跳过本轮判断。
                _watchdogCursorValid = false;
                _watchdogSuspicion = 0;
                return;
            }

            bool cursorMoved = _watchdogCursorValid &&
                (p.x != _watchdogCursor.X || p.y != _watchdogCursor.Y);
            _watchdogCursor = new Point(p.x, p.y);
            _watchdogCursorValid = true;

            long lastEvent = Interlocked.Read(ref _lastHookEventTick);
            bool hookSilent = unchecked(Environment.TickCount - (int)lastEvent) >
                WatchdogPeriodMilliseconds + WatchdogPeriodMilliseconds / 2;

            // “光标在动、钩子却静默”正是钩子被系统摘除的特征。
            // 连续两个周期都可疑才动手，避免把注入位移等边缘情况误判。
            if (cursorMoved && hookSilent)
            {
                _watchdogSuspicion++;
                if (_watchdogSuspicion < 2) return;
                _watchdogSuspicion = 0;

                IntPtr stale = _hookHandle;
                _hookHandle = IntPtr.Zero;
                _hookInstalled = false;
                if (stale != IntPtr.Zero)
                {
                    try { UnhookWindowsHookEx(stale); } catch { }
                }
                lock (_sync)
                {
                    DisarmTimerLocked();
                    _engine.Reset();
                }

                if (InstallHookOnHookThread())
                {
                    Interlocked.Increment(ref _recoveryCount);
                    RaiseRecovered("检测到系统摘除了鼠标钩子，已自动重新安装");
                }
                else
                {
                    _enabled = false;
                    NotifyFilterFaulted();
                }
            }
            else
            {
                _watchdogSuspicion = 0;
            }
        }

        // ---------- 钩子回调与延迟释放（逻辑与 v1 一致，运行在钩子线程） ----------

        private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            Interlocked.Exchange(ref _lastHookEventTick, Environment.TickCount);

            if (code < 0 || _disposed)
            {
                return CallNextHookEx(_hookHandle, code, wParam, lParam);
            }

            int message = unchecked((int)wParam.ToInt64());
            bool isMove = message == WM_MOUSEMOVE;
            bool isDown = message == WM_LBUTTONDOWN;
            bool isUp = message == WM_LBUTTONUP;
            if (!isMove && !isDown && !isUp)
            {
                return CallNextHookEx(_hookHandle, code, wParam, lParam);
            }

            try
            {
                if (isMove)
                {
                    bool trackMove;
                    lock (_sync)
                    {
                        trackMove = _engine.NeedsMoveTracking;
                    }
                    if (!trackMove)
                    {
                        return CallNextHookEx(_hookHandle, code, wParam, lParam);
                    }
                }

                MSLLHOOKSTRUCT data = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                    lParam, typeof(MSLLHOOKSTRUCT));

                // Never debounce injected input. This avoids feedback from our
                // own release events and leaves automation input untouched.
                if ((data.flags & LLMHF_INJECTED) != 0)
                {
                    return CallNextHookEx(_hookHandle, code, wParam, lParam);
                }

                MouseDecision decision = MouseDecision.None(0);
                bool suppress = false;
                bool blocked = false;
                bool faulted = false;
                bool bypassed = false;
                bool skipCurrent = false;
                MouseDecision timerDecision = MouseDecision.None(0);
                lock (_sync)
                {
                    if (!_injectionAvailable)
                    {
                        bypassed = true;
                    }
                    else
                    {
                        MouseEventKind kind = isDown ? MouseEventKind.LeftDown :
                            (isUp ? MouseEventKind.LeftUp : MouseEventKind.Move);
                        MouseEventSample sample = new MouseEventSample(
                            kind, data.time, data.pt.x, data.pt.y);

                        // A physical DOWN is handled by ProcessDown first so an
                        // overdue pending release becomes one atomic UP+DOWN pair.
                        timerDecision = MouseDecision.None(_engine.Generation);
                        if (!isDown)
                        {
                            MouseDecision due = _engine.Advance(data.time);
                            timerDecision = due;
                            if (due.Kind == MouseDecisionKind.EmitRelease)
                            {
                                bool sent = SendRelease();
                                if (!sent)
                                {
                                    faulted = MarkInjectionFaultLocked(
                                        "无法发送延迟的鼠标释放事件");
                                }
                                else if (isMove)
                                {
                                    suppress = true;
                                    skipCurrent = true;
                                }
                            }
                        }

                        if (!skipCurrent)
                        {
                            decision = _engine.Process(sample);
                            if (decision.HasWake)
                            {
                                timerDecision = decision;
                            }
                            blocked = decision.CountAsBlocked;

                            if (decision.Kind == MouseDecisionKind.ReplayReleaseDown)
                            {
                                if (SendReleaseAndDown())
                                {
                                    suppress = true;
                                }
                                else
                                {
                                    faulted = MarkInjectionFaultLocked("无法保持鼠标按键事件顺序") || faulted;
                                }
                            }
                            else if (decision.Kind == MouseDecisionKind.EmitPress)
                            {
                                if (SendDown())
                                {
                                    suppress = true;
                                }
                                else
                                {
                                    faulted = MarkInjectionFaultLocked("无法恢复拖动按下状态") || faulted;
                                }
                            }
                            else if (decision.Kind == MouseDecisionKind.Suppress)
                            {
                                suppress = true;
                            }
                        }

                        ScheduleTimerLocked(timerDecision);
                    }
                }

                if (bypassed)
                {
                    return CallNextHookEx(_hookHandle, code, wParam, lParam);
                }

                if (blocked)
                {
                    NotifyClickBlocked();
                }
                if (faulted)
                {
                    NotifyFilterFaulted();
                }
                if (suppress)
                {
                    return new IntPtr(1);
                }
                return CallNextHookEx(_hookHandle, code, wParam, lParam);
            }
            catch (Exception ex)
            {
                // Never allow a managed exception to cross the HOOKPROC boundary.
                LastErrorMessage = ex.Message;
                return CallNextHookEx(_hookHandle, code, wParam, lParam);
            }
        }

        private void WakeTimerCallback(object sender, EventArgs e)
        {
            if (_disposed) return;

            System.Windows.Forms.Timer self = (System.Windows.Forms.Timer)sender;
            MouseDecision decision;
            lock (_sync)
            {
                self.Stop();
                if (!_engine.IsReleasePending || _engine.Generation != _timerGeneration)
                {
                    _timerGeneration = 0;
                    return;
                }

                decision = _engine.Advance(unchecked((uint)Environment.TickCount));
                if (decision.Kind == MouseDecisionKind.None)
                {
                    ScheduleTimerLocked(decision);
                    return;
                }
                _timerGeneration = 0;
            }

            bool sent = decision.Kind == MouseDecisionKind.EmitRelease && SendRelease();
            bool faulted = false;
            if (!sent)
            {
                lock (_sync)
                {
                    faulted = MarkInjectionFaultLocked(
                        "SendInput 无法发送鼠标释放事件，过滤已停用");
                }
            }

            if (faulted)
            {
                NotifyFilterFaulted();
            }
        }

        private void ScheduleTimerLocked(MouseDecision decision)
        {
            if (!_engine.IsReleasePending || !decision.HasWake)
            {
                DisarmTimerLocked();
                return;
            }

            _timerGeneration = decision.Generation;
            uint now = unchecked((uint)Environment.TickCount);
            uint delay = unchecked(decision.WakeAt - now);
            int milliseconds = delay > 0x7fffffffU ? 1 : Math.Max(1, (int)delay);
            System.Windows.Forms.Timer wake = _wakeTimer;
            if (wake == null) return;
            wake.Stop();
            wake.Interval = milliseconds;
            wake.Start();
        }

        private void DisarmTimerLocked()
        {
            System.Windows.Forms.Timer wake = _wakeTimer;
            if (wake != null) wake.Stop();
            _timerGeneration = 0;
        }

        // ---------- 事件通知 ----------

        private void NotifyClickBlocked()
        {
            Action handler = ClickBlocked;
            if (handler == null) return;
            try { handler(); }
            catch (Exception ex) { LastErrorMessage = ex.Message; }
        }

        private bool MarkInjectionFaultLocked(string message)
        {
            bool firstFault = !_faulted;
            _faulted = true;
            _injectionAvailable = false;
            _engine.InjectionFailed();
            LastErrorMessage = message;
            return firstFault;
        }

        private void NotifyFilterFaulted()
        {
            Action handler = FilterFaulted;
            if (handler == null) return;
            try { handler(); }
            catch (Exception ex) { LastErrorMessage = ex.Message; }
        }

        private void RaiseRecovered(string how)
        {
            Action<string> handler = HookRecovered;
            if (handler == null) return;
            try { handler(how); }
            catch (Exception ex) { LastErrorMessage = ex.Message; }
        }

        // ---------- 注入 ----------

        private bool ProbeInputInjection()
        {
            INPUT input = CreateMouseInput(MOUSEEVENTF_MOVE);
            uint inserted = SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
            if (inserted == 1) return true;
            SetLastWin32Error("系统不允许合成鼠标事件");
            return false;
        }

        private bool SendRelease()
        {
            INPUT input = CreateMouseInput(MOUSEEVENTF_LEFTUP);
            uint inserted = SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
            if (inserted == 1) return true;
            SetLastWin32Error("SendInput 未接受鼠标释放事件");
            return false;
        }

        private bool SendDown()
        {
            INPUT input = CreateMouseInput(MOUSEEVENTF_LEFTDOWN);
            uint inserted = SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
            if (inserted == 1) return true;
            SetLastWin32Error("SendInput 未接受鼠标按下事件");
            return false;
        }

        private bool SendReleaseAndDown()
        {
            INPUT[] inputs = new[]
            {
                CreateMouseInput(MOUSEEVENTF_LEFTUP),
                CreateMouseInput(MOUSEEVENTF_LEFTDOWN)
            };
            uint inserted = SendInput(2, inputs, Marshal.SizeOf(typeof(INPUT)));
            if (inserted == 2) return true;
            SetLastWin32Error("SendInput 未接受有序鼠标事件");
            return false;
        }

        private static INPUT CreateMouseInput(uint flags)
        {
            return new INPUT
            {
                type = INPUT_MOUSE,
                mi = new MOUSEINPUT
                {
                    dwFlags = flags,
                    dwExtraInfo = new UIntPtr(InjectionMarker)
                }
            };
        }

        private void SetLastWin32Error(string operation)
        {
            int error = Marshal.GetLastWin32Error();
            LastErrorMessage = operation + "（错误码 " + error + "）";
        }

        // ---------- P/Invoke ----------

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public UIntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc callback, IntPtr module, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint numberOfInputs, INPUT[] inputs, int sizeOfInput);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out POINT point);
    }
}
