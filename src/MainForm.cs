using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace ProcessLimiter
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Navy = Color.FromArgb(15, 23, 42);
        private static readonly Color PageBackground = Color.FromArgb(244, 247, 252);
        private static readonly Color MutedText = Color.FromArgb(100, 116, 139);
        private static readonly Color DarkText = Color.FromArgb(30, 41, 59);
        private static readonly Color Green = Color.FromArgb(4, 120, 87);
        private static readonly Color Amber = Color.FromArgb(180, 83, 9);
        private static readonly Color Red = Color.FromArgb(185, 28, 28);
        private static readonly Color Blue = Color.FromArgb(37, 99, 235);

        private readonly bool _elevated;
        private readonly bool _debugPrivilege;
        private readonly Icon _appIcon;
        private readonly LimiterService _service;
        private readonly Timer _uiTimer;
        private readonly NotifyIcon _tray;
        private readonly ContextMenuStrip _trayMenu;

        private Label _statusPill;
        private Label _countLabel;
        private Label _detailLabel;
        private Label _footerNote;
        private ListView _list;
        private TextBox _customNameBox;
        private ComboBox _customPriority;
        private TextBox _customCpuBox;
        private ListView _customRuleList;
        private List<CustomProcessRule> _customRules;
        private bool _exitRequested;
        private bool _balloonShown;
        private string _lastListSignature;

        internal MainForm(bool elevated, bool debugPrivilege)
        {
            _elevated = elevated;
            _debugPrivilege = debugPrivilege;
            _appIcon = LoadApplicationIcon();
            _customRules = new List<CustomProcessRule>(CustomProcesses.Load());

            BuildUi();
            _customPriority.SelectedIndex = 0;
            RefreshCustomRulesList();
            _service = new LimiterService();
            _service.SetRules(_customRules.ToArray());
            _service.Start();

            _trayMenu = BuildTrayMenu();
            _tray = new NotifyIcon();
            _tray.Icon = _appIcon;
            _tray.Text = "进程限制器";
            _tray.ContextMenuStrip = _trayMenu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowFromTray(); };

            _uiTimer = new Timer();
            _uiTimer.Interval = 1000;
            _uiTimer.Tick += delegate { RefreshUi(); };
            _uiTimer.Start();

            Logger.Write(
                "窗口已启动；管理员=" + _elevated
                + "，SeDebugPrivilege=" + _debugPrivilege
                + "，逻辑处理器=" + Environment.ProcessorCount);

            RefreshUi();
        }

        private void BuildUi()
        {
            SuspendLayout();

            Text = "进程限制器";
            ClientSize = new Size(700, 652);
            MinimumSize = new Size(700, 652);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = PageBackground;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            Icon = _appIcon;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            DoubleBuffered = true;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 4;
            root.BackColor = PageBackground;
            root.Margin = new Padding(0);
            root.Padding = new Padding(0);
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 104F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 164F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108F));

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildCustomBar(), 0, 1);
            root.Controls.Add(BuildList(), 0, 2);
            root.Controls.Add(BuildFooter(), 0, 3);

            Controls.Add(root);
            ResumeLayout(false);
            PerformLayout();
        }

        private Control BuildHeader()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.BackColor = Navy;
            header.Margin = new Padding(0);
            // 先给出最终宽度，避免右对齐控件的 Anchor 以默认 200px 宽度计算而跑出窗口。
            header.Size = new Size(700, 104);

            Label title = new Label();
            title.AutoSize = true;
            title.Text = "进程限制器";
            title.Font = new Font(
                "Microsoft YaHei UI", 17F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.White;
            title.Location = new Point(24, 17);
            title.BackColor = Color.Transparent;
            header.Controls.Add(title);

            Label subtitle = new Label();
            subtitle.AutoSize = true;
            subtitle.Text = "自定义进程 → 优先级 + CPU 核心 · 持续自动校正";
            subtitle.Font = new Font(
                "Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(184, 199, 222);
            subtitle.Location = new Point(26, 58);
            subtitle.BackColor = Color.Transparent;
            header.Controls.Add(subtitle);

            _statusPill = new Label();
            _statusPill.AutoSize = false;
            _statusPill.Size = new Size(168, 34);
            _statusPill.Location = new Point(510, 18);
            _statusPill.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _statusPill.TextAlign = ContentAlignment.MiddleCenter;
            _statusPill.Font = new Font(
                "Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            _statusPill.ForeColor = Color.White;
            _statusPill.BackColor = Amber;
            _statusPill.Text = "正在启动…";
            header.Controls.Add(_statusPill);

            _countLabel = new Label();
            _countLabel.AutoSize = false;
            _countLabel.Size = new Size(168, 22);
            _countLabel.Location = new Point(510, 58);
            _countLabel.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _countLabel.TextAlign = ContentAlignment.MiddleRight;
            _countLabel.Font = new Font(
                "Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            _countLabel.ForeColor = Color.FromArgb(203, 213, 225);
            _countLabel.BackColor = Color.Transparent;
            _countLabel.Text = "正在扫描…";
            header.Controls.Add(_countLabel);

            return header;
        }

        private Control BuildCustomBar()
        {
            Panel panel = new Panel();
            panel.Dock = DockStyle.Fill;
            panel.BackColor = PageBackground;
            panel.Margin = new Padding(0);
            panel.Size = new Size(700, 164);

            Label caption = new Label();
            caption.AutoSize = true;
            caption.Text = "自定义进程（可分别设置优先级和 CPU 核心；CPU 示例：23 或 0-3,5，留空或“全部”= 全部核心）";
            caption.Font = new Font(
                "Microsoft YaHei UI", 8.5F, FontStyle.Bold, GraphicsUnit.Point);
            caption.ForeColor = MutedText;
            caption.Location = new Point(24, 4);
            panel.Controls.Add(caption);

            Label nameCaption = new Label();
            nameCaption.AutoSize = true;
            nameCaption.Text = "进程名（多个用空格或逗号分隔）";
            nameCaption.Font = new Font(
                "Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            nameCaption.ForeColor = MutedText;
            nameCaption.Location = new Point(24, 22);
            panel.Controls.Add(nameCaption);

            _customNameBox = new TextBox();
            _customNameBox.Location = new Point(24, 40);
            _customNameBox.Size = new Size(180, 26);
            _customNameBox.Font = new Font(
                "Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            _customNameBox.BorderStyle = BorderStyle.FixedSingle;
            _customNameBox.MaxLength = 1024;
            _customNameBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    AddCustomRule();
                }
            };
            panel.Controls.Add(_customNameBox);

            Label priorityCaption = new Label();
            priorityCaption.AutoSize = true;
            priorityCaption.Text = "优先级";
            priorityCaption.Font = new Font(
                "Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            priorityCaption.ForeColor = MutedText;
            priorityCaption.Location = new Point(214, 22);
            panel.Controls.Add(priorityCaption);

            _customPriority = new ComboBox();
            _customPriority.Location = new Point(214, 40);
            _customPriority.Size = new Size(96, 26);
            _customPriority.DropDownStyle = ComboBoxStyle.DropDownList;
            _customPriority.Font = new Font(
                "Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            _customPriority.Items.AddRange(CustomProcesses.PriorityTexts);
            panel.Controls.Add(_customPriority);

            Label cpuCaption = new Label();
            cpuCaption.AutoSize = true;
            cpuCaption.Text = "CPU 核心（如 23 或 0-3,5）";
            cpuCaption.Font = new Font(
                "Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            cpuCaption.ForeColor = MutedText;
            cpuCaption.Location = new Point(320, 22);
            panel.Controls.Add(cpuCaption);

            _customCpuBox = new TextBox();
            _customCpuBox.Location = new Point(320, 40);
            _customCpuBox.Size = new Size(250, 26);
            _customCpuBox.Font = new Font(
                "Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            _customCpuBox.BorderStyle = BorderStyle.FixedSingle;
            _customCpuBox.MaxLength = 256;
            _customCpuBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    AddCustomRule();
                }
            };
            panel.Controls.Add(_customCpuBox);

            Button addButton = new Button();
            addButton.Text = "添加规则";
            addButton.Size = new Size(96, 32);
            addButton.Location = new Point(580, 38);
            addButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            addButton.FlatStyle = FlatStyle.Flat;
            addButton.FlatAppearance.BorderSize = 0;
            addButton.BackColor = Blue;
            addButton.ForeColor = Color.White;
            addButton.Cursor = Cursors.Hand;
            addButton.Click += delegate { AddCustomRule(); };
            panel.Controls.Add(addButton);

            _customRuleList = new ListView();
            _customRuleList.Location = new Point(24, 76);
            _customRuleList.Size = new Size(540, 76);
            _customRuleList.View = View.Details;
            _customRuleList.FullRowSelect = true;
            _customRuleList.MultiSelect = false;
            _customRuleList.HideSelection = false;
            _customRuleList.GridLines = false;
            _customRuleList.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _customRuleList.BorderStyle = BorderStyle.FixedSingle;
            _customRuleList.BackColor = Color.White;
            _customRuleList.Font = new Font(
                "Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            _customRuleList.Columns.Add("进程", 200, HorizontalAlignment.Left);
            _customRuleList.Columns.Add("优先级", 110, HorizontalAlignment.Left);
            _customRuleList.Columns.Add("CPU 核心", 226, HorizontalAlignment.Left);
            _customRuleList.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete)
                {
                    e.SuppressKeyPress = true;
                    RemoveSelectedCustomRule();
                }
            };
            panel.Controls.Add(_customRuleList);

            Button removeButton = new Button();
            removeButton.Text = "移除选中";
            removeButton.Size = new Size(96, 32);
            removeButton.Location = new Point(580, 76);
            removeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            removeButton.FlatStyle = FlatStyle.Flat;
            removeButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            removeButton.BackColor = Color.White;
            removeButton.ForeColor = Red;
            removeButton.Cursor = Cursors.Hand;
            removeButton.Click += delegate { RemoveSelectedCustomRule(); };
            panel.Controls.Add(removeButton);

            return panel;
        }

        private void AddCustomRule()
        {
            string error;
            string[] names = CustomProcesses.ParseNames(_customNameBox.Text, out error);
            if (names == null)
            {
                ShowCustomMessage(error);
                return;
            }

            if (names.Length == 0)
            {
                ShowCustomMessage("请填写要限制的进程名。");
                _customNameBox.Focus();
                return;
            }

            uint priorityClass;
            string priorityText = _customPriority.SelectedItem == null
                ? string.Empty
                : _customPriority.SelectedItem.ToString();
            if (!CustomProcesses.TryGetPriorityClass(priorityText, out priorityClass))
            {
                ShowCustomMessage("请选择优先级。");
                return;
            }

            UIntPtr mask;
            if (!CustomProcesses.TryParseCpuList(_customCpuBox.Text, out mask, out error))
            {
                ShowCustomMessage(error);
                _customCpuBox.Focus();
                return;
            }

            int newCount = 0;
            for (int i = 0; i < names.Length; i++)
            {
                if (CustomProcesses.FindIndex(_customRules, names[i]) < 0)
                {
                    newCount++;
                }
            }

            if (_customRules.Count + newCount > CustomProcesses.MaxCount)
            {
                ShowCustomMessage(
                    "最多只能添加 " + CustomProcesses.MaxCount + " 个自定义进程。");
                return;
            }

            for (int i = 0; i < names.Length; i++)
            {
                int index = CustomProcesses.FindIndex(_customRules, names[i]);
                if (index >= 0)
                {
                    _customRules[index].PriorityClass = priorityClass;
                    _customRules[index].AffinityMask = mask;
                }
                else
                {
                    CustomProcessRule rule = new CustomProcessRule();
                    rule.ProcessName = names[i];
                    rule.PriorityClass = priorityClass;
                    rule.AffinityMask = mask;
                    _customRules.Add(rule);
                }
            }

            _customNameBox.Clear();
            ApplyCustomRules();
            _customNameBox.Focus();
        }

        private void RemoveSelectedCustomRule()
        {
            if (_customRuleList.SelectedItems.Count == 0)
            {
                ShowCustomMessage("请先选中一条自定义规则。");
                return;
            }

            ListViewItem selected = _customRuleList.SelectedItems[0];
            string processName = selected.Tag as string;
            if (string.IsNullOrEmpty(processName))
            {
                ShowCustomMessage("请先选中一条自定义规则。");
                return;
            }

            int index = CustomProcesses.FindIndex(_customRules, processName);
            if (index < 0)
            {
                return;
            }

            _customRules.RemoveAt(index);
            ApplyCustomRules();
        }

        private void ApplyCustomRules()
        {
            CustomProcessRule[] rules = _customRules.ToArray();
            CustomProcesses.Save(rules);
            _service.SetRules(rules);
            Logger.Write("自定义进程规则：" + CustomProcesses.Summarize(rules));
            RefreshCustomRulesList();
            _lastListSignature = null;
            _detailLabel.Text = "已应用自定义进程规则";
            _detailLabel.ForeColor = MutedText;
        }

        private void RefreshCustomRulesList()
        {
            _customRuleList.BeginUpdate();
            try
            {
                _customRuleList.Items.Clear();

                if (_customRules.Count == 0)
                {
                    ListViewItem empty = new ListViewItem("暂无自定义进程");
                    empty.SubItems.Add("—");
                    empty.SubItems.Add("—");
                    empty.ForeColor = MutedText;
                    _customRuleList.Items.Add(empty);
                    return;
                }

                for (int i = 0; i < _customRules.Count; i++)
                {
                    CustomProcessRule rule = _customRules[i];
                    ListViewItem item = new ListViewItem(rule.ProcessName + ".exe");
                    item.SubItems.Add(
                        CustomProcesses.GetPriorityText(rule.PriorityClass));
                    item.SubItems.Add(
                        CustomProcesses.FormatCpuList(rule.AffinityMask));
                    item.Tag = rule.ProcessName;
                    _customRuleList.Items.Add(item);
                }
            }
            finally
            {
                _customRuleList.EndUpdate();
            }
        }

        private void ShowCustomMessage(string message)
        {
            MessageBox.Show(
                this,
                message,
                "进程限制器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        private Control BuildList()
        {
            _list = new ListView();
            _list.Dock = DockStyle.Fill;
            _list.Margin = new Padding(22, 0, 22, 10);
            _list.View = View.Details;
            _list.FullRowSelect = true;
            _list.MultiSelect = false;
            _list.HideSelection = false;
            _list.GridLines = false;
            _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            _list.ShowItemToolTips = true;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.BackColor = Color.White;
            _list.Font = new Font(
                "Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            _list.Columns.Add("进程", 220, HorizontalAlignment.Left);
            _list.Columns.Add("PID", 80, HorizontalAlignment.Left);
            _list.Columns.Add("优先级", 110, HorizontalAlignment.Left);
            _list.Columns.Add("状态", 210, HorizontalAlignment.Left);

            return _list;
        }

        private Control BuildFooter()
        {
            Panel footer = new Panel();
            footer.Dock = DockStyle.Fill;
            footer.BackColor = PageBackground;
            footer.Margin = new Padding(0);
            // 同上：固定初始宽度，保证底部按钮的右下锚点计算正确。
            footer.Size = new Size(700, 108);

            _detailLabel = new Label();
            _detailLabel.AutoSize = false;
            _detailLabel.AutoEllipsis = true;
            _detailLabel.Location = new Point(24, 8);
            _detailLabel.Size = new Size(650, 22);
            _detailLabel.Font = new Font(
                "Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            _detailLabel.ForeColor = MutedText;
            _detailLabel.Text = "正在初始化…";
            footer.Controls.Add(_detailLabel);

            _footerNote = new Label();
            _footerNote.AutoSize = false;
            _footerNote.AutoEllipsis = true;
            _footerNote.Location = new Point(24, 34);
            _footerNote.Size = new Size(650, 22);
            _footerNote.Font = new Font(
                "Microsoft YaHei UI", 8.5F, FontStyle.Regular, GraphicsUnit.Point);
            _footerNote.ForeColor = MutedText;
            _footerNote.Text = "关闭窗口会最小化到托盘，自动校正继续在后台运行。";
            footer.Controls.Add(_footerNote);

            Button applyButton = new Button();
            applyButton.Text = "立即应用";
            applyButton.Size = new Size(96, 32);
            applyButton.Location = new Point(364, 64);
            applyButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            applyButton.FlatStyle = FlatStyle.Flat;
            applyButton.FlatAppearance.BorderSize = 0;
            applyButton.BackColor = Blue;
            applyButton.ForeColor = Color.White;
            applyButton.Cursor = Cursors.Hand;
            applyButton.Click += delegate
            {
                _service.RefreshNow();
                _detailLabel.Text = "正在重新应用限制…";
                _detailLabel.ForeColor = MutedText;
            };
            footer.Controls.Add(applyButton);

            Button logButton = new Button();
            logButton.Text = "打开日志";
            logButton.Size = new Size(96, 32);
            logButton.Location = new Point(468, 64);
            logButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            logButton.FlatStyle = FlatStyle.Flat;
            logButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            logButton.BackColor = Color.White;
            logButton.ForeColor = DarkText;
            logButton.Cursor = Cursors.Hand;
            logButton.Click += delegate { OpenLog(); };
            footer.Controls.Add(logButton);

            Button exitButton = new Button();
            exitButton.Text = "退出";
            exitButton.Size = new Size(96, 32);
            exitButton.Location = new Point(572, 64);
            exitButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            exitButton.FlatStyle = FlatStyle.Flat;
            exitButton.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            exitButton.BackColor = Color.White;
            exitButton.ForeColor = Red;
            exitButton.Cursor = Cursors.Hand;
            exitButton.Click += delegate { ExitApplication(); };
            footer.Controls.Add(exitButton);

            return footer;
        }

        private ContextMenuStrip BuildTrayMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Font = new Font(
                "Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            ToolStripMenuItem showItem = new ToolStripMenuItem("显示主窗口");
            showItem.Click += delegate { ShowFromTray(); };
            menu.Items.Add(showItem);

            ToolStripMenuItem applyItem = new ToolStripMenuItem("立即应用限制");
            applyItem.Click += delegate { _service.RefreshNow(); };
            menu.Items.Add(applyItem);

            ToolStripMenuItem logItem = new ToolStripMenuItem("打开日志");
            logItem.Click += delegate { OpenLog(); };
            menu.Items.Add(logItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { ExitApplication(); };
            menu.Items.Add(exitItem);

            return menu;
        }

        private void RefreshUi()
        {
            if (_service == null || IsDisposed)
            {
                return;
            }

            LimiterStatus status = _service.GetStatus();

            if (!status.HasScanned)
            {
                SetPill("正在启动…", Amber);
                _countLabel.Text = "正在扫描…";
                _detailLabel.Text = "正在初始化进程扫描…";
                _detailLabel.ForeColor = MutedText;
            }
            else if (status.TargetCount == 0)
            {
                SetPill("监控中", Amber);
                _countLabel.Text = "等待目标进程";
                _detailLabel.Text = "上次检查 " + status.LastScan.ToString("HH:mm:ss")
                                    + " · 每 0.75 秒自动扫描";
                _detailLabel.ForeColor = MutedText;
                AppendLastAction(status);
            }
            else if (status.ErrorCount > 0)
            {
                if (status.AppliedCount == 0)
                {
                    SetPill("应用失败", Red);
                }
                else
                {
                    SetPill("部分失败", Amber);
                }

                _countLabel.Text = "已应用 " + status.AppliedCount
                                   + " / " + status.TargetCount;
                _detailLabel.Text = "上次检查 " + status.LastScan.ToString("HH:mm:ss")
                                    + " · 最近错误：" + Compact(status.LastError, 70);
                _detailLabel.ForeColor = Red;
            }
            else
            {
                SetPill("运行中", Green);
                _countLabel.Text = "已应用 " + status.AppliedCount
                                   + " / " + status.TargetCount;
                _detailLabel.Text = "上次检查 " + status.LastScan.ToString("HH:mm:ss")
                                    + " · 策略自动校正中";
                _detailLabel.ForeColor = MutedText;
                AppendLastAction(status);
            }

            UpdateList(status);
        }

        private void SetPill(string text, Color color)
        {
            _statusPill.Text = text;
            _statusPill.BackColor = color;
        }

        private void AppendLastAction(LimiterStatus status)
        {
            if (!string.IsNullOrEmpty(status.LastAction))
            {
                _detailLabel.Text += " · 最近：" + status.LastAction;
            }
        }

        private void UpdateList(LimiterStatus status)
        {
            StringBuilder signature = new StringBuilder();

            if (status.Processes.Length == 0)
            {
                signature.Append("empty");
            }
            else
            {
                for (int i = 0; i < status.Processes.Length; i++)
                {
                    ProcessLimitInfo info = status.Processes[i];
                    signature.Append(info.Pid).Append('|')
                        .Append(info.PriorityOk ? '1' : '0')
                        .Append(info.AffinityOk ? '1' : '0')
                        .Append('|').Append(info.Error).Append(';');
                }
            }

            string currentSignature = signature.ToString();
            if (currentSignature == _lastListSignature)
            {
                return;
            }

            _lastListSignature = currentSignature;
            _list.BeginUpdate();
            try
            {
                _list.Items.Clear();

                if (status.Processes.Length == 0)
                {
                    ListViewItem waiting = new ListViewItem("—");
                    waiting.SubItems.Add("—");
                    waiting.SubItems.Add("—");
                    waiting.SubItems.Add("等待目标进程");
                    waiting.ForeColor = MutedText;
                    _list.Items.Add(waiting);
                    return;
                }

                for (int i = 0; i < status.Processes.Length; i++)
                {
                    ProcessLimitInfo info = status.Processes[i];

                    ListViewItem item = new ListViewItem(info.Name);
                    item.SubItems.Add(info.Pid.ToString());
                    item.SubItems.Add(info.PriorityOk
                        ? info.Policy.PriorityText
                        : "设置失败");

                    if (info.Succeeded)
                    {
                        item.SubItems.Add(info.Policy.StatusText);
                        item.ForeColor = DarkText;
                    }
                    else
                    {
                        item.SubItems.Add("失败");
                        item.ForeColor = Red;
                        item.ToolTipText = info.Error;
                    }

                    _list.Items.Add(item);
                }
            }
            finally
            {
                _list.EndUpdate();
            }
        }

        private void ShowFromTray()
        {
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }

            Show();
            ShowInTaskbar = true;
            Activate();
            BringToFront();
        }

        private void HideToTray()
        {
            Hide();

            if (!_balloonShown && _tray != null)
            {
                _balloonShown = true;
                _tray.BalloonTipTitle = "限制仍在后台运行";
                _tray.BalloonTipText = "双击托盘图标可重新打开窗口，右键可退出。";
                _tray.BalloonTipIcon = ToolTipIcon.Info;
                _tray.ShowBalloonTip(3000);
            }
        }

        private void ExitApplication()
        {
            _exitRequested = true;
            Close();
        }

        private void OpenLog()
        {
            if (Logger.TryOpen())
            {
                return;
            }

            MessageBox.Show(
                this,
                "无法自动打开日志文件。\n\n日志路径：\n"
                + (Logger.FilePath ?? "（日志不可用）"),
                "进程限制器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 用户点 X、Alt+F4，或外部程序发送 WM_CLOSE 时，都留在托盘继续限制。
            // 只有本程序的“退出”按钮和 Windows 关机才真正结束进程。
            if (!_exitRequested && e.CloseReason != CloseReason.WindowsShutDown)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_uiTimer != null)
            {
                _uiTimer.Stop();
            }

            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_service != null)
            {
                _service.Dispose();
            }

            if (_uiTimer != null)
            {
                _uiTimer.Dispose();
            }

            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }

            if (_trayMenu != null)
            {
                _trayMenu.Dispose();
            }

            if (_appIcon != null)
            {
                _appIcon.Dispose();
            }

            Logger.Write("程序已退出。");
            base.OnFormClosed(e);
        }

        private static Icon LoadApplicationIcon()
        {
            try
            {
                Icon icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (icon != null)
                {
                    return icon;
                }
            }
            catch
            {
                // 使用系统图标兜底。
            }

            return (Icon)SystemIcons.Shield.Clone();
        }

        private static string Compact(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string compact = text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (compact.Length <= maxLength)
            {
                return compact;
            }

            return compact.Substring(0, maxLength) + "…";
        }
    }
}
