using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using ProcessLimiter;

internal static class Selftest
{
    private const long Cpu23Mask = 1L << 23;
    private static int _failures;

    private static int Main()
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        string logPath = Logger.FilePath;
        string logBefore = ReadLog(logPath);

        Process first = null;
        Process second = null;
        Process third = null;

        try
        {
            VerifyParsing();

            string firstPath = Path.Combine(directory, "ruleTestA.exe");
            string secondPath = Path.Combine(directory, "ruleTestB.exe");
            string thirdPath = Path.Combine(directory, "ruleTestC.exe");
            File.Copy(firstPath, secondPath, true);
            File.Copy(firstPath, thirdPath, true);

            first = StartDummy(firstPath);
            second = StartDummy(secondPath);
            third = StartDummy(thirdPath);
            Thread.Sleep(900);

            Require(first != null && second != null && third != null,
                "three test dummies started");
            if (first == null || second == null || third == null)
            {
                throw new Exception("Failed to start all test dummies.");
            }

            first.PriorityClass = ProcessPriorityClass.High;
            second.PriorityClass = ProcessPriorityClass.AboveNormal;
            third.PriorityClass = ProcessPriorityClass.Normal;
            first.ProcessorAffinity = new IntPtr(0x7);
            second.ProcessorAffinity = new IntPtr(0xF);
            third.ProcessorAffinity = new IntPtr(0x7);

            CustomProcessRule[] rules = new CustomProcessRule[]
            {
                Rule("ruleTestA", NativeMethods.IDLE_PRIORITY_CLASS, Cpu23Mask),
                Rule("ruleTestB", NativeMethods.NORMAL_PRIORITY_CLASS, 0x3),
                Rule("ruleTestC", NativeMethods.BELOW_NORMAL_PRIORITY_CLASS, 0)
            };

            using (LimiterService service = new LimiterService())
            {
                Require(service.GetPolicies().Length == 0,
                    "service starts without any built-in target");

                service.SetRules(rules);
                service.Start();

                Require(service.GetPolicies().Length == 3,
                    "three rules are active");
                ValidatePolicy(service, "ruleTestA",
                    NativeMethods.IDLE_PRIORITY_CLASS, Cpu23Mask, "23");
                ValidatePolicy(service, "ruleTestB",
                    NativeMethods.NORMAL_PRIORITY_CLASS, 0x3, "0-1");
                ValidatePolicy(service, "ruleTestC",
                    NativeMethods.BELOW_NORMAL_PRIORITY_CLASS, 0, "全部");

                Thread.Sleep(2600);

                RequirePriority(first.Id, ProcessPriorityClass.Idle,
                    "rule A sets Low priority");
                RequireAffinity(first.Id, Cpu23Mask,
                    "rule A binds CPU 23");
                RequirePriority(second.Id, ProcessPriorityClass.Normal,
                    "rule B sets Normal priority");
                RequireAffinity(second.Id, 0x3,
                    "rule B binds CPU 0-1");
                RequirePriority(third.Id, ProcessPriorityClass.BelowNormal,
                    "rule C sets BelowNormal priority");
                RequireAffinity(third.Id, FullCpuMask(),
                    "rule C allows all CPU cores");

                LimiterStatus status = service.GetStatus();
                Console.WriteLine(
                    "scan: hasScanned={0}, targets={1}, applied={2}, errors={3}, lastError={4}",
                    status.HasScanned,
                    status.TargetCount,
                    status.AppliedCount,
                    status.ErrorCount,
                    status.LastError);

                Require(status.HasScanned, "status has scanned");
                Require(status.TargetCount == 3, "three targets are listed");
                Require(status.AppliedCount == 3, "all three rules are applied");
                Require(status.ErrorCount == 0, "no policy errors");
                Require(status.Processes.Length == 3, "three process rows");
                RequireSucceeded(FindInfo(status, "ruleTestA.exe"), "rule A report");
                RequireSucceeded(FindInfo(status, "ruleTestB.exe"), "rule B report");
                RequireSucceeded(FindInfo(status, "ruleTestC.exe"), "rule C report");

                string logText = ReadAppendedLog(logPath, logBefore);
                Require(logText.Contains("低优先级，仅使用 CPU 23"),
                    "log records the Low + CPU 23 policy");
                Require(logText.Contains("正常优先级，仅使用 CPU 0-1"),
                    "log records the Normal + CPU 0-1 policy");
                Require(logText.Contains("低于正常优先级，不限制 CPU 核心"),
                    "log records the BelowNormal + all cores policy");

                // 运行中改坏设置，验证三条规则都会被自动校正。
                first.PriorityClass = ProcessPriorityClass.High;
                first.ProcessorAffinity = new IntPtr(0x7);
                second.PriorityClass = ProcessPriorityClass.AboveNormal;
                second.ProcessorAffinity = new IntPtr(0xF);
                third.PriorityClass = ProcessPriorityClass.High;
                third.ProcessorAffinity = new IntPtr(0x3);
                Thread.Sleep(2600);

                RequirePriority(first.Id, ProcessPriorityClass.Idle,
                    "rule A is restored");
                RequireAffinity(first.Id, Cpu23Mask,
                    "rule A CPU 23 is restored");
                RequirePriority(second.Id, ProcessPriorityClass.Normal,
                    "rule B is restored");
                RequireAffinity(second.Id, 0x3,
                    "rule B CPU 0-1 is restored");
                RequirePriority(third.Id, ProcessPriorityClass.BelowNormal,
                    "rule C is restored");
                RequireAffinity(third.Id, FullCpuMask(),
                    "rule C all cores is restored");

                string correctedLog = ReadAppendedLog(logPath, logBefore);
                Require(correctedLog.Contains("已重新校正 ruleTestA.exe"),
                    "log records correction of rule A");
                Require(correctedLog.Contains("已重新校正 ruleTestB.exe"),
                    "log records correction of rule B");
                Require(correctedLog.Contains("已重新校正 ruleTestC.exe"),
                    "log records correction of rule C");

                // 稳态下不应反复刷“被改回”的日志。
                string steadyLog = ReadLog(logPath);
                Thread.Sleep(1900);
                Require(ReadLog(logPath) == steadyLog,
                    "steady state writes no repeated correction logs");

                // 修改规则 A 为“正常 + 全部核心”，验证会恢复全部核心。
                CustomProcessRule[] updated = new CustomProcessRule[]
                {
                    Rule("ruleTestA", NativeMethods.NORMAL_PRIORITY_CLASS, 0),
                    rules[1],
                    rules[2]
                };
                service.SetRules(updated);
                Thread.Sleep(2600);

                RequirePriority(first.Id, ProcessPriorityClass.Normal,
                    "rule A follows the updated Normal priority");
                RequireAffinity(first.Id, FullCpuMask(),
                    "rule A is restored to all CPU cores");
                ValidatePolicy(service, "ruleTestA",
                    NativeMethods.NORMAL_PRIORITY_CLASS, 0, "全部");

                // 删除规则 A 后不再监控它，其余规则继续生效。
                service.SetRules(new CustomProcessRule[] { rules[1], rules[2] });
                Thread.Sleep(1600);
                Require(service.GetPolicies().Length == 2,
                    "removed rule is no longer active");
                status = service.GetStatus();
                Require(status.TargetCount == 2,
                    "removed target is no longer listed");
                Require(FindInfo(status, "ruleTestA.exe") == null,
                    "rule A is no longer listed");
                Require(FindInfo(status, "ruleTestB.exe") != null,
                    "rule B is still listed");

                service.SetRules(new CustomProcessRule[0]);
                Thread.Sleep(1600);
                Require(service.GetPolicies().Length == 0,
                    "all rules can be cleared");
                Require(service.GetStatus().TargetCount == 0,
                    "no targets are listed after clearing");
            }
        }
        catch (Exception ex)
        {
            _failures++;
            Console.WriteLine("EXCEPTION: " + ex);
        }
        finally
        {
            Kill(third);
            Kill(second);
            Kill(first);
        }

        if (_failures == 0)
        {
            Console.WriteLine("SELFTEST PASS");
            return 0;
        }

        Console.WriteLine("SELFTEST FAIL: " + _failures + " check(s) failed");
        return 1;
    }

    private static void VerifyParsing()
    {
        string[] priorityTexts = new string[]
        {
            "低", "低于正常", "正常", "高于正常", "高"
        };
        uint[] priorityClasses = new uint[]
        {
            NativeMethods.IDLE_PRIORITY_CLASS,
            NativeMethods.BELOW_NORMAL_PRIORITY_CLASS,
            NativeMethods.NORMAL_PRIORITY_CLASS,
            NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
            NativeMethods.HIGH_PRIORITY_CLASS
        };
        for (int i = 0; i < priorityTexts.Length; i++)
        {
            uint mappedClass;
            Require(CustomProcesses.TryGetPriorityClass(
                    priorityTexts[i], out mappedClass)
                && mappedClass == priorityClasses[i]
                && CustomProcesses.GetPriorityText(mappedClass) == priorityTexts[i],
                "priority text maps correctly: " + priorityTexts[i]);
        }

        string parseError;
        UIntPtr parsedMask;
        Require(CustomProcesses.TryParseCpuList(
                "0-3,5", out parsedMask, out parseError)
            && parsedMask.ToUInt64() == 0x2F
            && CustomProcesses.FormatCpuList(parsedMask) == "0-3,5",
            "CPU core list parses and formats");
        Require(CustomProcesses.TryParseCpuList(
                "", out parsedMask, out parseError)
            && parsedMask == UIntPtr.Zero,
            "empty CPU list means all cores");
        Require(CustomProcesses.TryParseCpuList(
                "全部", out parsedMask, out parseError)
            && parsedMask == UIntPtr.Zero,
            "text '全部' means all cores");
        Require(!CustomProcesses.TryParseCpuList(
                Environment.ProcessorCount.ToString(),
                out parsedMask,
                out parseError)
            && parseError != null,
            "out-of-range CPU core is rejected");
        Require(!CustomProcesses.TryParseCpuList(
                "3-0", out parsedMask, out parseError)
            && parseError != null,
            "reversed CPU range is rejected");

        string[] parsed = CustomProcesses.ParseNames(
            " \"C:\\Program Files\\My App.exe\"  ruleTestA.exe,ruleTESTA ",
            out parseError);
        Require(parsed != null && parseError == null,
            "name input parses without error");
        Require(parsed != null && parsed.Length == 2
            && parsed[0] == "My App" && parsed[1] == "ruleTestA",
            "name input is normalized, quoted and de-duplicated");
        Require(CustomProcesses.ParseNames("", out parseError) != null
            && parseError == null,
            "empty name input is allowed");
        Require(CustomProcesses.ParseNames("bad*name", out parseError) == null
            && parseError != null,
            "invalid process name is rejected");

        string selfName;
        using (Process self = Process.GetCurrentProcess())
        {
            selfName = self.ProcessName;
        }

        Require(CustomProcesses.ParseNames(selfName, out parseError) == null
            && parseError != null,
            "the limiter always rejects its own process name");

        string rulesPath = Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "custom-rules-test.txt");
        CustomProcessRule[] savedRules = new CustomProcessRule[]
        {
            Rule("ruleTestA", NativeMethods.NORMAL_PRIORITY_CLASS, 0x2F),
            Rule("ruleTestB", NativeMethods.HIGH_PRIORITY_CLASS, 0)
        };
        CustomProcesses.SaveToFile(rulesPath, savedRules);
        CustomProcessRule[] loadedRules = CustomProcesses.LoadFromFile(rulesPath);
        Require(loadedRules.Length == 2
            && loadedRules[0].ProcessName == "ruleTestA"
            && loadedRules[0].PriorityClass == NativeMethods.NORMAL_PRIORITY_CLASS
            && loadedRules[0].AffinityMask.ToUInt64() == 0x2F
            && loadedRules[1].ProcessName == "ruleTestB"
            && loadedRules[1].PriorityClass == NativeMethods.HIGH_PRIORITY_CLASS
            && loadedRules[1].AffinityMask == UIntPtr.Zero,
            "rule file round-trips priority and CPU");

        File.WriteAllLines(
            rulesPath, new string[] { "legacyName" }, new UTF8Encoding(false));
        loadedRules = CustomProcesses.LoadFromFile(rulesPath);
        Require(loadedRules.Length == 1
            && loadedRules[0].ProcessName == "legacyName"
            && loadedRules[0].PriorityClass == NativeMethods.IDLE_PRIORITY_CLASS
            && loadedRules[0].AffinityMask.ToUInt64() == (ulong)Cpu23Mask,
            "one-field rule line defaults to Low + CPU 23");
        File.Delete(rulesPath);
    }

    private static void ValidatePolicy(
        LimiterService service,
        string processName,
        uint priorityClass,
        long affinityMask,
        string affinityText)
    {
        LimiterPolicy policy = FindPolicy(service.GetPolicies(), processName);
        Require(policy != null, "policy for " + processName + " exists");
        if (policy == null)
        {
            return;
        }

        Require(policy.PriorityClass == priorityClass,
            processName + " policy has the expected priority");
        Require(policy.AffinityMask.ToUInt64() == (ulong)affinityMask
            && policy.AffinityText == affinityText,
            processName + " policy has the expected CPU cores");
    }

    private static CustomProcessRule Rule(string name, uint priorityClass, long mask)
    {
        CustomProcessRule rule = new CustomProcessRule();
        rule.ProcessName = name;
        rule.PriorityClass = priorityClass;
        rule.AffinityMask = new UIntPtr((ulong)mask);
        return rule;
    }

    private static LimiterPolicy FindPolicy(
        LimiterPolicy[] policies, string processName)
    {
        for (int i = 0; i < policies.Length; i++)
        {
            if (policies[i].ProcessName == processName)
            {
                return policies[i];
            }
        }

        return null;
    }

    private static ProcessLimitInfo FindInfo(LimiterStatus status, string name)
    {
        for (int i = 0; i < status.Processes.Length; i++)
        {
            if (status.Processes[i].Name == name)
            {
                return status.Processes[i];
            }
        }

        return null;
    }

    private static void RequireSucceeded(ProcessLimitInfo info, string phase)
    {
        Require(info != null, phase + ": process report exists");
        if (info == null)
        {
            return;
        }

        Require(info.PriorityOk, phase + ": priority applied");
        Require(info.AffinityOk, phase + ": CPU affinity applied");
        Require(info.Succeeded, phase + ": overall success");
        Require(string.IsNullOrEmpty(info.Error), phase + ": no error");
    }

    private static long FullCpuMask()
    {
        int count = Environment.ProcessorCount;
        if (count >= 64)
        {
            return -1L;
        }

        return (long)((1UL << count) - 1);
    }

    private static string ReadLog(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ReadAppendedLog(string path, string before)
    {
        string after = ReadLog(path);
        if (before.Length > 0 && after.StartsWith(before, StringComparison.Ordinal))
        {
            return after.Substring(before.Length);
        }

        return after;
    }

    private static Process StartDummy(string path)
    {
        ProcessStartInfo startInfo = new ProcessStartInfo(path);
        startInfo.UseShellExecute = false;
        return Process.Start(startInfo);
    }

    private static void RequirePriority(
        int pid,
        ProcessPriorityClass expected,
        string phase)
    {
        using (Process process = Process.GetProcessById(pid))
        {
            ProcessPriorityClass priority = process.PriorityClass;
            Console.WriteLine(
                "{0} priority: {1} (expected {2})", phase, priority, expected);
            Require(priority == expected, phase + " priority is " + expected);
        }
    }

    private static void RequireAffinity(int pid, long expectedMask, string phase)
    {
        using (Process process = Process.GetProcessById(pid))
        {
            long mask = process.ProcessorAffinity.ToInt64();
            Console.WriteLine(
                "{0} affinity: 0x{1:X} (expected 0x{2:X})",
                phase,
                mask,
                expectedMask);
            Require(mask == expectedMask, phase + " affinity is 0x"
                + expectedMask.ToString("X"));
        }
    }

    private static void Require(bool condition, string description)
    {
        if (condition)
        {
            Console.WriteLine("PASS: " + description);
            return;
        }

        _failures++;
        Console.WriteLine("FAIL: " + description);
    }

    private static void Kill(Process process)
    {
        if (process == null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(2000);
            }
        }
        catch
        {
            // 测试清理阶段忽略错误。
        }
        finally
        {
            process.Dispose();
        }
    }
}
