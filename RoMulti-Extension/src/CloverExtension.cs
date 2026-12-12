using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RoMulti.Extensions;

namespace CloverEventWatcher
{
    public sealed class CloverCapturePreview
    {
        public string AccountLabel { get; set; }
        public string StatusText { get; set; }
        public byte[] PreviewPng { get; set; }
        public List<string> OcrLines { get; set; }
        public List<MatchedEvent> Matches { get; set; }
    }

    public sealed class CloverExtension : IRoMultiExtension
    {
        private const ushort VK_SLASH = 0xBF;
        private const ushort SCAN_SLASH = 0x35;
        private const ushort VK_RETURN = 0x0D;
        private const ushort SCAN_RETURN = 0x1C;

        private IRoMultiHost _host;
        private string _configPath;
        private CloverConfig _config = new CloverConfig();
        private readonly RobloxLogTracker _logTracker = new RobloxLogTracker();
        private readonly DiscordNotifier _notifier = new DiscordNotifier();
        private readonly object _stateLock = new object();
        private readonly SemaphoreSlim _scanGate = new SemaphoreSlim(1, 1);

        private List<ExtensionInstanceSnapshot> _latestInstances = new List<ExtensionInstanceSnapshot>();
        private Timer _scanTimer;
        private DateTime _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(15);
        private volatile bool _watcherRunning;
        private volatile bool _disposed;
        private CloverView _view;

        public string Id { get { return "clover-event-watcher"; } }
        public string DisplayName { get { return "Clover Event Watcher"; } }
        public string Version { get { return "1.6.0"; } }
        public bool HasActiveBackgroundWork { get { return _watcherRunning; } }

        internal IRoMultiHost Host { get { return _host; } }
        internal CloverConfig Config { get { return _config; } }
        internal bool IsWatcherRunning { get { return _watcherRunning; } }

        internal event Action<string> ActivityLogged;
        internal event Action<bool> WatcherStateChanged;
        internal event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesRefreshed;

        public void Initialize(IRoMultiHost host)
        {
            _host = host;
            _configPath = Path.Combine(host.ExtensionDataDir ?? ".", "clover-config.json");
            _config = CloverConfig.Load(_configPath);

            var initial = host.GetInstances();
            if (initial != null)
            {
                lock (_stateLock) _latestInstances = initial.ToList();
            }

            host.InstancesUpdated += OnHostInstancesUpdated;
            host.AntiAfkInstanceFocused += OnHostAntiAfkInstanceFocused;
            _watcherRunning = false;
            host.Log("INFO", "Clover Event Watcher ready (OCR: " + (ChatOcrEngine.GetAvailableOcrLanguage() ?? "unavailable") + ").");
        }

        public UIElement CreateView()
        {
            if (_view == null)
                _view = new CloverView(this);
            return _view;
        }

        public void OnActiveChanged(bool isSelectedInUi)
        {
            if (isSelectedInUi && _view != null)
                _view.RefreshInstancesFromExtension();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StopWatcher();
            if (_host != null)
            {
                _host.InstancesUpdated -= OnHostInstancesUpdated;
                _host.AntiAfkInstanceFocused -= OnHostAntiAfkInstanceFocused;
            }
            // Note: _scanGate has no unmanaged WaitHandle allocated; avoid disposing it
            // while ThreadPool timer callbacks may still be draining.
        }

        internal IReadOnlyList<ExtensionInstanceSnapshot> GetLatestInstances()
        {
            lock (_stateLock)
                return _latestInstances.ToList().AsReadOnly();
        }

        internal string GetEffectiveWebhookUrl()
        {
            if (_config.UseSharedRoMultiWebhook && _host != null)
            {
                string shared = _host.GetSharedDiscordWebhookUrl();
                if (!string.IsNullOrWhiteSpace(shared)) return shared.Trim();
            }
            return (_config.WebhookUrl ?? "").Trim();
        }

        internal void SaveConfig()
        {
            if (!string.IsNullOrWhiteSpace(_configPath))
                _config.Save(_configPath);
            if (_watcherRunning)
                RestartScanTimer();
        }

        internal bool ImportLegacyConfig(string legacyPath, out string error)
        {
            error = null;
            try
            {
                var imported = CloverConfig.ImportFromLegacyFile(legacyPath);
                if (imported == null)
                {
                    error = "Could not parse legacy romulti-config.json.";
                    return false;
                }
                _config = imported;
                SaveConfig();
                EmitLog("Imported legacy Clover config successfully.");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal void StartWatcher()
        {
            if (_disposed || _watcherRunning) return;
            _watcherRunning = true;
            _notifier.ResetBaselines();
            _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(8);
            RestartScanTimer();
            EmitLog("Event Watcher started (scan every " + _config.ScanIntervalSeconds + "s).");
            if (_host != null) _host.Log("OK", "Event Watcher started.");
            RaiseWatcherStateChanged(true);
        }

        internal void StopWatcher()
        {
            if (!_watcherRunning && _scanTimer == null) return;
            _watcherRunning = false;
            var t = Interlocked.Exchange(ref _scanTimer, null);
            if (t != null) t.Dispose();
            if (!_disposed)
            {
                EmitLog("Event Watcher stopped.");
                if (_host != null) _host.Log("INFO", "Event Watcher stopped.");
                RaiseWatcherStateChanged(false);
            }
        }

        internal Task<DiscordSendResult> TestWebhookAsync()
        {
            return _notifier.SendTestWebhookAsync(GetEffectiveWebhookUrl(), _config.PingText, _config.PrivateServerCode);
        }

        internal async Task<CloverCapturePreview> TestCaptureAsync(int processId, bool wakeChatFirst)
        {
            var inst = GetLatestInstances().FirstOrDefault(x => x.ProcessId == processId);
            if (inst == null || inst.WindowHandle == IntPtr.Zero)
            {
                return new CloverCapturePreview
                {
                    AccountLabel = "(none)",
                    StatusText = "Select a running Roblox account with an open window first.",
                    OcrLines = new List<string>(),
                    Matches = new List<MatchedEvent>()
                };
            }

            string prevPlace;
            var server = _logTracker.GetServerInfoForInstance(inst.ProcessId,
                inst.StartTimeUtc == DateTime.MinValue ? DateTime.MinValue : inst.StartTimeUtc.ToLocalTime(),
                out prevPlace, updateTrackedPlace: false);
            string placeId = (server != null && !string.IsNullOrEmpty(server.PlaceId)) ? server.PlaceId : inst.PlaceId;

            ChatCaptureResult cap = null;
            if (wakeChatFirst && _host != null && !inst.IsDocked)
            {
                RawDualCrop rawCrop = null;
                await Task.Run(() =>
                {
                    _host.TryBorrowInstanceFocus(inst.ProcessId, "Clover Test Capture", 0, canContinue =>
                    {
                        rawCrop = WakeChatAndCaptureRaw(inst.WindowHandle, placeId, canContinue);
                        return rawCrop != null;
                    });
                });
                if (rawCrop != null)
                {
                    using (rawCrop)
                        cap = await ChatOcrEngine.RecognizeFromRawCropsAsync(rawCrop);
                }
            }

            if (cap == null)
            {
                cap = await ChatOcrEngine.CaptureAndReadWindowAsync(inst.WindowHandle, _config.BackgroundChatHover, placeId);
            }

            var matches = cap != null && cap.OcrLines != null
                ? EventCatalog.MatchLines(cap.OcrLines, _config)
                : new List<MatchedEvent>();

            string status = cap == null || !cap.Captured
                ? "Capture failed (" + (cap != null ? cap.DiagnosticNote : "no frame") + ")"
                : cap.LooksBlack
                    ? "Frame looks black (window minimized or fully covered on single monitor)."
                    : string.Format("Captured OK — {0} OCR line(s), {1} matched rule(s).", cap.OcrLines.Count, matches.Count);

            return new CloverCapturePreview
            {
                AccountLabel = inst.Label,
                StatusText = status,
                PreviewPng = cap != null ? cap.RawCropPng : null,
                OcrLines = cap != null ? cap.OcrLines : new List<string>(),
                Matches = matches
            };
        }

        private void RestartScanTimer()
        {
            var old = Interlocked.Exchange(ref _scanTimer, null);
            if (old != null) old.Dispose();
            if (!_watcherRunning || _disposed) return;

            int periodMs = Math.Max(2, Math.Min(60, _config.ScanIntervalSeconds)) * 1000;
            _scanTimer = new Timer(_ => RunScanTickBackground(), null, 500, periodMs);
        }

        private void OnHostInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)
        {
            var list = snapshot != null ? snapshot.ToList() : new List<ExtensionInstanceSnapshot>();
            lock (_stateLock) _latestInstances = list;

            var activePids = new HashSet<int>(list.Select(x => x.ProcessId));
            _logTracker.PruneExitedPids(activePids);
            _notifier.PruneExitedPids(activePids);

            var handler = InstancesRefreshed;
            if (handler != null) handler(list.AsReadOnly());
        }

        private void OnHostAntiAfkInstanceFocused(int pid, Func<bool> canContinue)
        {
            if (!_watcherRunning || !_config.WakeChatOnAntiAfk || _disposed) return;
            if (canContinue != null && !canContinue()) return;

            var inst = GetLatestInstances().FirstOrDefault(x => x.ProcessId == pid);
            if (inst == null || inst.WindowHandle == IntPtr.Zero) return;
            if (!inst.IsAfkSaver && !_config.WatchMainToo) return;

            SendWakeChatSlashEnter(canContinue);
            ClickNeutralViewport(inst.WindowHandle, canContinue);
        }

        internal void RunScanTickSafeForTest()
        {
            RunScanTickBackground();
        }

        private async void RunScanTickBackground()
        {
            bool entered = false;
            try
            {
                if (!_watcherRunning || _disposed) return;
                entered = _scanGate.Wait(0);
                if (!entered) return;
                if (!_watcherRunning || _disposed) return;
                await ExecuteScanCycleAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                EmitLog("Scan error: " + ex.Message);
            }
            finally
            {
                if (entered)
                {
                    try { _scanGate.Release(); } catch (ObjectDisposedException) { }
                }
            }
        }

        internal static bool ShouldProcessCaptureForBaseline(ChatCaptureResult cap)
        {
            return cap != null && cap.Captured && !cap.LooksBlack && cap.OcrLines != null;
        }

        private async Task ExecuteScanCycleAsync()
        {
            var all = GetLatestInstances();
            var targets = all.Where(x =>
                x != null &&
                !x.IsDisconnected &&
                x.WindowHandle != IntPtr.Zero &&
                (x.IsAfkSaver || _config.WatchMainToo)).ToList();

            if (targets.Count == 0) return;

            bool peekDue = _config.AutoPeekEnabled && DateTime.UtcNow >= _nextAutoPeekUtc;
            bool peekedAny = false;
            string webhook = GetEffectiveWebhookUrl();

            foreach (var inst in targets)
            {
                if (!_watcherRunning || _disposed) return;

                string prevPlaceId;
                DateTime startLocal = inst.StartTimeUtc == DateTime.MinValue ? DateTime.MinValue : inst.StartTimeUtc.ToLocalTime();
                var server = _logTracker.GetServerInfoForInstance(inst.ProcessId, startLocal, out prevPlaceId, updateTrackedPlace: true);
                string placeId = (server != null && !string.IsNullOrEmpty(server.PlaceId)) ? server.PlaceId : inst.PlaceId;

                if (_config.AlertOnMapChange && !string.IsNullOrEmpty(prevPlaceId) && server != null && !string.IsNullOrEmpty(server.PlaceId))
                {
                    EmitLog(string.Format("{0} moved from Place {1} to {2}.", inst.Label, prevPlaceId, server.PlaceId));
                    if (!string.IsNullOrEmpty(webhook))
                    {
                        var mapRes = await _notifier.SendMapChangeAlertAsync(webhook, _config.PingText, inst, prevPlaceId, server, _config.PrivateServerCode).ConfigureAwait(false);
                        if (mapRes.Sent && _host != null)
                            _host.ShowNotification("Clover — Map Change", inst.Label + " moved to Place " + server.PlaceId, true);
                    }
                }

                ChatCaptureResult cap = null;
                bool canPeekThis = peekDue && inst.IsAfkSaver && !inst.IsDocked && _host != null;
                if (canPeekThis)
                {
                    RawDualCrop rawCrop = null;
                    bool borrowed = _host.TryBorrowInstanceFocus(inst.ProcessId, "Clover AutoPeek", 15000, canContinue =>
                    {
                        rawCrop = WakeChatAndCaptureRaw(inst.WindowHandle, placeId, canContinue);
                        return rawCrop != null;
                    });
                    if (borrowed && rawCrop != null)
                    {
                        peekedAny = true;
                        using (rawCrop)
                            cap = await ChatOcrEngine.RecognizeFromRawCropsAsync(rawCrop).ConfigureAwait(false);
                    }
                }

                if (cap == null)
                {
                    bool pokeHover = _config.BackgroundChatHover && !NativeMethods.IsIconic(inst.WindowHandle);
                    cap = await ChatOcrEngine.CaptureAndReadWindowAsync(inst.WindowHandle, pokeHover, placeId).ConfigureAwait(false);
                }

                if (!ShouldProcessCaptureForBaseline(cap))
                    continue;

                List<string> timeline;
                var visible = EventCatalog.MatchAllOccurrences(cap.OcrLines, _config, out timeline);
                bool initBase;
                int baseCount;
                string jobId = server != null ? server.JobId : null;
                bool waitForPeekBaseline = _config.AutoPeekEnabled && inst.IsAfkSaver && !inst.IsDocked;
                var newEvents = _notifier.FilterNewOccurrencesForPid(
                    inst.ProcessId, jobId, timeline, visible,
                    waitForAutoPeekBaseline: waitForPeekBaseline,
                    initializedBaseline: out initBase,
                    baselineEventCount: out baseCount);

                if (initBase)
                {
                    EmitLog(string.Format("Baseline initialized for {0} ({1} existing event(s) suppressed).", inst.Label, baseCount));
                    continue;
                }

                foreach (var ev in newEvents)
                {
                    if (ev.EffectiveLevel == EventAlertLevel.Ignore) continue;
                    if (!string.IsNullOrEmpty(jobId) &&
                        _notifier.IsDuplicateOnSameServerAndRecord(jobId, ev.DedupeKey, inst.ProcessId, recordIfNew: true))
                        continue;

                    string lineSummary = string.Format("[{0}] {1} on {2}", ev.EffectiveLevel, ev.Rule.DisplayName, inst.Label);
                    EmitLog(lineSummary);
                    if (_host != null)
                    {
                        _host.Log("OK", lineSummary);
                        _host.ShowNotification("Clover Event: " + ev.Rule.DisplayName, inst.Label, ev.EffectiveLevel == EventAlertLevel.Ping);
                    }

                    if (!string.IsNullOrEmpty(webhook))
                    {
                        byte[] img = _config.AttachScreenshot ? cap.RawCropPng : null;
                        var res = await _notifier.SendEventAlertAsync(
                            webhook, _config.PingText, ev, inst, server, img,
                            skipTimeDedupe: false,
                            privateServerCode: _config.PrivateServerCode).ConfigureAwait(false);
                        if (!res.Sent && !res.SkippedAsDuplicate)
                            EmitLog("Discord error: " + res.Message);
                    }
                }
            }

            if (peekDue)
            {
                _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(peekedAny ? _config.AutoPeekIntervalSeconds : 20);
            }
        }

        private static RawDualCrop WakeChatAndCaptureRaw(IntPtr hwnd, string placeId, Func<bool> canContinue)
        {
            if (canContinue != null && !canContinue()) return null;
            NativeMethods.RECT r;
            if (NativeMethods.GetWindowRect(hwnd, out r))
            {
                int chatX = r.Left + Math.Min(110, Math.Max(40, (r.Right - r.Left) / 4));
                int topY = r.Top + Math.Min(95, Math.Max(55, (r.Bottom - r.Top) / 4));
                int botY = r.Bottom - Math.Min(90, Math.Max(50, (r.Bottom - r.Top) / 4));
                WiggleHoverAt(chatX, topY, canContinue);
                WiggleHoverAt(chatX, botY, canContinue);
            }
            SendWakeChatSlashEnter(canContinue);
            if (!SleepGuarded(140, canContinue)) return null;
            var crop = ChatOcrEngine.CaptureRawCropsSync(hwnd, placeId);
            ClickNeutralViewport(hwnd, canContinue);
            return crop;
        }

        private static void WiggleHoverAt(int x, int y, Func<bool> canContinue)
        {
            if (canContinue != null && !canContinue()) return;
            MoveAbsolute(x, y);
            if (!SleepGuarded(20, canContinue)) return;
            SendRelativeMouse(3, 0);
            if (!SleepGuarded(20, canContinue)) return;
            SendRelativeMouse(-3, 0);
        }

        private static void SendWakeChatSlashEnter(Func<bool> canContinue)
        {
            if (canContinue != null && !canContinue()) return;
            TapKey(VK_SLASH, SCAN_SLASH);
            if (!SleepGuarded(45, canContinue)) return;
            TapKey(VK_RETURN, SCAN_RETURN);
            SleepGuarded(35, canContinue);
        }

        internal static bool ClickNeutralViewport(IntPtr hwnd, Func<bool> canContinue)
        {
            if (hwnd == IntPtr.Zero || (canContinue != null && !canContinue())) return false;
            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(hwnd, out r)) return false;
            int w = r.Right - r.Left;
            int h = r.Bottom - r.Top;
            if (w < 100 || h < 100) return false;
            if (canContinue != null && !canContinue()) return false;
            MoveAbsolute(r.Left + (int)(w * 0.62), r.Top + (int)(h * 0.46));
            if (canContinue != null && !canContinue()) return false;
            var inputs = new[]
            {
                new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_LEFTDOWN } } },
                new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE, U = new NativeMethods.InputUnion { mi = new NativeMethods.MOUSEINPUT { dwFlags = NativeMethods.MOUSEEVENTF_LEFTUP } } }
            };
            return NativeMethods.SendInput(2, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT))) == 2;
        }

        internal static void GetPhysicalVirtualScreenBounds(out int left, out int top, out int width, out int height)
        {
            left = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
            top = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
            width = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN));
            height = Math.Max(1, NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN));
        }

        internal static void NormalizeVirtualScreenPoint(int x, int y, int vLeft, int vTop, int vWidth, int vHeight, out int nx, out int ny)
        {
            int w = Math.Max(1, vWidth);
            int h = Math.Max(1, vHeight);
            nx = (int)(((2L * (x - vLeft) + 1) * 32768) / w);
            ny = (int)(((2L * (y - vTop) + 1) * 32768) / h);
        }

        private static void MoveAbsolute(int x, int y)
        {
            int left, top, width, height;
            GetPhysicalVirtualScreenBounds(out left, out top, out width, out height);
            int nx, ny;
            NormalizeVirtualScreenPoint(x, y, left, top, width, height, out nx, out ny);
            var inp = new[]
            {
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_MOUSE,
                    U = new NativeMethods.InputUnion
                    {
                        mi = new NativeMethods.MOUSEINPUT
                        {
                            dx = nx,
                            dy = ny,
                            dwFlags = NativeMethods.MOUSEEVENTF_MOVE | NativeMethods.MOUSEEVENTF_ABSOLUTE | NativeMethods.MOUSEEVENTF_VIRTUALDESK
                        }
                    }
                }
            };
            NativeMethods.SendInput(1, inp, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static void SendRelativeMouse(int dx, int dy)
        {
            var inp = new[]
            {
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_MOUSE,
                    U = new NativeMethods.InputUnion
                    {
                        mi = new NativeMethods.MOUSEINPUT { dx = dx, dy = dy, dwFlags = NativeMethods.MOUSEEVENTF_MOVE }
                    }
                }
            };
            NativeMethods.SendInput(1, inp, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static void TapKey(ushort vk, ushort scan)
        {
            var inputs = new[]
            {
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_KEYBOARD,
                    U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = NativeMethods.KEYEVENTF_SCANCODE } }
                },
                new NativeMethods.INPUT
                {
                    type = NativeMethods.INPUT_KEYBOARD,
                    U = new NativeMethods.InputUnion { ki = new NativeMethods.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = NativeMethods.KEYEVENTF_SCANCODE | NativeMethods.KEYEVENTF_KEYUP } }
                }
            };
            NativeMethods.SendInput(2, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private static bool SleepGuarded(int ms, Func<bool> canContinue)
        {
            int elapsed = 0;
            while (elapsed < ms)
            {
                if (canContinue != null && !canContinue()) return false;
                int chunk = Math.Min(20, ms - elapsed);
                Thread.Sleep(chunk);
                elapsed += chunk;
            }
            return canContinue == null || canContinue();
        }

        private void EmitLog(string message)
        {
            var handler = ActivityLogged;
            if (handler != null) handler("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message);
        }

        private void RaiseWatcherStateChanged(bool running)
        {
            var handler = WatcherStateChanged;
            if (handler != null) handler(running);
        }
    }
}
