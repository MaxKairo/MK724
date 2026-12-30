using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProcessLimiter
{
    internal sealed class LimiterPolicy
    {
        internal readonly string ProcessName;
        internal readonly uint PriorityClass;
        internal readonly string PriorityText;
        internal readonly string StatusText;
        internal readonly string ActionText;
        internal readonly string PolicyText;
        internal readonly bool HasAffinity;
        internal readonly string AffinityText;
        internal readonly UIntPtr AffinityMask;

        private LimiterPolicy(
            string processName,
            uint priorityClass,
            string priorityText,
            string statusText,
            string actionText,
            string policyText,
            UIntPtr affinityMask)
        {
            ProcessName = processName;
            PriorityClass = priorityClass;
            PriorityText = priorityText;
            StatusText = statusText;
            ActionText = actionText;
            PolicyText = policyText;
            AffinityMask = affinityMask;
            HasAffinity = affinityMask != UIntPtr.Zero;
            AffinityText = CustomProcesses.FormatCpuList(affinityMask);
        }

        /// <summary>
        /// 按指定优先级运行，并限制在给定的 CPU 核心（掩码为 0 表示全部核心，且会恢复被限制的核心）。
        /// </summary>
        internal static LimiterPolicy Custom(
            string processName,
            uint priorityClass,
            string priorityText,
            UIntPtr affinityMask)
        {
            string cpuText = CustomProcesses.FormatCpuList(affinityMask);
            string actionText;
            string statusText;
            string policyText;

            if (affinityMask != UIntPtr.Zero)
            {
                actionText = priorityText + " + CPU " + cpuText;
                statusText = "已设为" + priorityText + " + CPU " + cpuText;
                policyText = priorityText + "优先级，仅使用 CPU " + cpuText + "；自动校正";
            }
            else
            {
                actionText = priorityText + "（全部核心）";
                statusText = "已设为" + priorityText + "（全部核心）";
                policyText = priorityText + "优先级，不限制 CPU 核心；自动校正";
            }

            return new LimiterPolicy(
                processName,
                priorityClass,
                priorityText,
                statusText,
                actionText,
                policyText,
                affinityMask);
        }
    }

    internal sealed class ProcessLimitInfo
    {
        internal int Pid;
        internal string Name;
        internal LimiterPolicy Policy;
        internal bool PriorityOk;
        internal bool AffinityOk;
        internal string Error;

        internal bool Succeeded
        {
            get { return PriorityOk && AffinityOk; }
        }

        internal ProcessLimitInfo Clone()
        {
            ProcessLimitInfo copy = new ProcessLimitInfo();
            copy.Pid = Pid;
            copy.Name = Name;
            copy.Policy = Policy;
            copy.PriorityOk = PriorityOk;
            copy.AffinityOk = AffinityOk;
            copy.Error = Error;
            return copy;
        }
    }

    internal sealed class LimiterStatus
    {
        internal bool HasScanned;
        internal int TargetCount;
        internal int AppliedCount;
        internal int ErrorCount;
        internal DateTime LastScan;
        internal string LastError;
        internal string LastAction;
        internal DateTime LastActionTime;
        internal ProcessLimitInfo[] Processes;
    }

    internal sealed class LimiterService : IDisposable
    {
        internal const int PollIntervalMilliseconds = 750;

        private sealed class CandidateProcess
        {
            internal Process Process;
            internal LimiterPolicy Policy;
        }

        private sealed class TrackedProcess
        {
            internal string Name;
            internal bool Applied;
            internal string LastError;
            internal DateTime LastErrorLogUtc;
            internal DateTime LastCorrectionLogUtc;
        }

        private volatile LimiterPolicy[] _policies = new LimiterPolicy[0];
        private readonly Thread _worker;
        private readonly ManualResetEvent _stopEvent = new ManualResetEvent(false);
        private readonly ManualResetEvent _wakeEvent = new ManualResetEvent(false);
        private readonly object _statusGate = new object();
        private readonly Dictionary<int, TrackedProcess> _tracked =
            new Dictionary<int, TrackedProcess>();

        private bool _disposed;
        private bool _hasScanned;
        private DateTime _lastScan;
        private string _lastError;
        private string _lastAction;
        private DateTime _lastActionTime;
        private int _targetCount;
        private int _appliedCount;
        private int _errorCount;
        private ProcessLimitInfo[] _lastProcesses = new ProcessLimitInfo[0];

        internal LimiterService()
        {
            _worker = new Thread(WorkerLoop);
            _worker.IsBackground = true;
            _worker.Name = "ProcessLimiter";
        }

        internal void Start()
        {
            if (!_worker.IsAlive)
            {
                _worker.Start();
            }
        }

        /// <summary>
        /// 当前生效的规则快照。策略数组整体替换，读取无需加锁。
        /// </summary>
        internal LimiterPolicy[] GetPolicies()
        {
            return _policies;
        }

        /// <summary>
        /// 用规则列表替换现有策略；每条规则按自己的优先级和 CPU 核心持续校正。
        /// </summary>
        internal void SetRules(CustomProcessRule[] rules)
        {
            if (_disposed)
            {
                return;
            }

            List<LimiterPolicy> policies = new List<LimiterPolicy>();
            if (rules != null)
            {
                int customCount = 0;
                for (int i = 0; i < rules.Length && customCount < CustomProcesses.MaxCount; i++)
                {
                    CustomProcessRule rule = rules[i];
                    if (rule == null)
                    {
                        continue;
                    }

                    string name;
                    string error;
                    if (!CustomProcesses.TryNormalize(rule.ProcessName, out name, out error))
                    {
                        continue;
                    }

                    bool exists = false;
                    for (int n = 0; n < policies.Count; n++)
                    {
                        if (string.Equals(
                                policies[n].ProcessName,
                                name,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }

                    if (exists)
                    {
                        continue;
                    }

                    if (!CustomProcesses.IsSupportedPriorityClass(rule.PriorityClass))
                    {
                        continue;
                    }

                    policies.Add(LimiterPolicy.Custom(
                        name,
                        rule.PriorityClass,
                        CustomProcesses.GetPriorityText(rule.PriorityClass),
                        rule.AffinityMask));
                    customCount++;
                }
            }

            _policies = policies.ToArray();
            _wakeEvent.Set();
        }

        internal void RefreshNow()
        {
            if (!_disposed)
            {
                _wakeEvent.Set();
            }
        }

        internal void Stop()
        {
            if (_disposed)
            {
                return;
            }

            _stopEvent.Set();
            _wakeEvent.Set();

            try
            {
                if (_worker.IsAlive)
                {
                    _worker.Join(2500);
                }
            }
            catch
            {
                // 退出路径不再抛出异常。
            }
        }

        internal LimiterStatus GetStatus()
        {
            lock (_statusGate)
            {
                LimiterStatus status = new LimiterStatus();
                status.HasScanned = _hasScanned;
                status.TargetCount = _targetCount;
                status.AppliedCount = _appliedCount;
                status.ErrorCount = _errorCount;
                status.LastScan = _lastScan;
                status.LastError = _lastError;
                status.LastAction = _lastAction;
                status.LastActionTime = _lastActionTime;
                status.Processes = new ProcessLimitInfo[_lastProcesses.Length];

                for (int i = 0; i < _lastProcesses.Length; i++)
                {
                    status.Processes[i] = _lastProcesses[i].Clone();
                }

                return status;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Stop();
            _disposed = true;
            _stopEvent.Close();
            _wakeEvent.Close();
        }

        private void WorkerLoop()
        {
            while (true)
            {
                if (_stopEvent.WaitOne(0))
                {
                    break;
                }

                try
                {
                    ScanOnce();
                }
                catch (Exception ex)
                {
                    Logger.Write("扫描异常：" + ex);
                }

                int result = WaitHandle.WaitAny(
                    new WaitHandle[] { _stopEvent, _wakeEvent },
                    PollIntervalMilliseconds);

                if (result == 0)
                {
                    break;
                }

                if (result == 1)
                {
                    _wakeEvent.Reset();
                }
            }
        }

        private void ScanOnce()
        {
            List<CandidateProcess> candidates = new List<CandidateProcess>();
            HashSet<int> seenPids = new HashSet<int>();
            LimiterPolicy[] policies = _policies;

            for (int n = 0; n < policies.Length; n++)
            {
                LimiterPolicy policy = policies[n];
                Process[] found = Process.GetProcessesByName(policy.ProcessName);

                for (int i = 0; i < found.Length; i++)
                {
                    Process process = found[i];
                    try
                    {
                        int pid = process.Id;
                        if (seenPids.Add(pid))
                        {
                            CandidateProcess candidate = new CandidateProcess();
                            candidate.Process = process;
                            candidate.Policy = policy;
                            candidates.Add(candidate);
                        }
                        else
                        {
                            process.Dispose();
                        }
                    }
                    catch
                    {
                        process.Dispose();
                    }
                }
            }

            List<ProcessLimitInfo> results = new List<ProcessLimitInfo>();
            HashSet<int> alivePids = new HashSet<int>();
            string lastError = null;

            for (int i = 0; i < candidates.Count; i++)
            {
                CandidateProcess candidate = candidates[i];
                Process process = candidate.Process;

                try
                {
                    ProcessLimitInfo info = ApplyLimit(process, candidate.Policy, alivePids);
                    if (info != null)
                    {
                        results.Add(info);
                        if (!string.IsNullOrEmpty(info.Error))
                        {
                            lastError = info.Error;
                        }
                    }
                }
                catch (Exception ex)
                {
                    int pid = 0;
                    string name = candidate.Policy.ProcessName + ".exe";
                    try
                    {
                        pid = process.Id;
                        name = process.ProcessName + ".exe";
                    }
                    catch
                    {
                        // 进程已经退出。
                    }

                    ProcessLimitInfo info = new ProcessLimitInfo();
                    info.Pid = pid;
                    info.Name = name;
                    info.Policy = candidate.Policy;
                    info.Error = "处理失败：" + ex.Message;
                    results.Add(info);

                    if (pid != 0)
                    {
                        alivePids.Add(pid);
                    }

                    lastError = info.Error;
                }
                finally
                {
                    process.Dispose();
                }
            }

            RemoveExitedProcesses(alivePids);

            int appliedCount = 0;
            int errorCount = 0;
            for (int i = 0; i < results.Count; i++)
            {
                if (results[i].Succeeded)
                {
                    appliedCount++;
                }
                else
                {
                    errorCount++;
                }
            }

            ProcessLimitInfo[] snapshot = new ProcessLimitInfo[results.Count];
            for (int i = 0; i < results.Count; i++)
            {
                snapshot[i] = results[i].Clone();
            }

            lock (_statusGate)
            {
                _hasScanned = true;
                _lastScan = DateTime.Now;
                _targetCount = results.Count;
                _appliedCount = appliedCount;
                _errorCount = errorCount;
                _lastError = lastError;
                _lastProcesses = snapshot;
            }
        }

        private ProcessLimitInfo ApplyLimit(
            Process process,
            LimiterPolicy policy,
            HashSet<int> alivePids)
        {
            ProcessLimitInfo info = new ProcessLimitInfo();
            info.Pid = process.Id;
            info.Name = process.ProcessName + ".exe";
            info.Policy = policy;
            alivePids.Add(info.Pid);

            IntPtr handle = NativeMethods.OpenProcess(
                NativeMethods.PROCESS_SET_INFORMATION
                | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                false,
                info.Pid);

            if (handle == IntPtr.Zero)
            {
                return null;
            }

            bool priorityOk = false;
            bool affinityOk = false;
            bool changedPriority = false;
            bool changedAffinity = false;
            string error = null;

            try
            {
                uint currentPriority = NativeMethods.GetPriorityClass(handle);
                if (currentPriority == 0)
                {
                    error = DescribeError("读取优先级", Marshal.GetLastWin32Error());
                }
                else if (currentPriority == policy.PriorityClass)
                {
                    priorityOk = true;
                }
                else if (NativeMethods.SetPriorityClass(handle, policy.PriorityClass))
                {
                    priorityOk = true;
                    changedPriority = true;
                }
                else
                {
                    error = DescribeError(
                        "设置" + policy.PriorityText + "优先级",
                        Marshal.GetLastWin32Error());
                }

                UIntPtr currentMask;
                UIntPtr systemMask;
                if (!NativeMethods.GetProcessAffinityMask(
                        handle,
                        out currentMask,
                        out systemMask))
                {
                    error = AppendError(
                        error,
                        DescribeError(
                            "读取 CPU 相关性",
                            Marshal.GetLastWin32Error()));
                }
                else
                {
                    UIntPtr desiredMask = policy.HasAffinity
                        ? policy.AffinityMask
                        : systemMask;

                    if (currentMask == desiredMask)
                    {
                        affinityOk = true;
                    }
                    else if (NativeMethods.SetProcessAffinityMask(
                            handle,
                            desiredMask))
                    {
                        affinityOk = true;
                        changedAffinity = true;
                    }
                    else
                    {
                        error = AppendError(
                            error,
                            DescribeError(
                                "设置 CPU 核心（" + policy.AffinityText + "）",
                                Marshal.GetLastWin32Error()));
                    }
                }
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }

            info.PriorityOk = priorityOk;
            info.AffinityOk = affinityOk;
            info.Error = error;

            UpdateTracking(info, info.Succeeded, changedPriority || changedAffinity);

            bool shouldRecord = changedPriority || changedAffinity;

            if (shouldRecord && info.Succeeded)
            {
                lock (_statusGate)
                {
                    _lastAction = info.Name + " (PID " + info.Pid + ") "
                                  + policy.ActionText;
                    _lastActionTime = DateTime.Now;
                }
            }

            return info;
        }

        private static string AppendError(string current, string next)
        {
            if (string.IsNullOrEmpty(current))
            {
                return next;
            }

            return current + "；" + next;
        }

        private void UpdateTracking(ProcessLimitInfo info, bool applied, bool changed)
        {
            TrackedProcess tracked;
            if (!_tracked.TryGetValue(info.Pid, out tracked))
            {
                tracked = new TrackedProcess();
                tracked.Name = info.Name;
                _tracked[info.Pid] = tracked;
            }

            DateTime now = DateTime.UtcNow;

            if (applied)
            {
                if (!tracked.Applied)
                {
                    Logger.Write(
                        "已应用 " + info.Name + " (PID " + info.Pid
                        + ")：" + info.Policy.PolicyText);
                }
                else if (changed
                    && (now - tracked.LastCorrectionLogUtc).TotalSeconds >= 30)
                {
                    Logger.Write(
                        "检测到设置被改回，已重新校正 " + info.Name
                        + " (PID " + info.Pid + ")：" + info.Policy.PolicyText);
                    tracked.LastCorrectionLogUtc = now;
                }

                tracked.Applied = true;
                tracked.LastError = null;
            }
            else
            {
                if (tracked.Applied
                    || tracked.LastError != info.Error
                    || (now - tracked.LastErrorLogUtc).TotalSeconds >= 60)
                {
                    Logger.Write(
                        "应用失败 " + info.Name + " (PID " + info.Pid
                        + ")：" + (info.Error ?? "未知错误"));
                    tracked.LastErrorLogUtc = now;
                }

                tracked.Applied = false;
                tracked.LastError = info.Error;
            }
        }

        private void RemoveExitedProcesses(HashSet<int> alivePids)
        {
            List<int> removed = new List<int>();
            foreach (KeyValuePair<int, TrackedProcess> pair in _tracked)
            {
                if (!alivePids.Contains(pair.Key))
                {
                    removed.Add(pair.Key);
                    Logger.Write(
                        "进程已退出或已移出监控 " + pair.Value.Name
                        + " (PID " + pair.Key + ")");
                }
            }

            for (int i = 0; i < removed.Count; i++)
            {
                _tracked.Remove(removed[i]);
            }
        }

        private static string DescribeError(string action, int errorCode)
        {
            string detail;
            switch (errorCode)
            {
                case 5:
                    detail = "拒绝访问（需要管理员权限，或被保护）";
                    break;
                case 6:
                    detail = "进程已退出";
                    break;
                case 0:
                    detail = "操作失败";
                    break;
                default:
                    detail = "Windows 错误 " + errorCode;
                    break;
            }

            return action + "：" + detail;
        }
    }
}
