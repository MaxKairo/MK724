using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProcessLimiter
{
    /// <summary>
    /// 一条自定义监控规则：进程名、优先级和允许使用的 CPU 核心。
    /// AffinityMask 为 0 表示全部核心。
    /// </summary>
    internal sealed class CustomProcessRule
    {
        internal string ProcessName;
        internal uint PriorityClass;
        internal UIntPtr AffinityMask;

        internal CustomProcessRule Clone()
        {
            CustomProcessRule copy = new CustomProcessRule();
            copy.ProcessName = ProcessName;
            copy.PriorityClass = PriorityClass;
            copy.AffinityMask = AffinityMask;
            return copy;
        }
    }

    /// <summary>
    /// 自定义规则：解析输入、校验进程名与 CPU 核心，并保存到本地配置。
    /// </summary>
    internal static class CustomProcesses
    {
        internal const int MaxCount = 32;
        internal const string AllCoresText = "全部";
        private const int MaxNameLength = 64;

        internal static readonly string[] PriorityTexts = new string[]
        {
            "低", "低于正常", "正常", "高于正常", "高"
        };

        private static readonly uint[] PriorityClasses = new uint[]
        {
            NativeMethods.IDLE_PRIORITY_CLASS,
            NativeMethods.BELOW_NORMAL_PRIORITY_CLASS,
            NativeMethods.NORMAL_PRIORITY_CLASS,
            NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS,
            NativeMethods.HIGH_PRIORITY_CLASS
        };

        private static readonly char[] InvalidNameChars =
            new char[] { ':', '*', '?', '"', '<', '>', '|', '\0' };
        private static readonly char[] PathSeparators = new char[] { '\\', '/' };
        private static readonly char[] CpuSeparators =
            new char[] { ',', '，', '、', ';', '；', ' ', '\t', '\r', '\n' };

        internal static bool TryGetPriorityClass(string text, out uint priorityClass)
        {
            priorityClass = 0;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            string trimmed = text.Trim();
            for (int i = 0; i < PriorityTexts.Length; i++)
            {
                if (PriorityTexts[i] == trimmed)
                {
                    priorityClass = PriorityClasses[i];
                    return true;
                }
            }

            return false;
        }

        internal static string GetPriorityText(uint priorityClass)
        {
            for (int i = 0; i < PriorityClasses.Length; i++)
            {
                if (PriorityClasses[i] == priorityClass)
                {
                    return PriorityTexts[i];
                }
            }

            return "低";
        }

        internal static bool IsSupportedPriorityClass(uint priorityClass)
        {
            for (int i = 0; i < PriorityClasses.Length; i++)
            {
                if (PriorityClasses[i] == priorityClass)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 把进程名输入拆分成多个进程名。可带 .exe 后缀或路径，用空格、逗号或分号分隔；
        /// 带空格的路径请用双引号括起来。出错时返回 null。
        /// </summary>
        internal static string[] ParseNames(string input, out string error)
        {
            error = null;
            List<string> names = new List<string>();

            if (string.IsNullOrEmpty(input) || input.Trim().Length == 0)
            {
                return names.ToArray();
            }

            List<string> tokens = SplitTokens(input);
            for (int i = 0; i < tokens.Count; i++)
            {
                string name;
                string tokenError;
                if (!TryNormalize(tokens[i], out name, out tokenError))
                {
                    error = tokenError;
                    return null;
                }

                if (!ContainsIgnoreCase(names, name))
                {
                    names.Add(name);
                }
            }

            return names.ToArray();
        }

        /// <summary>
        /// 校验并规范化单个进程名：可带路径或 .exe 后缀，最终只保留进程名。
        /// </summary>
        internal static bool TryNormalize(string raw, out string name, out string error)
        {
            name = null;
            error = null;

            if (string.IsNullOrEmpty(raw))
            {
                error = "进程名不能为空。";
                return false;
            }

            string token = raw.Trim();
            if (token.Length >= 2 && token[0] == '"' && token[token.Length - 1] == '"')
            {
                token = token.Substring(1, token.Length - 2).Trim();
            }

            int separator = token.LastIndexOfAny(PathSeparators);
            if (separator >= 0)
            {
                token = token.Substring(separator + 1);
            }

            if (token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                token = token.Substring(0, token.Length - 4);
            }

            token = token.Trim();
            if (token.Length == 0)
            {
                error = "进程名不能为空。";
                return false;
            }

            if (token.Length > MaxNameLength)
            {
                error = "进程名过长：" + Shorten(token);
                return false;
            }

            if (token == "." || token == ".." || token.IndexOfAny(InvalidNameChars) >= 0)
            {
                error = "进程名包含非法字符：" + Shorten(token);
                return false;
            }

            string selfName;
            try
            {
                using (Process self = Process.GetCurrentProcess())
                {
                    selfName = self.ProcessName;
                }
            }
            catch
            {
                selfName = null;
            }

            if (selfName != null
                && string.Equals(token, selfName, StringComparison.OrdinalIgnoreCase))
            {
                error = "不能添加本程序自身（" + Shorten(token) + "）。";
                return false;
            }

            name = token;
            return true;
        }

        /// <summary>
        /// 解析 CPU 核心列表，例如 "23"、"0-3,5"。留空、"全部" 或 "*" 表示不限制核心。
        /// </summary>
        internal static bool TryParseCpuList(string input, out UIntPtr mask, out string error)
        {
            mask = UIntPtr.Zero;
            error = null;

            string text = input == null ? string.Empty : input.Trim();
            if (text.Length == 0
                || text == AllCoresText
                || text == "全部核心"
                || text == "*"
                || text.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            int limit = GetCoreLimit();
            string[] tokens = text.Split(CpuSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                error = "请填写有效的 CPU 核心，例如 23 或 0-3,5。";
                return false;
            }

            ulong bits = 0;
            for (int i = 0; i < tokens.Length; i++)
            {
                string token = tokens[i].Trim();
                int dash = token.IndexOf('-');
                int start;
                int end;

                if (dash > 0)
                {
                    if (!int.TryParse(
                            token.Substring(0, dash).Trim(),
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out start)
                        || !int.TryParse(
                            token.Substring(dash + 1).Trim(),
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out end))
                    {
                        error = "CPU 核心格式不正确：" + Shorten(token);
                        return false;
                    }

                    if (start > end)
                    {
                        error = "CPU 核心范围不正确：" + Shorten(token);
                        return false;
                    }
                }
                else
                {
                    if (!int.TryParse(
                            token,
                            NumberStyles.None,
                            CultureInfo.InvariantCulture,
                            out start))
                    {
                        error = "CPU 核心格式不正确：" + Shorten(token);
                        return false;
                    }

                    end = start;
                }

                if (start < 0 || end >= limit)
                {
                    error = "CPU 核心需在 0-" + (limit - 1)
                        + " 之间（本机 " + Environment.ProcessorCount + " 个逻辑处理器）。";
                    return false;
                }

                for (int cpu = start; cpu <= end; cpu++)
                {
                    bits |= 1UL << cpu;
                }
            }

            if (bits == 0)
            {
                error = "请填写有效的 CPU 核心，例如 23 或 0-3,5。";
                return false;
            }

            mask = new UIntPtr(bits);
            return true;
        }

        /// <summary>
        /// 把掩码格式化为紧凑的 CPU 列表，例如 "23"、"0-3,5"；0 表示全部核心。
        /// </summary>
        internal static string FormatCpuList(UIntPtr mask)
        {
            ulong bits = mask.ToUInt64();
            if (bits == 0)
            {
                return AllCoresText;
            }

            StringBuilder builder = new StringBuilder();
            int index = 0;
            while (index < 64)
            {
                if ((bits & (1UL << index)) == 0)
                {
                    index++;
                    continue;
                }

                int start = index;
                while (index + 1 < 64 && (bits & (1UL << (index + 1))) != 0)
                {
                    index++;
                }

                int end = index;
                if (builder.Length > 0)
                {
                    builder.Append(",");
                }

                if (start == end)
                {
                    builder.Append(start);
                }
                else
                {
                    builder.Append(start).Append("-").Append(end);
                }

                index++;
            }

            return builder.ToString();
        }

        internal static string Summarize(CustomProcessRule[] rules)
        {
            if (rules == null || rules.Length == 0)
            {
                return "（无）";
            }

            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < rules.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append("、");
                }

                CustomProcessRule rule = rules[i];
                builder.Append(rule.ProcessName).Append(".exe[")
                    .Append(GetPriorityText(rule.PriorityClass))
                    .Append(" / CPU ").Append(FormatCpuList(rule.AffinityMask))
                    .Append("]");
            }

            return builder.ToString();
        }

        internal static CustomProcessRule[] Load()
        {
            string path = GetConfigPath();
            if (path == null)
            {
                return new CustomProcessRule[0];
            }

            return LoadFromFile(path);
        }

        internal static CustomProcessRule[] LoadFromFile(string path)
        {
            List<CustomProcessRule> rules = new List<CustomProcessRule>();
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return rules.ToArray();
                }

                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (line == null || line.Trim().Length == 0)
                    {
                        continue;
                    }

                    string[] parts = line.Split(new char[] { '\t' }, 3);
                    string name;
                    string nameError;
                    if (!TryNormalize(parts[0], out name, out nameError))
                    {
                        continue;
                    }

                    uint priorityClass = NativeMethods.IDLE_PRIORITY_CLASS;
                    UIntPtr mask = new UIntPtr(1UL << 23);

                    if (parts.Length >= 2)
                    {
                        if (!TryGetPriorityClass(parts[1], out priorityClass))
                        {
                            continue;
                        }

                        if (parts.Length >= 3)
                        {
                            UIntPtr parsedMask;
                            string cpuError;
                            if (!TryParseCpuList(parts[2], out parsedMask, out cpuError))
                            {
                                continue;
                            }

                            mask = parsedMask;
                        }
                        else
                        {
                            mask = UIntPtr.Zero;
                        }
                    }

                    if (FindIndex(rules, name) >= 0)
                    {
                        continue;
                    }

                    CustomProcessRule rule = new CustomProcessRule();
                    rule.ProcessName = name;
                    rule.PriorityClass = priorityClass;
                    rule.AffinityMask = mask;
                    rules.Add(rule);

                    if (rules.Count >= MaxCount)
                    {
                        break;
                    }
                }
            }
            catch
            {
                // 读取失败时返回已经读到的规则。
            }

            return rules.ToArray();
        }

        internal static void Save(CustomProcessRule[] rules)
        {
            try
            {
                string path = GetConfigPath();
                if (path == null)
                {
                    return;
                }

                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                SaveToFile(path, rules);
            }
            catch (Exception ex)
            {
                Logger.Write("保存自定义进程失败：" + ex.Message);
            }
        }

        internal static void SaveToFile(string path, CustomProcessRule[] rules)
        {
            List<string> lines = new List<string>();
            if (rules != null)
            {
                for (int i = 0; i < rules.Length; i++)
                {
                    CustomProcessRule rule = rules[i];
                    if (rule == null || string.IsNullOrEmpty(rule.ProcessName))
                    {
                        continue;
                    }

                    lines.Add(
                        rule.ProcessName + "\t"
                        + GetPriorityText(rule.PriorityClass) + "\t"
                        + FormatCpuList(rule.AffinityMask));
                }
            }

            File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
        }

        internal static int FindIndex(List<CustomProcessRule> rules, string processName)
        {
            for (int i = 0; i < rules.Count; i++)
            {
                if (string.Equals(
                        rules[i].ProcessName,
                        processName,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private static string GetConfigPath()
        {
            string localData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(localData))
            {
                return null;
            }

            return Path.Combine(
                Path.Combine(localData, "ProcessLimiter"),
                "custom-processes.txt");
        }

        private static int GetCoreLimit()
        {
            int count = Environment.ProcessorCount;
            if (count < 1)
            {
                count = 1;
            }

            if (count > 64)
            {
                count = 64;
            }

            return count;
        }

        private static List<string> SplitTokens(string input)
        {
            List<string> tokens = new List<string>();
            StringBuilder current = new StringBuilder();
            bool quoted = false;

            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '"')
                {
                    quoted = !quoted;
                    continue;
                }

                if (!quoted && IsSeparator(c))
                {
                    FlushToken(tokens, current);
                    continue;
                }

                current.Append(c);
            }

            FlushToken(tokens, current);
            return tokens;
        }

        private static void FlushToken(List<string> tokens, StringBuilder current)
        {
            if (current.Length == 0)
            {
                return;
            }

            tokens.Add(current.ToString());
            current.Length = 0;
        }

        private static bool IsSeparator(char c)
        {
            return char.IsWhiteSpace(c) || c == ',' || c == '，'
                || c == ';' || c == '；' || c == '|';
        }

        private static bool ContainsIgnoreCase(List<string> names, string name)
        {
            for (int i = 0; i < names.Count; i++)
            {
                if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string Shorten(string text)
        {
            if (text.Length <= 40)
            {
                return text;
            }

            return text.Substring(0, 40) + "…";
        }
    }
}
