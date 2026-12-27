using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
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
        private readonly Dictionary<string, RuleRow> _ruleRows = new Dictionary<string, RuleRow>(StringComparer.OrdinalIgnoreCase);
        private readonly List<RadioButton> _filters = new List<RadioButton>();

        private Button _toggleWatcherBtn;
        private Run _statusText;
        private TextBox _ruleSearch;
        private TextBlock _noRules;
        private bool _loading;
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
        private TextBlock _capturePreviewEmpty;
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

        private sealed class RuleRow
        {
            public EventRule Rule;
            public Border Box;
            public EventAlertLevel Level;
            public Dictionary<EventAlertLevel, RadioButton> Choices = new Dictionary<EventAlertLevel, RadioButton>();
        }

        private void BuildUi()
        {
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            UIElement header = BuildHeader();
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });

            var leftScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = BuildSettings()
            };
            Grid.SetColumn(leftScroll, 0);
            cols.Children.Add(leftScroll);

            Grid rightGrid = BuildRulesAndLogPanel();
            Grid.SetColumn(rightGrid, 2);
            cols.Children.Add(rightGrid);

            Grid.SetRow(cols, 1);
            root.Children.Add(cols);
            Content = root;
        }

        private UIElement BuildHeader()
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var importBtn = MakeButton("Import old settings", Brushes.Transparent, _theme.TextSecondary, Brushes.Transparent);
            importBtn.ToolTip = "Take over the settings of the old Clover tool (romulti-config.json)";
            importBtn.Margin = new Thickness(0, 0, 6, 0);
            importBtn.Click += (s, e) => OnImportLegacyConfig();
            actions.Children.Add(importBtn);

            _toggleWatcherBtn = MakeButton("", CloverStyles.ActionBlue, Brushes.White, CloverStyles.ActionBlue);
            _toggleWatcherBtn.FontWeight = FontWeights.SemiBold;
            _toggleWatcherBtn.Padding = new Thickness(10, 6, 14, 6);
            _toggleWatcherBtn.Click += (s, e) =>
            {
                SaveControlsToConfig();
                if (_ext.IsWatcherRunning) _ext.StopWatcher();
                else _ext.StartWatcher();
            };
            actions.Children.Add(_toggleWatcherBtn);

            var sign = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(10),
                Background = _theme.StatusGreenBg,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new System.Windows.Shapes.Path
                {
                    Data = CloverStyles.Clover,
                    Fill = _theme.StatusGreen,
                    Width = 24,
                    Height = 24,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };

            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock
            {
                Text = "Clover Event Watcher",
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextPrimary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string language = ChatOcrEngine.GetAvailableOcrLanguage();
            _statusText = new Run { FontWeight = FontWeights.SemiBold };
            var status = new TextBlock { FontSize = 12, Foreground = _theme.TextSecondary, TextTrimming = TextTrimming.CharacterEllipsis };
            status.Inlines.Add(_statusText);
            status.Inlines.Add(language == null ? new Run("  ·  Windows cannot read text: add an English language pack") { Foreground = _theme.StatusAmber }
                : new Run("  ·  reads the chat as " + language));
            titles.Children.Add(status);

            var header = new DockPanel();
            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);
            header.Children.Add(sign);
            header.Children.Add(titles);
            return new Border
            {
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 12),
                Margin = new Thickness(0, 0, 0, 12),
                Child = header
            };
        }

        private StackPanel BuildSettings()
        {
            var stack = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };

            stack.Children.Add(MakeSectionTitle("Discord"));
            _useSharedWebhookCheck = MakeSwitch("Use RoMulti's webhook", "Send to the webhook that is set in RoMulti (Settings, Webhook)");
            _useSharedWebhookCheck.Click += (s, e) => _webhookBox.IsEnabled = _useSharedWebhookCheck.IsChecked != true;
            stack.Children.Add(_useSharedWebhookCheck);

            stack.Children.Add(MakeLabel("Webhook URL"));
            var whRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _webhookBox = MakeTextBox("https://discord.com/api/webhooks/...");
            Button testWhBtn = MakeButton("Test", _theme.BgElevated, _theme.TextPrimary, _theme.BorderSubtle);
            testWhBtn.ToolTip = "Send a test message to Discord";
            testWhBtn.Margin = new Thickness(6, 0, 0, 0);
            testWhBtn.Click += async (s, e) =>
            {
                testWhBtn.IsEnabled = false;
                try
                {
                    SaveControlsToConfig();
                    var res = await _ext.TestWebhookAsync();
                    if (!_detached)
                        AddLogLine(res.Sent ? "Discord test message sent." : ("Webhook test failed: " + res.Message));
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
            DockPanel.SetDock(testWhBtn, Dock.Right);
            whRow.Children.Add(testWhBtn);
            whRow.Children.Add(_webhookBox);
            stack.Children.Add(whRow);

            var metaRow = new Grid();
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pingPanel = new StackPanel();
            pingPanel.Children.Add(MakeLabel("Who to ping"));
            _pingBox = MakeTextBox("@everyone");
            _pingBox.ToolTip = "@everyone, or <@UserID> for one person";
            pingPanel.Children.Add(_pingBox);
            metaRow.Children.Add(pingPanel);
            var psPanel = new StackPanel();
            psPanel.Children.Add(MakeLabel("Private server code"));
            _psCodeBox = MakeTextBox("Optional");
            psPanel.Children.Add(_psCodeBox);
            Grid.SetColumn(psPanel, 2);
            metaRow.Children.Add(psPanel);
            stack.Children.Add(metaRow);

            stack.Children.Add(MakeDivider());
            stack.Children.Add(MakeSectionTitle("Watching"));
            _scanIntervalCombo = MakeSecondsBox(2, 3, 5, 8, 10, 15);
            stack.Children.Add(MakeRow("Read the chat every", _scanIntervalCombo));
            _autoPeekCheck = MakeSwitch("Wake AFK accounts for a look", "While you are away from the PC, sleeping AFK accounts are woken for a moment so that their chat can be read");
            stack.Children.Add(_autoPeekCheck);
            _peekIntervalCombo = MakeSecondsBox(30, 45, 60, 90, 120);
            stack.Children.Add(MakeRow("Wake them every", _peekIntervalCombo));
            _wakeAntiAfkCheck = MakeSwitch("Also read during Anti-AFK clicks", "RoMulti's Anti-AFK wakes an account anyway: its chat is read at that moment too");
            stack.Children.Add(_wakeAntiAfkCheck);
            _bgHoverCheck = MakeSwitch("Keep the chat visible in the background", "Tells Roblox that the mouse is over the chat, so that it does not fade. Your own mouse does not move.");
            stack.Children.Add(_bgHoverCheck);
            _watchMainCheck = MakeSwitch("Also watch the Main account", "Otherwise only the AFK Saver accounts are read");
            stack.Children.Add(_watchMainCheck);

            stack.Children.Add(MakeDivider());
            stack.Children.Add(MakeSectionTitle("Alerts"));
            _attachShotCheck = MakeSwitch("Send a picture of the chat", "Adds the part of the chat with the event to the Discord message");
            stack.Children.Add(_attachShotCheck);
            _mapChangeCheck = MakeSwitch("Tell me when an account changes map", "Also when it is teleported to the Clover Library");
            stack.Children.Add(_mapChangeCheck);

            foreach (CheckBox box in new[] { _useSharedWebhookCheck, _autoPeekCheck, _wakeAntiAfkCheck, _bgHoverCheck, _watchMainCheck, _attachShotCheck, _mapChangeCheck })
                box.Click += (s, e) => SaveControlsToConfig();
            foreach (TextBox box in new[] { _webhookBox, _pingBox, _psCodeBox })
                box.LostKeyboardFocus += (s, e) => SaveControlsToConfig();
            foreach (ComboBox box in new[] { _scanIntervalCombo, _peekIntervalCombo })
                box.SelectionChanged += (s, e) => SaveControlsToConfig();

            stack.Children.Add(MakeDivider());
            stack.Children.Add(MakeSectionTitle("Try it"));
            _captureTargetCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
            stack.Children.Add(_captureTargetCombo);

            var capRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            _testCapBtn = MakeButton("Read chat now", _theme.BgElevated, _theme.TextPrimary, _theme.BorderSubtle);
            _testCapBtn.Margin = new Thickness(0, 0, 6, 6);
            _testCapBtn.Click += (s, e) => RunTestCapture(wakeFirst: false);
            capRow.Children.Add(_testCapBtn);
            _wakeCapBtn = MakeButton("Wake and read", _theme.BgElevated, _theme.TextPrimary, _theme.BorderSubtle);
            _wakeCapBtn.ToolTip = "For an account that is minimized or asleep";
            _wakeCapBtn.Margin = new Thickness(0, 0, 0, 6);
            _wakeCapBtn.Click += (s, e) => RunTestCapture(wakeFirst: true);
            capRow.Children.Add(_wakeCapBtn);
            stack.Children.Add(capRow);

            _captureStatusText = new TextBlock
            {
                Text = "Choose an account to check that its chat can be read.",
                FontSize = 11.5,
                Foreground = _theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            };
            stack.Children.Add(_captureStatusText);

            _capturePreviewImage = new Image { MaxHeight = 140, Stretch = Stretch.Uniform };
            _capturePreviewEmpty = MakeEmptyText("The picture of the chat shows up here.");
            var preview = new Grid { MinHeight = 64 };
            preview.Children.Add(_capturePreviewEmpty);
            preview.Children.Add(_capturePreviewImage);
            stack.Children.Add(new Border
            {
                Background = _theme.BgCanvas,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                Margin = new Thickness(0, 0, 0, 8),
                Child = preview
            });

            _captureOcrBox = MakeTextBox("The text that was read shows up here.");
            _captureOcrBox.IsReadOnly = true;
            _captureOcrBox.AcceptsReturn = true;
            _captureOcrBox.TextWrapping = TextWrapping.Wrap;
            _captureOcrBox.Height = 76;
            _captureOcrBox.VerticalContentAlignment = VerticalAlignment.Top;
            _captureOcrBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _captureOcrBox.FontFamily = new FontFamily("Consolas");
            _captureOcrBox.FontSize = 11.5;
            stack.Children.Add(_captureOcrBox);
            return stack;
        }

        private Grid BuildRulesAndLogPanel()
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2.4, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var top = new StackPanel();
            top.Children.Add(MakeSectionTitle("Event rules"));
            _ruleSearch = MakeTextBox("Search events");
            _ruleSearch.TextChanged += (s, e) => FilterRules();
            _ruleSearch.Margin = new Thickness(0, 0, 0, 8);
            top.Children.Add(_ruleSearch);
            var filterRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (EventAlertLevel? level in new EventAlertLevel?[] { null, EventAlertLevel.Ping, EventAlertLevel.Normal, EventAlertLevel.Ignore })
            {
                RadioButton filter = MakeChoice("");
                filter.Tag = level;
                filter.IsChecked = level == null;
                filter.Click += (s, e) => FilterRules();
                _filters.Add(filter);
                filterRow.Children.Add(filter);
            }
            top.Children.Add(filterRow);
            grid.Children.Add(top);

            var rulesList = new StackPanel();
            foreach (EventRule rule in EventCatalog.Rules)
                rulesList.Children.Add(BuildRuleRow(rule));
            _noRules = MakeEmptyText("No event fits.");
            _noRules.Visibility = Visibility.Collapsed;
            rulesList.Children.Add(_noRules);
            Border rulesBox = MakeWell(new ScrollViewer
            {
                Content = rulesList,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            });
            Grid.SetRow(rulesBox, 1);
            grid.Children.Add(rulesBox);

            TextBlock logTitle = MakeSectionTitle("Log");
            logTitle.Margin = new Thickness(0, 14, 0, 8);
            Grid.SetRow(logTitle, 2);
            grid.Children.Add(logTitle);

            var line = new DataTemplate();
            var lineText = new FrameworkElementFactory(typeof(TextBlock));
            lineText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
            lineText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            line.VisualTree = lineText;
            var row = new Style(typeof(ListBoxItem));
            row.Setters.Add(new Setter(Control.TemplateProperty, CloverStyles.LogRow));
            var logList = new ListBox
            {
                ItemsSource = _logItems,
                ItemTemplate = line,
                ItemContainerStyle = row,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _theme.TextPrimary,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                Padding = new Thickness(0, 6, 0, 6)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(logList, ScrollBarVisibility.Disabled);
            TextBlock noLog = MakeEmptyText("Nothing yet. Alerts and test results show up here.");
            _logItems.CollectionChanged += (s, e) => noLog.Visibility = _logItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var log = new Grid();
            log.Children.Add(logList);
            log.Children.Add(noLog);
            Border logBox = MakeWell(log);
            Grid.SetRow(logBox, 3);
            grid.Children.Add(logBox);
            return grid;
        }

        private Border BuildRuleRow(EventRule rule)
        {
            var row = new RuleRow { Rule = rule };
            var choices = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (EventAlertLevel level in new[] { EventAlertLevel.Ignore, EventAlertLevel.Normal, EventAlertLevel.Ping })
            {
                EventAlertLevel picked = level;
                RadioButton choice = MakeChoice(LevelName(level));
                choice.ToolTip = level == EventAlertLevel.Ping ? "Discord message that pings" : level == EventAlertLevel.Normal ? "Discord message without a ping" : "No message";
                System.Windows.Automation.AutomationProperties.SetName(choice, rule.DisplayName + ": " + LevelName(level));
                choice.Click += (s, e) => SetRuleLevel(rule, picked);
                row.Choices[level] = choice;
                choices.Children.Add(choice);
            }
            var segment = new Border
            {
                Background = _theme.BgSurface,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = choices
            };

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = rule.DisplayName,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextPrimary,
                TextWrapping = TextWrapping.Wrap
            });
            text.Children.Add(new TextBlock
            {
                Text = rule.Hint,
                ToolTip = rule.Category + "\n" + rule.Hint,
                FontSize = 11,
                Foreground = _theme.TextSecondary,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var line = new DockPanel();
            DockPanel.SetDock(segment, Dock.Right);
            line.Children.Add(segment);
            line.Children.Add(text);
            row.Box = new Border
            {
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 7, 8, 7),
                Child = line
            };
            _ruleRows[rule.Id] = row;
            return row.Box;
        }

        private void FilterRules()
        {
            RadioButton filter = _filters.FirstOrDefault(f => f.IsChecked == true);
            var level = filter == null ? null : (EventAlertLevel?)filter.Tag;
            string search = _ruleSearch.Text.Trim();
            int shown = 0;
            foreach (RuleRow row in _ruleRows.Values)
            {
                bool fits = (level == null || row.Level == level.Value) &&
                    (row.Rule.DisplayName + " " + row.Rule.Category + " " + row.Rule.Hint).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
                row.Box.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
                if (fits) shown++;
            }
            _noRules.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            StyleFilters();
        }

        private void StyleFilters()
        {
            foreach (RadioButton filter in _filters)
            {
                var level = (EventAlertLevel?)filter.Tag;
                filter.Content = (level == null ? "All " : LevelName(level.Value) + " ") + _ruleRows.Values.Count(r => level == null || r.Level == level.Value);
                bool on = filter.IsChecked == true;
                filter.Background = on ? _theme.AccentBlueBg : Brushes.Transparent;
                filter.Foreground = on ? _theme.AccentBlue : _theme.TextSecondary;
            }
        }

        private static string LevelName(EventAlertLevel level)
        {
            return level == EventAlertLevel.Ping ? "Ping" : level == EventAlertLevel.Normal ? "Notify" : "Off";
        }

        private void LoadConfigIntoControls()
        {
            var cfg = _ext.GetConfigSnapshot();
            _loading = true;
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
                ShowRuleLevel(rule.Id, cfg.GetEffectiveLevel(rule));
            _loading = false;
            FilterRules();
        }

        // Every change is saved at once; there is no Save button to forget.
        private void SaveControlsToConfig()
        {
            if (_loading || _detached) return;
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

        private void SetRuleLevel(EventRule rule, EventAlertLevel level)
        {
            _ext.UpdateAndSaveConfig(cfg => cfg.SetLevel(rule.Id, level));
            ShowRuleLevel(rule.Id, level);
            // The row stays in sight until the filter is used again, so a wrong click can be put right.
            StyleFilters();
        }

        private void ShowRuleLevel(string ruleId, EventAlertLevel level)
        {
            RuleRow row = _ruleRows[ruleId];
            row.Level = level;
            foreach (var choice in row.Choices)
            {
                bool on = choice.Key == level;
                choice.Value.IsChecked = on;
                choice.Value.Background = !on ? Brushes.Transparent : level == EventAlertLevel.Ping ? _theme.StatusAmberBg : level == EventAlertLevel.Normal ? _theme.AccentBlueBg : _theme.BgHover;
                choice.Value.Foreground = !on ? _theme.TextSecondary : level == EventAlertLevel.Ping ? _theme.StatusAmber : level == EventAlertLevel.Normal ? _theme.AccentBlue : _theme.TextPrimary;
            }
        }

        private void UpdateWatcherVisual(bool running)
        {
            _statusText.Text = running ? "Watching" : "Stopped";
            _statusText.Foreground = running ? _theme.StatusGreen : _theme.TextSecondary;
            Brush text = running ? (Brush)_theme.TextPrimary : Brushes.White;
            _toggleWatcherBtn.Background = running ? _theme.BgElevated : CloverStyles.ActionBlue;
            _toggleWatcherBtn.BorderBrush = running ? _theme.BorderSubtle : CloverStyles.ActionBlue;
            _toggleWatcherBtn.Foreground = text;
            _toggleWatcherBtn.Content = CloverStyles.IconAndText(running ? CloverStyles.Stop : CloverStyles.Play, running ? "Stop watcher" : "Start watcher", text);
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
                _captureStatusText.Text = "Reading the chat...";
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
                _capturePreviewEmpty.Visibility = _capturePreviewImage.Source == null ? Visibility.Visible : Visibility.Collapsed;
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

        // A darker area for lists.
        private Border MakeWell(UIElement child)
        {
            return new Border
            {
                Background = _theme.BgCanvas,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 2, 4, 2),
                Child = child
            };
        }

        private Border MakeDivider()
        {
            return new Border { Height = 1, Background = _theme.BorderSubtle, Margin = new Thickness(0, 14, 0, 14) };
        }

        private TextBlock MakeSectionTitle(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 13.5,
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
                FontSize = 11.5,
                Foreground = _theme.TextSecondary,
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        private TextBlock MakeEmptyText(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = _theme.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 14, 16, 14),
                IsHitTestVisible = false
            };
        }

        private TextBox MakeTextBox(string empty)
        {
            return new TextBox
            {
                Template = CloverStyles.TextBox,
                Tag = empty,
                Background = _theme.BgCanvas,
                Foreground = _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
                CaretBrush = _theme.TextPrimary,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(7, 5, 7, 5),
                MinHeight = 30,
                FontSize = 12.5
            };
        }

        private CheckBox MakeSwitch(string text, string tip)
        {
            return new CheckBox
            {
                Template = CloverStyles.Switch,
                Content = MakeRowText(text),
                Background = _theme.BgElevated,
                BorderBrush = _theme.BorderSubtle,
                Foreground = _theme.TextSecondary,
                ToolTip = tip,
                MinHeight = 30,
                Cursor = Cursors.Hand
            };
        }

        private TextBlock MakeRowText(string text)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = _theme.TextPrimary, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        }

        private DockPanel MakeRow(string text, FrameworkElement control)
        {
            var row = new DockPanel { MinHeight = 34 };
            DockPanel.SetDock(control, Dock.Right);
            row.Children.Add(control);
            row.Children.Add(MakeRowText(text));
            return row;
        }

        private static ComboBox MakeSecondsBox(params int[] seconds)
        {
            var box = new ComboBox { Width = 68, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (int value in seconds) box.Items.Add(value + "s");
            return box;
        }

        private static RadioButton MakeChoice(string text)
        {
            return new RadioButton { Template = CloverStyles.Choice, Content = text, FontSize = 11.5, Padding = new Thickness(8, 3, 8, 3), Cursor = Cursors.Hand };
        }

        private static Button MakeButton(string text, Brush bg, Brush fg, Brush border)
        {
            return new Button
            {
                Template = CloverStyles.Button,
                Content = text,
                Background = bg,
                Foreground = fg,
                BorderBrush = border,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                Cursor = Cursors.Hand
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
