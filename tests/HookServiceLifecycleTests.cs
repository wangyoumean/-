using System;

namespace MouseDebounceTests
{
    using MouseDebounceV2;

    /// <summary>
    /// HookService 生命周期冒烟测试（不安装真实钩子）：
    /// 未启动时 Stop/Dispose 必须幂等且不阻塞。
    /// </summary>
    internal static class HookServiceLifecycleTests
    {
        [STAThread]
        public static int Main()
        {
            HookService service = new HookService();
            try
            {
                if (service.IsRunning)
                {
                    Console.Error.WriteLine("New service must not be running.");
                    return 1;
                }
                if (!service.Stop())
                {
                    Console.Error.WriteLine("Stop before Start must succeed: " +
                        service.LastErrorMessage);
                    return 1;
                }
                if (!service.Stop())
                {
                    Console.Error.WriteLine("Second Stop was not idempotent.");
                    return 1;
                }
                if (service.WorkerLooksHung)
                {
                    Console.Error.WriteLine("Worker must not look hung before Start.");
                    return 1;
                }

                service.IntervalMilliseconds = 75;
                if (service.IntervalMilliseconds != 75)
                {
                    Console.Error.WriteLine("Interval round-trip failed.");
                    return 1;
                }
                service.IntervalMilliseconds = 5;
                if (service.IntervalMilliseconds != MouseDebounceEngine.MinimumIntervalMilliseconds)
                {
                    Console.Error.WriteLine("Interval clamping failed.");
                    return 1;
                }

                Console.WriteLine("HookService lifecycle tests passed.");
                return 0;
            }
            finally
            {
                service.Dispose();
                // Double Dispose must be safe.
                service.Dispose();
            }
        }
    }
}
