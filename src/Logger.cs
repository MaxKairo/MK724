using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ProcessLimiter
{
    internal static class Logger
    {
        private const long MaxLogBytes = 1024 * 1024;
        private static readonly object Gate = new object();
        private static readonly string LogFilePath;

        static Logger()
        {
            string selectedPath = null;

            try
            {
                string localData = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);

                if (!string.IsNullOrEmpty(localData))
                {
                    selectedPath = TryCreateLogPath(
                        Path.Combine(localData, "ProcessLimiter"));
                }

                if (selectedPath == null)
                {
                    string applicationDirectory =
                        AppDomain.CurrentDomain.BaseDirectory;
                    selectedPath = TryCreateLogPath(
                        Path.Combine(applicationDirectory, "ProcessLimiter-logs"));
                }

                if (selectedPath == null)
                {
                    selectedPath = TryCreateLogPath(
                        Path.Combine(Path.GetTempPath(), "ProcessLimiter"));
                }
            }
            catch
            {
                selectedPath = null;
            }

            LogFilePath = selectedPath;
            if (LogFilePath != null)
            {
                try
                {
                    RotateIfNeeded();
                }
                catch
                {
                    // 轮转失败不影响写日志。
                }
            }
        }

        internal static string FilePath
        {
            get { return LogFilePath; }
        }

        internal static void Write(string message)
        {
            if (LogFilePath == null)
            {
                return;
            }

            try
            {
                lock (Gate)
                {
                    string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                                  + "  " + message + Environment.NewLine;
                    File.AppendAllText(LogFilePath, line, new UTF8Encoding(false));
                }
            }
            catch
            {
                // 日志永远不能影响主功能。
            }
        }

        internal static bool TryOpen()
        {
            try
            {
                EnsureFile();
                if (LogFilePath == null)
                {
                    return false;
                }

                Process.Start(new ProcessStartInfo(LogFilePath)
                {
                    UseShellExecute = true
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string TryCreateLogPath(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "limiter.log");

                // 用追加方式实际探测一次写权限，避免到真正写日志时才发现失败。
                using (FileStream stream = new FileStream(
                    path,
                    FileMode.Append,
                    FileAccess.Write,
                    FileShare.ReadWrite))
                {
                    stream.Flush();
                }

                return path;
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureFile()
        {
            if (LogFilePath == null)
            {
                return;
            }

            lock (Gate)
            {
                if (!File.Exists(LogFilePath))
                {
                    File.AppendAllText(LogFilePath, string.Empty, new UTF8Encoding(false));
                }
            }
        }

        private static void RotateIfNeeded()
        {
            if (LogFilePath == null || !File.Exists(LogFilePath))
            {
                return;
            }

            FileInfo info = new FileInfo(LogFilePath);
            if (info.Length <= MaxLogBytes)
            {
                return;
            }

            string backupPath = LogFilePath + ".1";
            if (File.Exists(backupPath))
            {
                File.Delete(backupPath);
            }

            File.Move(LogFilePath, backupPath);
        }
    }
}
