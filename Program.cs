using System;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace MouseDebounceV2
{
    internal static class Program
    {
        private const string MutexName = "Local\\MouseDebounceV2.SingleInstance";

        [STAThread]
        private static void Main(string[] args)
        {
            bool startMinimized = false;
            bool waitRestart = false;
            foreach (string arg in args)
            {
                if (string.Equals(arg, "--minimized", StringComparison.OrdinalIgnoreCase))
                    startMinimized = true;
                if (string.Equals(arg, "--wait-restart", StringComparison.OrdinalIgnoreCase))
                    waitRestart = true;
            }

            // WH_MOUSE_LL and SendInput cannot reliably filter a target that
            // runs at a higher integrity level. Relaunch before creating the
            // single-instance mutex so the elevated copy becomes the owner.
            if (!IsAdministrator())
            {
                try
                {
                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = Application.ExecutablePath,
                        Arguments = BuildArguments(startMinimized, waitRestart),
                        UseShellExecute = true,
                        Verb = "runas"
                    };
                    Process.Start(startInfo);
                }
                catch (System.ComponentModel.Win32Exception ex)
                {
                    string reason = ex.NativeErrorCode == 1223
                        ? "已取消管理员权限请求。"
                        : "无法取得管理员权限：" + ex.Message;
                    MessageBox.Show(
                        reason + "\n\n若目标专业软件以管理员身份运行，" +
                        "鼠标过滤器也必须使用管理员权限。",
                        "鼠标过滤器未启动", MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                }
                return;
            }

            // A relaunched instance ("一键重启程序") waits briefly for the old
            // instance to release the mutex instead of silently exiting.
            Mutex instanceMutex = new Mutex(false, MutexName);
            bool owned = false;
            try
            {
                int timeout = waitRestart ? 8000 : 0;
                try
                {
                    owned = instanceMutex.WaitOne(timeout);
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // previous instance died without releasing
                }

                if (!owned)
                {
                    if (waitRestart)
                    {
                        MessageBox.Show(
                            "旧的程序实例未能在限定时间内退出，重启失败。\n" +
                            "请手动结束旧实例后再启动。",
                            "重启失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(startMinimized));
            }
            finally
            {
                if (owned)
                {
                    try { instanceMutex.ReleaseMutex(); }
                    catch (ApplicationException) { }
                }
                instanceMutex.Dispose();
            }
        }

        private static string BuildArguments(bool minimized, bool waitRestart)
        {
            string result = string.Empty;
            if (minimized) result = "--minimized";
            if (waitRestart) result += (result.Length > 0 ? " " : "") + "--wait-restart";
            return result;
        }

        private static bool IsAdministrator()
        {
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }
    }
}
