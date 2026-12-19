using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using RoMulti.Extensions;

namespace CloverEventWatcher
{
    internal sealed class CloverView : UserControl
    {
        private readonly CloverExtension _ext;
        private readonly ExtensionThemePalette _theme;
        private readonly ObservableCollection<string> _logItems = new ObservableCollection<string>();
        private readonly Dictionary<string, Button> _ruleButtons = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);

        private Button _toggleWatcherBtn;
        private TextBlock _statusBadgeText;
        private Border _statusBadge;
        private CheckBox _useSharedWebhookCheck;
        private TextBox _webhookBox;
        private TextBox _pingBox;
        private TextBox _psCodeBox;
        private ComboBox _scanIntervalCombo;
        private ComboBox _peekIntervalCombo;
        private CheckBox _autoPeekCheck;
        private CheckBox _attachShotCheck;
        private CheckBox _mapChangeCheck;
        private CheckBox _bgHoverCheck;
        private CheckBox _wakeAntiAfkCheck;
        private CheckBox _watchMainCheck;
        private ComboBox _captureTargetCombo;
        private Button _testCapBtn;
        private Button _wakeCapBtn;
        private Image _capturePreviewImage;
        private TextBlock _captureStatusText;
        private TextBox _captureOcrBox;
        private volatile bool _detached;
        private readonly Action<string> _onActivityLogged;
        private readonly Action<bool> _onWatcherStateChanged;
        private readonly Action<IReadOnlyList<ExtensionInstanceSnapshot>> _onInstancesRefreshed;

        public CloverView(CloverExtension ext)
        {
            _ext = ext;
            _theme = ext.Host.CurrentTheme;

            BuildUi();
            LoadConfigIntoControls();
            RefreshInstancesFromExtension();
            UpdateWatcherVisual(_ext.IsWatcherRunning);

            _onActivityLogged = msg => Dispatcher.BeginInvoke((Action)(() => { if (!_detached) AddLogLine(msg, alreadyTimestamped: true); }));
            _onWatcherStateChanged = running => Dispatcher.BeginInvoke((Action)(() => { if (!_detached) UpdateWatcherVisual(running); }));
            _onInstancesRefreshed = _ => Dispatcher.BeginInvoke((Action)(() => { if (!_detached) RefreshInstancesFromExtension(); }));

            _ext.ActivityLogged += _onActivityLogged;
            _ext.WatcherStateChanged += _onWatcherStateChanged;
            _ext.InstancesRefreshed += _onInstancesRefreshed;
        }

        internal void Detach()
        {
            if (_detached) return;
            _detached = true;
            _ext.ActivityLogged -= _onActivityLogged;
            _ext.WatcherStateChanged -= _onWatcherStateChanged;
            _ext.InstancesRefreshed -= _onInstancesRefreshed;
        }

        private void BuildUi()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Responsive 2-row header so primary buttons never clip at MainWindow MinWidth=980px
            var header = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var titleRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
            titleRow.Children.Add(new TextBlock
            {
                Text = "Clover Event Watcher",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextPrimary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });

            _statusBadgeText = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
            _statusBadge = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 2, 8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = _statusBadgeText
            };
            titleRow.Children.Add(_statusBadge);

            string ocrLang = ChatOcrEngine.GetAvailableOcrLanguage() ?? "None";
            titleRow.Children.Add(new TextBlock
            {
                Text = "OCR: " + ocrLang,
                FontSize = 11.5,
                Foreground = _theme.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            });
            header.Children.Add(titleRow);

            var actionRow = new WrapPanel { Orientation = Orientation.Horizontal };
            _toggleWatcherBtn = MakeButton("Start Watcher", _theme.AccentBlueBg, _theme.AccentBlue, _theme.AccentBlue);
            _toggleWatcherBtn.FontWeight = FontWeights.SemiBold;
            _toggleWatcherBtn.Margin = new Thickness(0, 0, 6, 4);
            _toggleWatcherBtn.Click += (s, e) =>
            {
                SaveControlsToConfig();
                if (_ext.IsWatcherRunning) _ext.StopWatcher();
                else _ext.StartWatcher();
            };
            actionRow.Children.Add(_toggleWatcherBtn);

            var saveBtn = MakeButton("Save Config", _theme.BgElevated, _theme.TextPrimary, _theme.BorderSubtle);
            saveBtn.Margin = new Thickness(0, 0, 6, 4);
            saveBtn.Click += (s, e) => { SaveControlsToConfig(); AddLogLine("Config saved."); };
            actionRow.Children.Add(saveBtn);

            var importBtn = MakeButton("Import Legacy Config...", _theme.BgElevated, _theme.TextPrimary, _theme.BorderSubtle);
            importBtn.Margin = new Thickness(0, 0, 0, 4);
            importBtn.Click += (s, e) => OnImportLegacyConfig();
            actionRow.Children.Add(importBtn);
            header.Children.Add(actionRow);

            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // 2-column main workspace
            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });

            var leftScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = BuildLeftConfigAndPreviewStack()
            };
            Grid.SetColumn(leftScroll, 0);
            cols.Children.Add(leftScroll);

            var rightGrid = BuildRulesAndLogPanel();
            Grid.SetColumn(rightGrid, 2);
            cols.Children.Add(rightGrid);

            Grid.SetRow(cols, 1);
            root.Children.Add(cols);
            Content = root;
        }

        private StackPanel BuildLeftConfigAndPreviewStack()
        {
            var stack = new StackPanel();

            // Card 1: Discord & Server
            var discordStack = new StackPanel();
            discordStack.Children.Add(MakeSectionTitle("Discord & Server"));

            _useSharedWebhookCheck = MakeCheckBox("Reuse RoMulti's Discord Webhook URL");
            _useSharedWebhookCheck.Click += (s, e) =>
            {
                _webhookBox.IsEnabled = _useSharedWebhookCheck.IsChecked != true;
                SaveControlsToConfig();
            };
            discordStack.Children.Add(_useSharedWebhookCheck);

            discordStack.Children.Add(MakeLabel("Clover Webhook URL (optional override)"));
            var whRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            whRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            whRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _webhookBox = MakeTextBox();
            Grid.SetColumn(_webhookBox, 0);
            whRow.Children.Add(_webhookBox);

            var testWhBtn = MakeButton("Test", _theme.BgSurface, _theme.AccentBlue, _theme.BorderSubtle);
            testWhBtn.Margin = new Thickness(6, 0, 0, 0);
            testWhBtn.Click += async (s, e) =>
            {
                testWhBtn.IsEnabled = false;
                try
                {
                    SaveControlsToConfig();
                    var res = await _ext.TestWebhookAsync();
                    if (!_detached)
                        AddLogLine(res.Sent ? "Discord test webhook sent OK." : ("Webhook test failed: " + res.Message));
                }
                catch (Exception ex)
                {
                    if (!_detached)
                        AddLogLine("Webhook test error: " + ex.Message);
                }
                finally
                {
                    if (!_detached) testWhBtn.IsEnabled = true;
                }
            };
            Grid.SetColumn(testWhBtn, 1);
            whRow.Children.Add(testWhBtn);
            discordStack.Children.Add(whRow);

            var metaRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var pingPanel = new StackPanel();
            pingPanel.Children.Add(MakeLabel("Priority Ping (@everyone or <@UserID>)"));
            _pingBox = MakeTextBox();
            pingPanel.Children.Add(_pingBox);
            Grid.SetColumn(pingPanel, 0);
            metaRow.Children.Add(pingPanel);

            var psPanel = new StackPanel();
            psPanel.Children.Add(MakeLabel("Private Server Code (optional)"));
            _psCodeBox = MakeTextBox();
            psPanel.Children.Add(_psCodeBox);
            Grid.SetColumn(psPanel, 2);
            metaRow.Children.Add(psPanel);
            discordStack.Children.Add(metaRow);

            stack.Children.Add(WrapCard(discordStack, new Thickness(0, 0, 0, 10)));

            // Card 2: Scan & Smart Peek Options
            var optStack = new StackPanel();
            optStack.Children.Add(MakeSectionTitle("Scan & Smart Peek"));

            var intervals = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            intervals.Children.Add(new TextBlock { Text = "Scan:", Foreground = _theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4), FontSize = 12 });
            _scanIntervalCombo = new ComboBox { Width = 62, Margin = new Thickness(0, 0, 10, 4) };
            foreach (int sec in new[] { 2, 3, 5, 8, 10, 15 }) _scanIntervalCombo.Items.Add(sec + "s");
            intervals.Children.Add(_scanIntervalCombo);

            intervals.Children.Add(new TextBlock { Text = "Auto-Peek:", Foreground = _theme.TextSecondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4), FontSize = 12 });
            _peekIntervalCombo = new ComboBox { Width = 64, Margin = new Thickness(0, 0, 0, 4) };
            foreach (int sec in new[] { 30, 45, 60, 90, 120 }) _peekIntervalCombo.Items.Add(sec + "s");
            intervals.Children.Add(_peekIntervalCombo);
            optStack.Children.Add(intervals);

            _autoPeekCheck = MakeCheckBox("Smart Auto-Peek (briefly wakes AFK scouts when you are idle)");
            _attachShotCheck = MakeCheckBox("Attach chat crop screenshot to Discord alert");
            _mapChangeCheck = MakeCheckBox("Alert on map change / Clover Library teleport");
            _bgHoverCheck = MakeCheckBox("Background chat hover (non-intrusive WM_MOUSEMOVE)");
            _wakeAntiAfkCheck = MakeCheckBox("Wake chat right inside RoMulti Anti-AFK focus window");
            _watchMainCheck = MakeCheckBox("Also watch Main account (in addition to AFK Saver scouts)");
            foreach (var cb in new[] { _autoPeekCheck, _attachShotCheck, _mapChangeCheck, _bgHoverCheck, _wakeAntiAfkCheck, _watchMainCheck })
                optStack.Children.Add(cb);

            stack.Children.Add(WrapCard(optStack, new Thickness(0, 0, 0, 10)));

            // Card 3: Live Test Capture
            var capStack = new StackPanel();
            capStack.Children.Add(MakeSectionTitle("Test Capture & OCR Preview"));

            var capRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            capRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            capRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            capRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _captureTargetCombo = new ComboBox { Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(_captureTargetCombo, 0);
            capRow.Children.Add(_captureTargetCombo);

            _testCapBtn = MakeButton("Test Capture", _theme.BgSurface, _theme.TextPrimary, _theme.BorderSubtle);
            _testCapBtn.Margin = new Thickness(0, 0, 6, 0);
            _testCapBtn.Click += (s, e) => RunTestCapture(wakeFirst: false);
            Grid.SetColumn(_testCapBtn, 1);
            capRow.Children.Add(_testCapBtn);

            _wakeCapBtn = MakeButton("Wake & Capture", _theme.TealBg, _theme.TealAccent, _theme.TealAccent);
            _wakeCapBtn.Click += (s, e) => RunTestCapture(wakeFirst: true);
            Grid.SetColumn(_wakeCapBtn, 2);
            capRow.Children.Add(_wakeCapBtn);
            capStack.Children.Add(capRow);

            _captureStatusText = new TextBlock
            {
                Text = "Select an account and click Test Capture to verify chat OCR.",
                FontSize = 11.5,
                Foreground = _theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 6)
            };
            capStack.Children.Add(_captureStatusText);

            _capturePreviewImage = new Image
            {
                MaxHeight = 140,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 0, 6)
            };
            capStack.Children.Add(new Border
            {
                Background = _theme.BgCanvas,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 6),
                Child = _capturePreviewImage
            });

            _captureOcrBox = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 76,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = _theme.BgCanvas,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Padding = new Thickness(6)
            };
            capStack.Children.Add(_captureOcrBox);

            stack.Children.Add(WrapCard(capStack, new Thickness(0)));
            return stack;
        }

        private Grid BuildRulesAndLogPanel()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.45, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.75, GridUnitType.Star) });

            var rulesOuter = new Grid();
            rulesOuter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rulesOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var title = MakeSectionTitle("Event Rules (" + EventCatalog.Rules.Count + ") — Click level to cycle");
            Grid.SetRow(title, 0);
            rulesOuter.Children.Add(title);

            var rulesList = new StackPanel();
            foreach (var rule in EventCatalog.Rules)
            {
                var r = rule;
                var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = r.DisplayName,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = _theme.TextPrimary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = r.Category + "  •  " + r.Hint,
                    FontSize = 10.5,
                    Foreground = _theme.TextSecondary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(textStack, 0);
                row.Children.Add(textStack);

                var levelBtn = MakeButton("Normal", _theme.AccentBlueBg, _theme.AccentBlue, _theme.AccentBlue);
                levelBtn.MinWidth = 66;
                levelBtn.Padding = new Thickness(6, 2, 6, 2);
                levelBtn.FontSize = 11;
                levelBtn.Click += (s, e) => CycleRuleLevel(r);
                _ruleButtons[r.Id] = levelBtn;
                Grid.SetColumn(levelBtn, 1);
                row.Children.Add(levelBtn);

                rulesList.Children.Add(new Border
                {
                    Background = _theme.BgCanvas,
                    BorderBrush = _theme.BorderSubtle,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 5, 8, 5),
                    Margin = new Thickness(0, 0, 0, 4),
                    Child = row
                });
            }

            var rulesScroll = new ScrollViewer
            {
                Content = rulesList,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(rulesScroll, 1);
            rulesOuter.Children.Add(rulesScroll);

            var rulesCard = WrapCard(rulesOuter, new Thickness(0));
            Grid.SetRow(rulesCard, 0);
            grid.Children.Add(rulesCard);

            // Activity log card
            var logOuter = new Grid();
            logOuter.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            logOuter.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var logTitle = MakeSectionTitle("Clover Watcher Log");
            Grid.SetRow(logTitle, 0);
            logOuter.Children.Add(logTitle);

            var logList = new ListBox
            {
                ItemsSource = _logItems,
                Background = _theme.BgCanvas,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11
            };
            Grid.SetRow(logList, 1);
            logOuter.Children.Add(logList);

            var logCard = WrapCard(logOuter, new Thickness(0));
            Grid.SetRow(logCard, 2);
            grid.Children.Add(logCard);

            return grid;
        }

        private void LoadConfigIntoControls()
        {
            var cfg = _ext.GetConfigSnapshot();
            _useSharedWebhookCheck.IsChecked = cfg.UseSharedRoMultiWebhook;
            _webhookBox.Text = cfg.WebhookUrl ?? "";
            _webhookBox.IsEnabled = !cfg.UseSharedRoMultiWebhook;
            _pingBox.Text = cfg.PingText ?? "@everyone";
            _psCodeBox.Text = cfg.PrivateServerCode ?? "";
            SelectComboValue(_scanIntervalCombo, cfg.ScanIntervalSeconds + "s");
            SelectComboValue(_peekIntervalCombo, cfg.AutoPeekIntervalSeconds + "s");
            _autoPeekCheck.IsChecked = cfg.AutoPeekEnabled;
            _attachShotCheck.IsChecked = cfg.AttachScreenshot;
            _mapChangeCheck.IsChecked = cfg.AlertOnMapChange;
            _bgHoverCheck.IsChecked = cfg.BackgroundChatHover;
            _wakeAntiAfkCheck.IsChecked = cfg.WakeChatOnAntiAfk;
            _watchMainCheck.IsChecked = cfg.WatchMainToo;

            foreach (var rule in EventCatalog.Rules)
                StyleRuleButton(rule.Id, cfg.GetEffectiveLevel(rule));
        }

        private void SaveControlsToConfig()
        {
            bool useShared = _useSharedWebhookCheck.IsChecked == true;
            string webhook = (_webhookBox.Text ?? "").Trim();
            string ping = string.IsNullOrWhiteSpace(_pingBox.Text) ? "@everyone" : _pingBox.Text.Trim();
            string psCode = (_psCodeBox.Text ?? "").Trim();
            int scanSec = ParseComboSeconds(_scanIntervalCombo, 3);
            int peekSec = ParseComboSeconds(_peekIntervalCombo, 45);
            bool autoPeek = _autoPeekCheck.IsChecked == true;
            bool attachShot = _attachShotCheck.IsChecked == true;
            bool mapChange = _mapChangeCheck.IsChecked == true;
            bool bgHover = _bgHoverCheck.IsChecked == true;
            bool wakeAntiAfk = _wakeAntiAfkCheck.IsChecked == true;
            bool watchMain = _watchMainCheck.IsChecked == true;

            _ext.UpdateAndSaveConfig(cfg =>
            {
                cfg.UseSharedRoMultiWebhook = useShared;
                cfg.WebhookUrl = webhook;
                cfg.PingText = ping;
                cfg.PrivateServerCode = psCode;
                cfg.ScanIntervalSeconds = scanSec;
                cfg.AutoPeekIntervalSeconds = peekSec;
                cfg.AutoPeekEnabled = autoPeek;
                cfg.AttachScreenshot = attachShot;
                cfg.AlertOnMapChange = mapChange;
                cfg.BackgroundChatHover = bgHover;
                cfg.WakeChatOnAntiAfk = wakeAntiAfk;
                cfg.WatchMainToo = watchMain;
            });
        }

        private void CycleRuleLevel(EventRule rule)
        {
            EventAlertLevel next = EventAlertLevel.Normal;
            _ext.UpdateAndSaveConfig(cfg =>
            {
                var current = cfg.GetEffectiveLevel(rule);
                next = current == EventAlertLevel.Ping
                    ? EventAlertLevel.Normal
                    : current == EventAlertLevel.Normal
                        ? EventAlertLevel.Ignore
                        : EventAlertLevel.Ping;
                cfg.SetLevel(rule.Id, next);
            });
            StyleRuleButton(rule.Id, next);
        }

        private void StyleRuleButton(string ruleId, EventAlertLevel level)
        {
            Button btn;
            if (!_ruleButtons.TryGetValue(ruleId, out btn)) return;
            if (level == EventAlertLevel.Ping)
            {
                btn.Content = "PING";
                btn.Background = _theme.StatusRedBg;
                btn.Foreground = _theme.StatusRed;
                btn.BorderBrush = _theme.StatusRed;
            }
            else if (level == EventAlertLevel.Normal)
            {
                btn.Content = "Normal";
                btn.Background = _theme.AccentBlueBg;
                btn.Foreground = _theme.AccentBlue;
                btn.BorderBrush = _theme.AccentBlue;
            }
            else
            {
                btn.Content = "Ignore";
                btn.Background = _theme.BgElevated;
                btn.Foreground = _theme.TextSecondary;
                btn.BorderBrush = _theme.BorderSubtle;
            }
        }

        private void UpdateWatcherVisual(bool running)
        {
            if (running)
            {
                _statusBadgeText.Text = "WATCHING";
                _statusBadgeText.Foreground = _theme.StatusGreen;
                _statusBadge.Background = _theme.StatusGreenBg;
                _statusBadge.BorderBrush = _theme.StatusGreen;
                _toggleWatcherBtn.Content = "Stop Watcher";
                _toggleWatcherBtn.Background = _theme.StatusRedBg;
                _toggleWatcherBtn.Foreground = _theme.StatusRed;
                _toggleWatcherBtn.BorderBrush = _theme.StatusRed;
            }
            else
            {
                _statusBadgeText.Text = "STOPPED";
                _statusBadgeText.Foreground = _theme.TextSecondary;
                _statusBadge.Background = _theme.BgElevated;
                _statusBadge.BorderBrush = _theme.BorderSubtle;
                _toggleWatcherBtn.Content = "Start Watcher";
                _toggleWatcherBtn.Background = _theme.StatusGreenBg;
                _toggleWatcherBtn.Foreground = _theme.StatusGreen;
                _toggleWatcherBtn.BorderBrush = _theme.StatusGreen;
            }
        }

        internal void RefreshInstancesFromExtension()
        {
            int prevPid = GetSelectedCapturePid();
            var list = _ext.GetLatestInstances();
            _captureTargetCombo.Items.Clear();
            int selIdx = 0;
            bool picked = false;
            int idx = 0;
            foreach (var inst in list)
            {
                string role = inst.IsAfkSaver ? "AFK" : "Main";
                var item = new ComboBoxItem
                {
                    Content = string.Format("{0} ({1} · PID {2})", inst.Label, role, inst.ProcessId),
                    Tag = inst.ProcessId
                };
                _captureTargetCombo.Items.Add(item);
                if (inst.ProcessId == prevPid)
                {
                    selIdx = idx;
                    picked = true;
                }
                else if (prevPid <= 0 && inst.IsAfkSaver && !picked)
                {
                    selIdx = idx;
                    picked = true;
                }
                idx++;
            }
            if (_captureTargetCombo.Items.Count > 0)
                _captureTargetCombo.SelectedIndex = selIdx;
        }

        private int GetSelectedCapturePid()
        {
            var item = _captureTargetCombo != null ? _captureTargetCombo.SelectedItem as ComboBoxItem : null;
            return item != null && item.Tag is int ? (int)item.Tag : -1;
        }

        private async void RunTestCapture(bool wakeFirst)
        {
            if (_detached || !_testCapBtn.IsEnabled) return;
            _testCapBtn.IsEnabled = false;
            _wakeCapBtn.IsEnabled = false;
            try
            {
                int pid = GetSelectedCapturePid();
                _captureStatusText.Text = "Capturing & running WinRT OCR...";
                var preview = await _ext.TestCaptureAsync(pid, wakeFirst);
                if (_detached) return;

                _captureStatusText.Text = preview.StatusText;
                _captureOcrBox.Text = preview.OcrLines != null && preview.OcrLines.Count > 0
                    ? string.Join(Environment.NewLine, preview.OcrLines)
                    : "(no text detected)";

                if (preview.PreviewPng != null && preview.PreviewPng.Length > 0)
                {
                    var bmp = new BitmapImage();
                    using (var ms = new MemoryStream(preview.PreviewPng))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();
                    }
                    _capturePreviewImage.Source = bmp;
                }
                else
                {
                    _capturePreviewImage.Source = null;
                }
            }
            catch (Exception ex)
            {
                if (!_detached)
                {
                    _captureStatusText.Text = "Capture error: " + ex.Message;
                    AddLogLine("Capture error: " + ex.Message);
                }
            }
            finally
            {
                if (!_detached)
                {
                    _testCapBtn.IsEnabled = true;
                    _wakeCapBtn.IsEnabled = true;
                }
            }
        }

        private void OnImportLegacyConfig()
        {
            if (_detached) return;
            var ofd = new OpenFileDialog
            {
                Title = "Select legacy romulti-config.json",
                Filter = "JSON Config (*.json)|*.json"
            };
            var owner = Window.GetWindow(this);
            bool? picked = owner != null ? ofd.ShowDialog(owner) : ofd.ShowDialog();
            if (picked != true || _detached) return;
            string err;
            if (!_ext.ImportLegacyConfig(ofd.FileName, out err))
            {
                if (!_detached)
                    MessageBox.Show("Import failed:\n" + err, "Clover Event Watcher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!_detached) LoadConfigIntoControls();
        }

        private void AddLogLine(string line, bool alreadyTimestamped = false)
        {
            string entry = alreadyTimestamped ? line : ("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line);
            _logItems.Insert(0, entry);
            while (_logItems.Count > 80)
                _logItems.RemoveAt(_logItems.Count - 1);
        }

        private Border WrapCard(UIElement child, Thickness margin)
        {
            return new Border
            {
                Background = _theme.BgElevated,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10),
                Margin = margin,
                Child = child
            };
        }

        private TextBlock MakeSectionTitle(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextPrimary,
                Margin = new Thickness(0, 0, 0, 8)
            };
        }

        private TextBlock MakeLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 11,
                Foreground = _theme.TextSecondary,
                Margin = new Thickness(0, 0, 0, 3)
            };
        }

        private TextBox MakeTextBox()
        {
            return new TextBox
            {
                Background = _theme.BgCanvas,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
                CaretBrush = _theme.TextPrimary,
                Padding = new Thickness(7, 4, 7, 4),
                FontSize = 12
            };
        }

        private CheckBox MakeCheckBox(string text)
        {
            return new CheckBox
            {
                Content = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = _theme.TextPrimary,
                    FontSize = 12
                },
                Foreground = _theme.TextPrimary,
                Margin = new Thickness(0, 0, 0, 5)
            };
        }

        private static Button MakeButton(string text, Brush bg, Brush fg, Brush border)
        {
            return new Button
            {
                Content = text,
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private static void SelectComboValue(ComboBox box, string label)
        {
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (string.Equals(box.Items[i].ToString(), label, StringComparison.OrdinalIgnoreCase))
                {
                    box.SelectedIndex = i;
                    return;
                }
            }
            if (!string.IsNullOrWhiteSpace(label))
            {
                box.Items.Add(label);
                box.SelectedIndex = box.Items.Count - 1;
            }
            else if (box.Items.Count > 0)
            {
                box.SelectedIndex = 0;
            }
        }

        private static int ParseComboSeconds(ComboBox box, int fallback)
        {
            string s = box.SelectedItem != null ? box.SelectedItem.ToString().TrimEnd('s', 'S') : "";
            int val;
            return int.TryParse(s, out val) ? val : fallback;
        }
    }
}
