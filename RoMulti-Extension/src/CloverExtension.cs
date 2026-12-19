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
        public string StatusText { get; set; }
        public byte[] PreviewPng { get; set; }
        public List<string> OcrLines { get; set; }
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
        private readonly Dictionary<int, ChatOcrEngine.RowMemory> _rowMemory = new Dictionary<int, ChatOcrEngine.RowMemory>();
        private readonly object _stateLock = new object();
        private readonly SemaphoreSlim _scanGate = new SemaphoreSlim(1, 1);

        private sealed class MapChangeRetryState
        {
            public string TransitionKey;
            public int FailureCount;
            public DateTime NextRetryUtc;
        }

        private List<ExtensionInstanceSnapshot> _latestInstances = new List<ExtensionInstanceSnapshot>();
        private readonly Dictionary<int, MapChangeRetryState> _mapChangeRetries = new Dictionary<int, MapChangeRetryState>();
        private Timer _scanTimer;
        private int _activeTimerSeconds;
        private int _sessionEpoch;
        private CancellationTokenSource _watcherCts;
        private DateTime _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(15);
        private volatile bool _watcherRunning;
        private volatile bool _disposed;
        private CloverView _view;

        public string Id { get { return "clover-event-watcher"; } }
        public string DisplayName { get { return "Clover Event Watcher"; } }
        public string Version { get { return "1.6.3"; } }
        public bool HasActiveBackgroundWork { get { return _watcherRunning; } }

        internal IRoMultiHost Host { get { return _host; } }
        internal bool IsWatcherRunning { get { return _watcherRunning; } }

        internal event Action<string> ActivityLogged;
        internal event Action<bool> WatcherStateChanged;
        internal event Action<IReadOnlyList<ExtensionInstanceSnapshot>> InstancesRefreshed;

        public void Initialize(IRoMultiHost host)
        {
            _host = host;
            _configPath = Path.Combine(host.ExtensionDataDir ?? ".", "clover-config.json");
            lock (_stateLock)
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
            lock (_stateLock)
            {
                if (_disposed) return null;
                if (_view == null)
                    _view = new CloverView(this);
                return _view;
            }
        }

        public void OnActiveChanged(bool isSelectedInUi)
        {
            CloverView view;
            lock (_stateLock) view = _disposed ? null : _view;
            if (isSelectedInUi && view != null)
                view.RefreshInstancesFromExtension();
        }

        public void Dispose()
        {
            CloverView viewToDetach;
            lock (_stateLock)
            {
                if (_disposed) return;
                _disposed = true;
                viewToDetach = _view;
                _view = null;
            }
            StopWatcher();
            if (viewToDetach != null)
                viewToDetach.Detach();
            if (_host != null)
            {
                _host.InstancesUpdated -= OnHostInstancesUpdated;
                _host.AntiAfkInstanceFocused -= OnHostAntiAfkInstanceFocused;
            }
        }

        internal CloverConfig GetConfigSnapshot()
        {
            lock (_stateLock)
                return _config.Clone();
        }

        internal void UpdateAndSaveConfig(Action<CloverConfig> mutator)
        {
            CloverConfig toSave;
            int newInterval;
            bool needTimerReset;
            lock (_stateLock)
            {
                if (mutator != null) mutator(_config);
                toSave = _config.Clone();
                newInterval = Math.Max(2, Math.Min(60, _config.ScanIntervalSeconds));
                needTimerReset = _watcherRunning && _activeTimerSeconds != newInterval;
            }

            if (!string.IsNullOrWhiteSpace(_configPath))
            {
                try { toSave.Save(_configPath); }
                catch (Exception ex) { EmitLog("Config save error: " + ex.Message); }
            }
            if (needTimerReset)
                RestartScanTimer();
        }

        internal IReadOnlyList<ExtensionInstanceSnapshot> GetLatestInstances()
        {
            lock (_stateLock)
                return _latestInstances.ToList().AsReadOnly();
        }

        internal string GetEffectiveWebhookUrl(CloverConfig cfg)
        {
            if (cfg.UseSharedRoMultiWebhook && _host != null)
            {
                string shared = _host.GetSharedDiscordWebhookUrl();
                if (!string.IsNullOrWhiteSpace(shared)) return shared.Trim();
            }
            return (cfg.WebhookUrl ?? "").Trim();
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
                bool needTimerReset;
                lock (_stateLock)
                {
                    _config = imported;
                    int interval = Math.Max(2, Math.Min(60, _config.ScanIntervalSeconds));
                    needTimerReset = _watcherRunning && _activeTimerSeconds != interval;
                }
                if (!string.IsNullOrWhiteSpace(_configPath))
                    imported.Save(_configPath);
                if (needTimerReset)
                    RestartScanTimer();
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
            int intervalSec;
            CancellationTokenSource oldCts;
            lock (_stateLock)
            {
                if (_disposed || _watcherRunning) return;
                _watcherRunning = true;
                _sessionEpoch++;
                oldCts = _watcherCts;
                _watcherCts = new CancellationTokenSource();
                _mapChangeRetries.Clear();
                _rowMemory.Clear();
                intervalSec = Math.Max(2, Math.Min(60, _config.ScanIntervalSeconds));
            }
            if (oldCts != null) { try { oldCts.Cancel(); oldCts.Dispose(); } catch { } }
            _notifier.ResetBaselines();
            _logTracker.ResetTrackedPlaces();
            _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(8);
            RestartScanTimer();
            EmitLog("Event Watcher started (scan every " + intervalSec + "s).");
            if (_host != null) _host.Log("OK", "Event Watcher started.");
            RaiseWatcherStateChanged(true);
        }

        internal void StopWatcher()
        {
            Timer toDispose;
            CancellationTokenSource ctsToCancel;
            bool wasRunning;
            lock (_stateLock)
            {
                wasRunning = _watcherRunning;
                _watcherRunning = false;
                _sessionEpoch++;
                toDispose = _scanTimer;
                _scanTimer = null;
                _activeTimerSeconds = 0;
                ctsToCancel = _watcherCts;
                _watcherCts = null;
                _mapChangeRetries.Clear();
                _rowMemory.Clear();
            }
            if (ctsToCancel != null) { try { ctsToCancel.Cancel(); ctsToCancel.Dispose(); } catch { } }
            if (toDispose != null) toDispose.Dispose();
            if (wasRunning && !_disposed)
            {
                EmitLog("Event Watcher stopped.");
                if (_host != null) _host.Log("INFO", "Event Watcher stopped.");
                RaiseWatcherStateChanged(false);
            }
        }

        private bool IsSessionActive(int expectedEpoch, CancellationToken ct)
        {
            lock (_stateLock)
            {
                return _watcherRunning && !_disposed && _sessionEpoch == expectedEpoch && !ct.IsCancellationRequested;
            }
        }

        internal Task<DiscordSendResult> TestWebhookAsync()
        {
            var cfg = GetConfigSnapshot();
            return _notifier.SendTestWebhookAsync(GetEffectiveWebhookUrl(cfg), cfg.PingText, cfg.PrivateServerCode);
        }

        internal Task<CloverCapturePreview> TestCaptureAsync(int processId, bool wakeChatFirst)
        {
            return Task.Run(async () =>
            {
                var cfg = GetConfigSnapshot();
                var inst = GetLatestInstances().FirstOrDefault(x => x.ProcessId == processId);
                if (inst == null || inst.WindowHandle == IntPtr.Zero)
                {
                    return new CloverCapturePreview
                    {
                        StatusText = "Select a running Roblox account with an open window first.",
                        OcrLines = new List<string>()
                    };
                }

                string prevPlace;
                var server = _logTracker.GetServerInfoForInstance(inst.ProcessId, inst.StartTimeUtc, out prevPlace, updateTrackedPlace: false);
                string placeId = (server != null && !string.IsNullOrEmpty(server.PlaceId)) ? server.PlaceId : inst.PlaceId;

                ChatCaptureResult cap = null;
                if (wakeChatFirst && _host != null && !inst.IsDocked)
                {
                    RawDualCrop rawCrop = null;
                    try
                    {
                        _host.TryBorrowInstanceFocus(inst.ProcessId, "Clover Test Capture", 0, canContinue =>
                        {
                            rawCrop = WakeChatAndCaptureRaw(inst.WindowHandle, placeId, canContinue);
                            return rawCrop != null && rawCrop.HasFrame;
                        });
                        if (rawCrop != null && rawCrop.HasFrame)
                            cap = await ChatOcrEngine.RecognizeFromRawCropsAsync(rawCrop).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (rawCrop != null) rawCrop.Dispose();
                    }
                }

                if (cap == null)
                {
                    cap = await ChatOcrEngine.CaptureAndReadWindowAsync(inst.WindowHandle, cfg.BackgroundChatHover, placeId).ConfigureAwait(false);
                }

                var matches = cap != null && cap.OcrLines != null
                    ? EventCatalog.MatchLines(cap.OcrLines, cfg)
                    : new List<MatchedEvent>();

                string status = cap == null || !cap.Captured
                    ? "Capture failed (" + (cap != null ? cap.DiagnosticNote : "no frame") + ")"
                    : cap.LooksBlack
                        ? "Frame looks black (window minimized or fully covered on single monitor)."
                        : string.Format("Captured OK — {0} OCR line(s), {1} matched rule(s).", cap.OcrLines.Count, matches.Count);

                return new CloverCapturePreview
                {
                    StatusText = status,
                    PreviewPng = cap != null ? cap.RawCropPng : null,
                    OcrLines = cap != null ? cap.OcrLines : new List<string>()
                };
            });
        }

        private void RestartScanTimer()
        {
            Timer oldTimer;
            lock (_stateLock)
            {
                oldTimer = _scanTimer;
                _scanTimer = null;
                _activeTimerSeconds = 0;
                if (_watcherRunning && !_disposed)
                {
                    int sec = Math.Max(2, Math.Min(60, _config.ScanIntervalSeconds));
                    _activeTimerSeconds = sec;
                    _scanTimer = new Timer(_ => RunScanTickBackground(), null, 500, sec * 1000);
                }
            }
            if (oldTimer != null) oldTimer.Dispose();
        }

        private void OnHostInstancesUpdated(IReadOnlyList<ExtensionInstanceSnapshot> snapshot)
        {
            var list = snapshot != null ? snapshot.ToList() : new List<ExtensionInstanceSnapshot>();
            lock (_stateLock) _latestInstances = list;

            var activePids = new HashSet<int>(list.Select(x => x.ProcessId));
            lock (_stateLock)
            {
                foreach (int dead in _mapChangeRetries.Keys.Where(k => !activePids.Contains(k)).ToList())
                    _mapChangeRetries.Remove(dead);
                foreach (int dead in _rowMemory.Keys.Where(k => !activePids.Contains(k)).ToList())
                    _rowMemory.Remove(dead);
            }
            _logTracker.PruneExitedPids(activePids);
            _notifier.PruneExitedPids(activePids);

            var handler = InstancesRefreshed;
            if (handler != null) handler(list.AsReadOnly());
        }

        private void OnHostAntiAfkInstanceFocused(int pid, Func<bool> canContinue)
        {
            var cfg = GetConfigSnapshot();
            if (!_watcherRunning || !cfg.WakeChatOnAntiAfk || _disposed) return;
            if (canContinue != null && !canContinue()) return;

            var inst = GetLatestInstances().FirstOrDefault(x => x.ProcessId == pid);
            if (inst == null || inst.WindowHandle == IntPtr.Zero) return;
            if (!inst.IsAfkSaver && !cfg.WatchMainToo) return;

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
                int epoch;
                CancellationToken ct;
                lock (_stateLock)
                {
                    if (!_watcherRunning || _disposed || _watcherCts == null) return;
                    epoch = _sessionEpoch;
                    ct = _watcherCts.Token;
                }
                entered = _scanGate.Wait(0);
                if (!entered) return;
                if (!IsSessionActive(epoch, ct)) return;
                await ExecuteScanCycleAsync(epoch, ct).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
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

        private async Task ExecuteScanCycleAsync(int epoch, CancellationToken ct)
        {
            var cfg = GetConfigSnapshot();
            var all = GetLatestInstances();
            // Reserve log files for ALL live Roblox instances (including Main when WatchMainToo=false)
            // so AFK scouts never bind to Main's log file.
            _logTracker.ReserveLogsForAllInstances(all);

            var targets = all.Where(x =>
                x != null &&
                !x.IsDisconnected &&
                x.WindowHandle != IntPtr.Zero &&
                (x.IsAfkSaver || cfg.WatchMainToo)).ToList();

            if (targets.Count == 0) return;

            bool peekDue = cfg.AutoPeekEnabled && DateTime.UtcNow >= _nextAutoPeekUtc;
            bool peekedAny = false;
            string webhook = GetEffectiveWebhookUrl(cfg);

            foreach (var inst in targets)
            {
                if (!IsSessionActive(epoch, ct)) return;

                string prevPlaceId;
                var server = _logTracker.GetServerInfoForInstance(inst.ProcessId, inst.StartTimeUtc, out prevPlaceId, updateTrackedPlace: false);
                string placeId = (server != null && !string.IsNullOrEmpty(server.PlaceId)) ? server.PlaceId : inst.PlaceId;

                if (!string.IsNullOrEmpty(placeId))
                {
                    if (cfg.AlertOnMapChange && !string.IsNullOrEmpty(prevPlaceId) && !string.Equals(prevPlaceId, placeId, StringComparison.Ordinal))
                    {
                        string transKey = prevPlaceId + "->" + placeId;
                        bool shouldNotifyLocal = false;
                        bool shouldSendWebhook = false;
                        lock (_stateLock)
                        {
                            MapChangeRetryState retryState;
                            if (!_mapChangeRetries.TryGetValue(inst.ProcessId, out retryState) ||
                                !string.Equals(retryState.TransitionKey, transKey, StringComparison.Ordinal))
                            {
                                retryState = new MapChangeRetryState { TransitionKey = transKey, FailureCount = 0, NextRetryUtc = DateTime.MinValue };
                                _mapChangeRetries[inst.ProcessId] = retryState;
                                shouldNotifyLocal = true;
                                shouldSendWebhook = true;
                            }
                            else if (DateTime.UtcNow >= retryState.NextRetryUtc)
                            {
                                shouldSendWebhook = true;
                            }
                        }

                        if (shouldNotifyLocal)
                        {
                            bool isLib = string.Equals(placeId, RobloxServerInfo.CloverLibraryPlaceId, StringComparison.Ordinal);
                            string moveMsg = string.Format("{0} moved from Place {1} to {2}{3}.",
                                inst.Label, prevPlaceId, placeId, isLib ? " (Clover Library)" : "");
                            EmitLog(moveMsg);
                            if (_host != null)
                            {
                                _host.Log("WARN", moveMsg);
                                _host.ShowNotification("Clover — Map Change", moveMsg, true);
                            }
                        }

                        if (!string.IsNullOrEmpty(webhook))
                        {
                            if (shouldSendWebhook)
                            {
                                var mapServer = server ?? new RobloxServerInfo { PlaceId = placeId };
                                var mapRes = await _notifier.SendMapChangeAlertAsync(webhook, cfg.PingText, inst, prevPlaceId, mapServer, cfg.PrivateServerCode, ct).ConfigureAwait(false);
                                if (!IsSessionActive(epoch, ct)) return;

                                if (mapRes.Sent || mapRes.SkippedAsDuplicate || mapRes.IsPermanentFailure)
                                {
                                    _logTracker.CommitTrackedPlace(inst.ProcessId, placeId);
                                    lock (_stateLock) _mapChangeRetries.Remove(inst.ProcessId);
                                    if (!mapRes.Sent && !mapRes.SkippedAsDuplicate)
                                        EmitLog("Discord map-change error (stopped retrying): " + mapRes.Message);
                                }
                                else
                                {
                                    bool giveUp = false;
                                    lock (_stateLock)
                                    {
                                        MapChangeRetryState retryState;
                                        if (_mapChangeRetries.TryGetValue(inst.ProcessId, out retryState))
                                        {
                                            retryState.FailureCount++;
                                            retryState.NextRetryUtc = DateTime.UtcNow.AddSeconds(30);
                                            giveUp = retryState.FailureCount >= 3;
                                            if (giveUp) _mapChangeRetries.Remove(inst.ProcessId);
                                        }
                                    }
                                    if (giveUp) _logTracker.CommitTrackedPlace(inst.ProcessId, placeId);
                                    EmitLog("Discord map-change error: " + mapRes.Message);
                                }
                            }
                        }
                        else
                        {
                            _logTracker.CommitTrackedPlace(inst.ProcessId, placeId);
                            lock (_stateLock) _mapChangeRetries.Remove(inst.ProcessId);
                        }
                    }
                    else
                    {
                        _logTracker.CommitTrackedPlace(inst.ProcessId, placeId);
                        lock (_stateLock) _mapChangeRetries.Remove(inst.ProcessId);
                    }
                }

                // Skip OCR & Auto-Peek while a scout is sitting in Clover Library (AFK Lobby)
                if (string.Equals(placeId, RobloxServerInfo.CloverLibraryPlaceId, StringComparison.Ordinal))
                    continue;

                ChatCaptureResult cap = null;
                bool peekCompletedForPid = false;
                bool canPeekThis = peekDue && inst.IsAfkSaver && !inst.IsDocked && _host != null &&
                    !_host.IsUserPhysicallyActive(15000);
                if (canPeekThis)
                {
                    if (!IsSessionActive(epoch, ct)) return;
                    RawDualCrop rawCrop = null;
                    try
                    {
                        // Pass real minIdleMs=15000: RoMulti's BorrowWindowFocus preserves pre-borrow idle across
                        // synthetic SendInput, while immediately aborting if the user returned during an earlier scout.
                        bool borrowed = _host.TryBorrowInstanceFocus(inst.ProcessId, "Clover AutoPeek", 15000, canContinue =>
                        {
                            if (!IsSessionActive(epoch, ct)) return false;
                            rawCrop = WakeChatAndCaptureRaw(inst.WindowHandle, placeId, () => IsSessionActive(epoch, ct) && (canContinue == null || canContinue()));
                            return rawCrop != null && rawCrop.HasFrame;
                        });
                        if (!IsSessionActive(epoch, ct)) return;
                        if (borrowed && rawCrop != null && rawCrop.HasFrame)
                        {
                            cap = await ChatOcrEngine.RecognizeFromRawCropsAsync(rawCrop).ConfigureAwait(false);
                            if (!IsSessionActive(epoch, ct)) return;
                            if (cap != null && cap.Captured && !cap.LooksBlack)
                            {
                                peekedAny = true;
                                peekCompletedForPid = true;
                            }
                        }
                    }
                    finally
                    {
                        if (rawCrop != null) rawCrop.Dispose();
                    }
                }

                if (cap == null)
                {
                    if (!IsSessionActive(epoch, ct)) return;
                    bool pokeHover = cfg.BackgroundChatHover && !NativeMethods.IsIconic(inst.WindowHandle);
                    cap = await ChatOcrEngine.CaptureAndReadWindowAsync(inst.WindowHandle, pokeHover, placeId).ConfigureAwait(false);
                    if (!IsSessionActive(epoch, ct)) return;
                }

                if (!ShouldProcessCaptureForBaseline(cap))
                    continue;

                string jobId = server != null ? server.JobId : null;
                ChatOcrEngine.RowMemory memory;
                lock (_stateLock)
                {
                    if (!IsSessionActive(epoch, ct)) return;
                    if (!_rowMemory.TryGetValue(inst.ProcessId, out memory))
                        _rowMemory[inst.ProcessId] = memory = new ChatOcrEngine.RowMemory();
                }
                memory.Recover(cap, jobId, DateTime.UtcNow);
                List<string> timeline;
                var visible = EventCatalog.MatchAllOccurrences(cap.OcrLines, cfg, out timeline);
                bool initBase;
                int baseCount;
                bool waitForPeekBaseline = cfg.AutoPeekEnabled && inst.IsAfkSaver && !inst.IsDocked;
                var newEvents = _notifier.FilterNewOccurrencesForPid(
                    inst.ProcessId, jobId, timeline, visible,
                    waitForAutoPeekBaseline: waitForPeekBaseline,
                    initializedBaseline: out initBase,
                    baselineEventCount: out baseCount,
                    autoPeekAttempted: peekCompletedForPid,
                    autoPeekIntervalSeconds: cfg.AutoPeekIntervalSeconds);

                if (initBase)
                {
                    EmitLog(string.Format("Baseline initialized for {0} ({1} existing event(s) suppressed).", inst.Label, baseCount));
                    continue;
                }

                foreach (var ev in newEvents)
                {
                    if (!IsSessionActive(epoch, ct)) return;
                    if (ev.EffectiveLevel == EventAlertLevel.Ignore) continue;
                    if (!string.IsNullOrEmpty(jobId) &&
                        _notifier.IsDuplicateOnSameServerAndRecord(jobId, ev.DedupeKey, inst.ProcessId, recordIfNew: false))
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
                        byte[] img = cfg.AttachScreenshot
                            ? ChatOcrEngine.CropEventBoxFromCapture(cap, ev.SourceLineIndices)
                            : null;
                        var res = await _notifier.SendEventAlertAsync(
                            webhook, cfg.PingText, ev, inst, server, img,
                            skipTimeDedupe: true,
                            privateServerCode: cfg.PrivateServerCode,
                            cancellationToken: ct).ConfigureAwait(false);
                        if (!IsSessionActive(epoch, ct)) return;
                        if (res.Sent)
                        {
                            if (!string.IsNullOrEmpty(jobId))
                                _notifier.IsDuplicateOnSameServerAndRecord(jobId, ev.DedupeKey, inst.ProcessId, recordIfNew: true);
                        }
                        else if (!res.SkippedAsDuplicate)
                        {
                            EmitLog("Discord error: " + res.Message);
                        }
                    }
                    else if (!string.IsNullOrEmpty(jobId))
                    {
                        _notifier.IsDuplicateOnSameServerAndRecord(jobId, ev.DedupeKey, inst.ProcessId, recordIfNew: true);
                    }
                }
            }

            if (peekDue && IsSessionActive(epoch, ct))
            {
                _nextAutoPeekUtc = DateTime.UtcNow.AddSeconds(peekedAny ? cfg.AutoPeekIntervalSeconds : 20);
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
            try
            {
                ClickNeutralViewport(hwnd, canContinue);
                return crop;
            }
            catch
            {
                if (crop != null) crop.Dispose();
                throw;
            }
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

            int targetX = r.Left + (int)(w * 0.62);
            int targetY = r.Top + (int)(h * 0.46);
            MoveAbsolute(targetX, targetY);
            if (!SleepGuarded(15, canContinue)) return false;

            NativeMethods.POINT actual;
            if (!NativeMethods.GetCursorPos(out actual) ||
                Math.Abs(actual.X - targetX) > 2 || Math.Abs(actual.Y - targetY) > 2)
                return false;

            // Verify the point is not covered by an Always-On-Top window belonging to another app.
            IntPtr hitHwnd = NativeMethods.WindowFromPoint(actual);
            if (hitHwnd == IntPtr.Zero) return false;
            IntPtr hitRoot = NativeMethods.GetAncestor(hitHwnd, NativeMethods.GA_ROOT);
            if (hitRoot == IntPtr.Zero) hitRoot = hitHwnd;
            if (hitRoot != hwnd)
            {
                uint targetPid, hitPid;
                if (NativeMethods.GetWindowThreadProcessId(hwnd, out targetPid) == 0 ||
                    NativeMethods.GetWindowThreadProcessId(hitRoot, out hitPid) == 0 ||
                    targetPid != hitPid)
                    return false;
            }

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
            long rawX = ((2L * (x - vLeft) + 1) * 32768) / w;
            long rawY = ((2L * (y - vTop) + 1) * 32768) / h;
            nx = (int)Math.Max(0, Math.Min(65535, rawX));
            ny = (int)Math.Max(0, Math.Min(65535, rawY));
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
