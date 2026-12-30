using System;
using System.Runtime.InteropServices;

namespace ProcessLimiter
{
    internal static class NativeMethods
    {
        internal const uint PROCESS_SET_INFORMATION = 0x0200;
        internal const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        internal const uint IDLE_PRIORITY_CLASS = 0x00000040;
        internal const uint NORMAL_PRIORITY_CLASS = 0x00000020;
        internal const uint HIGH_PRIORITY_CLASS = 0x00000080;
        internal const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
        internal const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetPriorityClass(IntPtr processHandle, uint priorityClass);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint GetPriorityClass(IntPtr processHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetProcessAffinityMask(
            IntPtr processHandle,
            UIntPtr processAffinityMask);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetProcessAffinityMask(
            IntPtr processHandle,
            out UIntPtr processAffinityMask,
            out UIntPtr systemAffinityMask);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern void SetLastError(uint errorCode);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string systemName, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(
            IntPtr tokenHandle,
            bool disableAllPrivileges,
            ref TokenPrivileges newState,
            uint bufferLength,
            IntPtr previousState,
            IntPtr returnLength);

        /// <summary>
        /// 打开 SeDebugPrivilege，使程序在管理员权限下也能操作 SYSTEM 服务进程。
        /// 非管理员调用会失败，这是预期行为。
        /// </summary>
        internal static bool EnableDebugPrivilege()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(
                        GetCurrentProcess(),
                        TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
                        out token))
                {
                    return false;
                }

                Luid luid;
                if (!LookupPrivilegeValue(null, "SeDebugPrivilege", out luid))
                {
                    return false;
                }

                TokenPrivileges privileges = new TokenPrivileges();
                privileges.PrivilegeCount = 1;
                privileges.Luid = luid;
                privileges.Attributes = SE_PRIVILEGE_ENABLED;

                SetLastError(0);
                if (!AdjustTokenPrivileges(
                        token,
                        false,
                        ref privileges,
                        0,
                        IntPtr.Zero,
                        IntPtr.Zero))
                {
                    return false;
                }

                // AdjustTokenPrivileges 返回成功但 ERROR_NOT_ALL_ASSIGNED 表示令牌里没有这个特权。
                return Marshal.GetLastWin32Error() == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero)
                {
                    CloseHandle(token);
                }
            }
        }
    }
}
