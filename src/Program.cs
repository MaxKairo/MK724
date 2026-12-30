using System;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace ProcessLimiter
{
    internal static class Program
    {
        private const string MutexName = "Local\\ProcessLimiter.SingleInstance";

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "程序已经在运行。\n\n请在系统托盘中找到“进程限制器”图标。",
                        "进程限制器",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);

                    bool elevated = IsElevated();
                    bool debugPrivilege = NativeMethods.EnableDebugPrivilege();

                    Logger.Write(
                        "程序启动：管理员=" + elevated
                        + "，SeDebugPrivilege=" + debugPrivilege
                        + "，逻辑处理器=" + Environment.ProcessorCount);

                    Application.Run(new MainForm(elevated, debugPrivilege));
                }
                catch (Exception ex)
                {
                    Logger.Write("致命错误：" + ex);
                    MessageBox.Show(
                        "程序发生错误：\n" + ex.Message
                        + "\n\n日志文件：\n" + (Logger.FilePath ?? "（不可用）"),
                        "进程限制器",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                finally
                {
                    try
                    {
                        mutex.ReleaseMutex();
                    }
                    catch
                    {
                        // 忽略退出阶段的互斥量错误。
                    }
                }
            }
        }

        private static bool IsElevated()
        {
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                WindowsPrincipal principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }
}
