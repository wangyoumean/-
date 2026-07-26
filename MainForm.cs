using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MouseDebounceV2
{
    internal sealed class MainForm : Form
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "MouseDebounceV2";

        private readonly HookService _hook;
        private readonly AppSettings _settings;
        private readonly bool _startMinimized;
        private bool _allowShow;

        // 状态
        private long _blockedCount;
        private long _lastSavedCount;
        private bool _syncingInterval;
        private bool _suppressToggleEvents;
        private bool _reallyExit;
        private bool _trayTipShown;
        private bool _filterFaultShown;
        private int _watchdogTickCounter;
        private volatile bool _workerRestartInProgress;

        // 控件
        private Label _statusLabel;
        private Label _statusSubLabel;
        private Label _countValueLabel;
        private StatusDot _statusDot;
        private ModernButton _toggleButton;
        private ModernButton _restartButton;
        private ModernSlider _intervalSlider;
        private NumericUpDown _intervalInput;
        private ToggleSwitch _autoStartSwitch;
        private ToggleSwitch _autoFilterSwitch;
        private ToggleSwitch _minimizeSwitch;
        private System.Windows.Forms.Timer _uiWatchdog;

        // 托盘
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayToggleItem;
        private MouseIcon _iconRunning;
        private MouseIcon _iconStopped;
        private MouseIcon _formIcon;

        // 字体统一持有，退出时释放，避免 GDI 泄漏
        private readonly Font _titleFont;
        private readonly Font _cardTitleFont;
        private readonly Font _statusFont;
        private readonly Font _countFont;
        private readonly Font _smallFont;

        public MainForm(bool startMinimized)
        {
            _startMinimized = startMinimized;
            _settings = AppSettings.Load();
            _blockedCount = _settings.BlockedCount;
            _lastSavedCount = _blockedCount;

            Text = "鼠标连击过滤器";
            ClientSize = new Size(440, 636);
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.Manual;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = Theme.WindowBack;
            DoubleBuffered = true;

            _titleFont = new Font(Font.FontFamily, 15F, FontStyle.Bold);
            _cardTitleFont = new Font(Font.FontFamily, 9.75F, FontStyle.Bold);
            _statusFont = new Font(Font.FontFamily, 11F, FontStyle.Bold);
            _countFont = new Font(Font.FontFamily, 9F, FontStyle.Regular);
            _smallFont = new Font(Font.FontFamily, 8.25F, FontStyle.Regular);

            _hook = new HookService();
            _hook.IntervalMilliseconds = _settings.Interval;
            _hook.ClickBlocked += Hook_ClickBlocked;
            _hook.FilterFaulted += Hook_Faulted;
            _hook.HookRecovered += Hook_Recovered;

            BuildControls();
            BuildTray();
            UpdateServiceState(false);

            // 强制创建窗口句柄：隐藏启动时窗口不可见，句柄不会自动创建，
            // 而钩子线程的事件需要句柄才能 BeginInvoke 回 UI 线程
            if (!IsHandleCreated)
            {
                IntPtr handle = Handle;
            }

            FormClosing += MainForm_FormClosing;
            FormClosed += MainForm_FormClosed;

            // UI 层看门狗：钩子线程整体挂死时强制重建（第二层保险）
            _uiWatchdog = new System.Windows.Forms.Timer();
            _uiWatchdog.Interval = 2000;
            _uiWatchdog.Tick += UiWatchdog_Tick;
            _uiWatchdog.Start();

            if (_settings.AutoStartFilter)
            {
                if (_hook.Start())
                {
                    UpdateServiceState(true);
                }
            }
        }

        /// <summary>开机自启时以隐藏方式启动（仅托盘图标）。</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (_startMinimized && !_allowShow)
            {
                value = false;
            }
            base.SetVisibleCore(value);
        }

        // ---------- 界面构建 ----------

        private void BuildControls()
        {
            Label title = new Label
            {
                AutoSize = true,
                Text = "鼠标连击过滤器",
                Font = _titleFont,
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.WindowBack,
                Location = new Point(24, 26)
            };

            Label subtitle = new Label
            {
                AutoSize = false,
                Text = "过滤同一位置、间隔过短的鼠标左键点击，减少按键抖动造成的误双击。",
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.WindowBack,
                Location = new Point(26, 64),
                Size = new Size(392, 36)
            };

            // ----- 状态卡片 -----
            CardPanel statusCard = new CardPanel
            {
                Location = new Point(24, 108),
                Size = new Size(392, 100)
            };

            _statusDot = new StatusDot { Location = new Point(20, 26) };

            _statusLabel = new Label
            {
                AutoSize = true,
                Text = "服务已停止",
                Font = _statusFont,
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.CardBack,
                Location = new Point(40, 20)
            };

            _statusSubLabel = new Label
            {
                AutoSize = true,
                Text = "点击右侧按钮开始过滤",
                Font = _smallFont,
                ForeColor = Theme.TextFaint,
                BackColor = Theme.CardBack,
                Location = new Point(42, 48)
            };

            _countValueLabel = new Label
            {
                AutoSize = true,
                Text = FormatCount(),
                Font = _countFont,
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.CardBack,
                Location = new Point(42, 70)
            };

            _toggleButton = new ModernButton
            {
                Text = "启动过滤",
                Location = new Point(248, 28),
                Size = new Size(124, 44),
                Font = _cardTitleFont
            };
            _toggleButton.Click += delegate { ToggleFilter(); };

            statusCard.Controls.Add(_statusDot);
            statusCard.Controls.Add(_statusLabel);
            statusCard.Controls.Add(_statusSubLabel);
            statusCard.Controls.Add(_countValueLabel);
            statusCard.Controls.Add(_toggleButton);

            // ----- 间隔卡片 -----
            CardPanel intervalCard = new CardPanel
            {
                Location = new Point(24, 222),
                Size = new Size(392, 134)
            };

            Label intervalTitle = new Label
            {
                AutoSize = true,
                Text = "鼠标防抖间隔",
                Font = _cardTitleFont,
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.CardBack,
                Location = new Point(20, 18)
            };

            _intervalInput = new NumericUpDown
            {
                Minimum = MouseDebounceEngine.MinimumIntervalMilliseconds,
                Maximum = MouseDebounceEngine.MaximumIntervalMilliseconds,
                Increment = 10,
                Value = ClampInterval(_settings.Interval),
                Location = new Point(272, 14),
                Size = new Size(68, 25),
                TextAlign = HorizontalAlignment.Right,
                BorderStyle = BorderStyle.FixedSingle
            };

            Label unitLabel = new Label
            {
                AutoSize = true,
                Text = "ms",
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.CardBack,
                Location = new Point(344, 18)
            };

            _intervalSlider = new ModernSlider
            {
                Minimum = MouseDebounceEngine.MinimumIntervalMilliseconds,
                Maximum = MouseDebounceEngine.MaximumIntervalMilliseconds,
                Value = ClampInterval(_settings.Interval),
                Location = new Point(14, 54),
                Size = new Size(364, 30)
            };

            Label hint = new Label
            {
                AutoSize = true,
                Text = "建议从 60–100 ms 开始尝试，过大将影响正常双击",
                Font = _smallFont,
                ForeColor = Theme.TextFaint,
                BackColor = Theme.CardBack,
                Location = new Point(20, 96)
            };

            _intervalSlider.ValueChanged += IntervalSlider_ValueChanged;
            _intervalInput.ValueChanged += IntervalInput_ValueChanged;

            intervalCard.Controls.Add(intervalTitle);
            intervalCard.Controls.Add(_intervalInput);
            intervalCard.Controls.Add(unitLabel);
            intervalCard.Controls.Add(_intervalSlider);
            intervalCard.Controls.Add(hint);

            // ----- 选项卡片 -----
            CardPanel optionsCard = new CardPanel
            {
                Location = new Point(24, 370),
                Size = new Size(392, 150)
            };

            _autoStartSwitch = AddOptionRow(optionsCard, 14, "开机自启",
                "登录后自动启动（仅托盘图标）");
            _autoStartSwitch.SetCheckedSilently(IsAutoStartEnabled());
            _autoStartSwitch.CheckedChanged += AutoStartSwitch_CheckedChanged;

            _autoFilterSwitch = AddOptionRow(optionsCard, 60, "启动后自动开启过滤",
                "程序打开时无需手动点击启动");
            _autoFilterSwitch.SetCheckedSilently(_settings.AutoStartFilter);
            _autoFilterSwitch.CheckedChanged += delegate
            {
                if (_suppressToggleEvents) return;
                _settings.AutoStartFilter = _autoFilterSwitch.Checked;
                SaveSettings();
            };

            _minimizeSwitch = AddOptionRow(optionsCard, 106, "关闭窗口时隐藏到托盘",
                "彻底退出请使用托盘右键菜单");
            _minimizeSwitch.SetCheckedSilently(_settings.MinimizeOnClose);
            _minimizeSwitch.CheckedChanged += delegate
            {
                if (_suppressToggleEvents) return;
                _settings.MinimizeOnClose = _minimizeSwitch.Checked;
                SaveSettings();
            };

            // ----- 一键重启 -----
            _restartButton = new ModernButton
            {
                Text = "一键重启程序",
                Location = new Point(24, 534),
                Size = new Size(392, 44),
                Font = _cardTitleFont,
                Outline = true
            };
            _restartButton.SetPalette(Theme.Warning, Color.FromArgb(212, 134, 25));
            _restartButton.Click += delegate { RestartApplication(); };

            Label restartHint = new Label
            {
                AutoSize = false,
                Text = "如果过滤失效或程序无响应，可尝试一键重启",
                Font = _smallFont,
                ForeColor = Theme.TextFaint,
                BackColor = Theme.WindowBack,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(24, 584),
                Size = new Size(392, 16)
            };

            // ----- 底部链接 -----
            LinkLabel resetLink = new LinkLabel
            {
                AutoSize = true,
                Text = "重置过滤计数",
                Font = _smallFont,
                LinkColor = Theme.TextSecondary,
                ActiveLinkColor = Theme.Accent,
                LinkBehavior = LinkBehavior.HoverUnderline,
                BackColor = Theme.WindowBack,
                Location = new Point(130, 610)
            };
            resetLink.Click += ResetCount_Click;

            LinkLabel aboutLink = new LinkLabel
            {
                AutoSize = true,
                Text = "关于",
                Font = _smallFont,
                LinkColor = Theme.TextSecondary,
                ActiveLinkColor = Theme.Accent,
                LinkBehavior = LinkBehavior.HoverUnderline,
                BackColor = Theme.WindowBack,
                Location = new Point(240, 610)
            };
            aboutLink.Click += delegate
            {
                MessageBox.Show(this,
                    "鼠标连击过滤器\n\n" +
                    "过滤同一位置、间隔过短的鼠标左键点击，\n" +
                    "减少鼠标微动故障造成的误双击。\n\n" +
                    "支持开机自启、托盘运行与过滤计数统计；\n" +
                    "过滤失效或程序异常时，可使用“一键重启程序”恢复。\n\n" +
                    "设置与过滤计数保存在当前用户的目录：\n" + AppSettings.FilePath,
                    "关于", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            Controls.Add(title);
            Controls.Add(subtitle);
            Controls.Add(statusCard);
            Controls.Add(intervalCard);
            Controls.Add(optionsCard);
            Controls.Add(_restartButton);
            Controls.Add(restartHint);
            Controls.Add(resetLink);
            Controls.Add(aboutLink);
        }

        private ToggleSwitch AddOptionRow(CardPanel card, int y, string text, string hint)
        {
            Label label = new Label
            {
                AutoSize = true,
                Text = text,
                ForeColor = Theme.TextPrimary,
                BackColor = Theme.CardBack,
                Location = new Point(20, y + 3)
            };
            Label hintLabel = new Label
            {
                AutoSize = true,
                Text = hint,
                Font = _smallFont,
                ForeColor = Theme.TextFaint,
                BackColor = Theme.CardBack,
                Location = new Point(20, y + 23)
            };
            ToggleSwitch toggle = new ToggleSwitch
            {
                Location = new Point(328, y + 8)
            };
            card.Controls.Add(label);
            card.Controls.Add(hintLabel);
            card.Controls.Add(toggle);
            return toggle;
        }

        private void BuildTray()
        {
            _iconRunning = MouseIcon.Create(Theme.Success);
            _iconStopped = MouseIcon.Create(Theme.Neutral);
            _formIcon = MouseIcon.Create(Theme.Accent);
            Icon = _formIcon.Icon;

            _trayMenu = new ContextMenuStrip();

            ToolStripMenuItem showItem = new ToolStripMenuItem("显示主窗口");
            showItem.Click += delegate { ShowMainWindow(); };

            _trayToggleItem = new ToolStripMenuItem("启动过滤");
            _trayToggleItem.Click += delegate { ToggleFilter(); };

            ToolStripMenuItem restartItem = new ToolStripMenuItem("一键重启程序");
            restartItem.Click += delegate { RestartApplication(); };

            ToolStripMenuItem exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += delegate { RequestExit(); };

            _trayMenu.Items.Add(showItem);
            _trayMenu.Items.Add(_trayToggleItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(restartItem);
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(exitItem);

            _trayIcon = new NotifyIcon
            {
                Icon = _iconStopped.Icon,
                Text = "鼠标连击过滤器 - 已停止",
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += delegate { ShowMainWindow(); };
        }

        // ---------- 过滤服务 ----------

        private void ToggleFilter()
        {
            if (_hook.IsRunning)
            {
                bool stopped = _hook.Stop();
                if (!_hook.IsRunning)
                {
                    UpdateServiceState(false);
                    SaveSettings();
                }
                if (!stopped)
                {
                    MessageBox.Show(this,
                        "无法确认鼠标过滤服务已停止：" + (_hook.LastErrorMessage ?? "未知错误"),
                        "停止失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }

            _hook.IntervalMilliseconds = (int)_intervalInput.Value;
            _filterFaultShown = false;
            if (_hook.Start())
            {
                UpdateServiceState(true);
            }
            else
            {
                MessageBox.Show(this,
                    "无法启动鼠标过滤服务：" + (_hook.LastErrorMessage ?? "未知错误"), "启动失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateServiceState(bool running)
        {
            _statusLabel.Text = running ? "服务运行中" : "服务已停止";
            _statusLabel.ForeColor = running ? Theme.SuccessDark : Theme.TextSecondary;
            _statusDot.DotColor = running ? Theme.Success : Theme.Neutral;
            _statusSubLabel.Text = running ? "正在过滤异常连击" : "点击右侧按钮开始过滤";
            _toggleButton.Text = running ? "停止过滤" : "启动过滤";
            _toggleButton.SetPalette(
                running ? Theme.Danger : Theme.Accent,
                running ? Theme.DangerDark : Theme.AccentDark);

            _trayIcon.Icon = running ? _iconRunning.Icon : _iconStopped.Icon;
            _trayIcon.Text = "鼠标连击过滤器 - " + (running ? "运行中" : "已停止");
            _trayToggleItem.Text = running ? "停止过滤" : "启动过滤";
        }

        private void Hook_ClickBlocked()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed || _countValueLabel == null) return;
                    _blockedCount++;
                    _countValueLabel.Text = FormatCount();
                });
            }
            catch (InvalidOperationException)
            {
                // The handle can disappear between the checks and BeginInvoke
                // while the form is closing.
            }
        }

        private void Hook_Faulted()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (_filterFaultShown || IsDisposed) return;
                    _filterFaultShown = true;
                    bool stopped = _hook.Stop();
                    if (!_hook.IsRunning)
                    {
                        UpdateServiceState(false);
                    }
                    MessageBox.Show(this,
                        "鼠标过滤已安全停用：" + (_hook.LastErrorMessage ?? "无法合成鼠标释放事件") +
                        (stopped ? "" : "\n\n钩子未能确认卸载，请点击“一键重启程序”。") +
                        "\n\n请松开并重新点击一次左键，然后重新启动过滤。",
                        "过滤服务异常", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                });
            }
            catch
            {
                // The window may be closing while the hook thread reports.
            }
        }

        private void Hook_Recovered(string how)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (IsDisposed) return;
                    UpdateServiceState(_hook.IsRunning);
                    _trayIcon.ShowBalloonTip(3000, "鼠标连击过滤器",
                        how + "。", ToolTipIcon.Info);
                });
            }
            catch
            {
            }
        }

        private void UiWatchdog_Tick(object sender, EventArgs e)
        {
            // 第二层看门狗：钩子线程心跳消失（整个线程挂死）时强制重建。
            if (_hook.WorkerLooksHung && !_workerRestartInProgress)
            {
                _workerRestartInProgress = true;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        _hook.ForceRestartWorker(true);
                    }
                    catch
                    {
                    }
                    finally
                    {
                        _workerRestartInProgress = false;
                    }
                });
            }

            // 定期把过滤计数落盘（约每 5 分钟一次），意外断电也不丢太多
            _watchdogTickCounter++;
            if (_watchdogTickCounter >= 150)
            {
                _watchdogTickCounter = 0;
                if (_blockedCount != _lastSavedCount)
                {
                    SaveSettings();
                }
            }
        }

        private string FormatCount()
        {
            return "已过滤 " + _blockedCount.ToString("N0") + " 次";
        }

        private static int ClampInterval(int value)
        {
            return Math.Max(MouseDebounceEngine.MinimumIntervalMilliseconds,
                Math.Min(MouseDebounceEngine.MaximumIntervalMilliseconds, value));
        }

        private void IntervalSlider_ValueChanged(object sender, EventArgs e)
        {
            if (_syncingInterval) return;
            _syncingInterval = true;
            try
            {
                _intervalInput.Value = _intervalSlider.Value;
            }
            finally
            {
                _syncingInterval = false;
            }
            _hook.IntervalMilliseconds = _intervalSlider.Value;
        }

        private void IntervalInput_ValueChanged(object sender, EventArgs e)
        {
            if (_syncingInterval) return;
            _syncingInterval = true;
            try
            {
                _intervalSlider.Value = (int)_intervalInput.Value;
            }
            finally
            {
                _syncingInterval = false;
            }
            _hook.IntervalMilliseconds = (int)_intervalInput.Value;
        }

        // ---------- 选项动作 ----------

        private void AutoStartSwitch_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressToggleEvents) return;
            SetAutoStart(_autoStartSwitch.Checked);
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    return key != null && key.GetValue(RunValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        // 带 --minimized 参数，开机后只显示托盘图标，不弹出窗口
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\" --minimized");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch (Exception ex)
            {
                _suppressToggleEvents = true;
                _autoStartSwitch.SetCheckedSilently(!enable);
                _suppressToggleEvents = false;
                MessageBox.Show(this, "设置开机自启失败：" + ex.Message, "错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ResetCount_Click(object sender, EventArgs e)
        {
            DialogResult result = MessageBox.Show(this,
                "确定要将累计过滤次数清零吗？", "重置过滤计数",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (result != DialogResult.Yes) return;

            _blockedCount = 0;
            _countValueLabel.Text = FormatCount();
            SaveSettings();
        }

        // ---------- 一键重启 ----------

        private void RestartApplication()
        {
            _hook.Stop();
            SaveSettings();

            string arguments = "--wait-restart";
            if (!Visible) arguments += " --minimized";

            try
            {
                // 当前进程已提权，UseShellExecute 启动的子进程继承管理员
                // 权限，重启不会再弹 UAC 提示。
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = arguments,
                    UseShellExecute = true
                };
                Process.Start(startInfo);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    "无法启动新的程序实例：" + ex.Message + "\n\n当前实例将继续运行。",
                    "重启失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                // 重启失败则维持现状，尝试恢复过滤
                if (_settings.AutoStartFilter && _hook.Start())
                {
                    UpdateServiceState(true);
                }
                return;
            }

            RequestExit();
        }

        // ---------- 托盘与退出 ----------

        private void ShowMainWindow()
        {
            _allowShow = true;
            Show();
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            Activate();
        }

        private void HideToTray()
        {
            Hide();
            SaveSettings();
            if (!_trayTipShown)
            {
                _trayTipShown = true;
                _trayIcon.ShowBalloonTip(2500, "鼠标连击过滤器",
                    "程序已隐藏到托盘，双击图标可重新打开。", ToolTipIcon.Info);
            }
        }

        private void RequestExit()
        {
            _reallyExit = true;
            Close();
        }

        private void SaveSettings()
        {
            _settings.Interval = _hook.IntervalMilliseconds;
            _settings.BlockedCount = _blockedCount;
            _settings.Save();
            _lastSavedCount = _blockedCount;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int x = Math.Max(area.Left, area.Right - Width - 36);
            int y = Math.Max(area.Top, area.Top + (area.Height - Height) / 2);
            Location = new Point(x, y);
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && _minimizeSwitch.Checked && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            _uiWatchdog.Stop();
            _hook.Stop();
            SaveSettings();
            _trayIcon.Visible = false;
            _hook.Dispose();
        }

        private void MainForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            // 释放 GDI 资源：图标（含句柄）和字体
            _uiWatchdog.Dispose();
            _trayIcon.Dispose();
            _trayMenu.Dispose();
            _iconRunning.Dispose();
            _iconStopped.Dispose();
            _formIcon.Dispose();
            _titleFont.Dispose();
            _cardTitleFont.Dispose();
            _statusFont.Dispose();
            _countFont.Dispose();
            _smallFont.Dispose();
        }
    }
}
