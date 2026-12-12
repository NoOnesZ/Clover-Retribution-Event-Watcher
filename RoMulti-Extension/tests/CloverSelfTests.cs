using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CloverEventWatcher
{
    internal static class CloverSelfTests
    {
        private static int _failures;
        private static string _workRoot;

        public static int Main(string[] args)
        {
            _workRoot = args.Length > 0 ? args[0] : Path.GetTempPath();
            Run("CloverConfig save/load round-trip and legacy import", TestConfigRoundTripAndLegacyImport);
            Run("EventCatalog priority classification and wrapped lines", TestCatalogMatching);
            Run("EventCatalog suppresses despawn and defeat lines while keeping Leak", TestDespawnSuppression);
            Run("EventCatalog partial OCR and wrapped Guarded Rift / Devil Rumors stitching", TestWrappedStitchingAndPartials);
            Run("EventCatalog star broadcasts and tag-less Devil Rift after Tips", TestStarsAndTaglessAfterTips);
            Run("DiscordNotifier dedupe and NormalizePingText", TestDiscordDedupeAndPingNormalization);
            Run("ChatOcrEngine safe null-hwnd hover and RobloxServerInfo Clover Library id", TestOcrAndLogHelpers);
            Run("CloverExtension Dispose does not crash concurrent scan tick", TestDisposeDuringScanTick);
            Run("CloverExtension uses physical GetSystemMetrics bounds and respects canContinue on viewport click", TestPhysicalDpiBoundsAndCanContinue);
            Run("CloverExtension feeds empty OCR frames into baseline grace so first real event emits", TestEmptyFramesFeedBaselineGrace);
            Run("CloverView header and controls fit cleanly inside 622px pane at 980px MinWidth", TestCloverViewFits622pxPane);
            Run("CloverConfig preserves case-insensitive EventLevels across Load and isolates Clone", TestConfigCaseInsensitiveAndCloneIsolation);
            Run("DiscordNotifier ResetBaselines clears sent cache and BuildEventPayload supports multi-user/role mentions", TestDiscordNotifierHardening);
            Run("RobloxLogTracker parses join/disconnect lines and handles tracked place reset", TestRobloxLogTrackerParsingAndPlaces);
            Run("NormalizeVirtualScreenPoint clamps out-of-range coordinates and CropEventBox guards wide DualAuto span", TestCoordinateClampAndEventBoxCrop);
            Run("CloverView preserves non-preset scan intervals and detaches cleanly on Dispose", TestCloverViewCustomIntervalAndDetach);
            return _failures == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                _failures++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void TestConfigRoundTripAndLegacyImport()
        {
            string cfgPath = Path.Combine(_workRoot, "clover-cfg-" + Guid.NewGuid().ToString("N") + ".json");
            var cfg = new CloverConfig
            {
                WebhookUrl = "https://discord.com/api/webhooks/123/abc",
                UseSharedRoMultiWebhook = true,
                PingText = "<@9999>",
                PrivateServerCode = "srv-123",
                ScanIntervalSeconds = 4,
                AutoPeekEnabled = true,
                AutoPeekIntervalSeconds = 60
            };
            cfg.SetLevel("khamsin", EventAlertLevel.Ping);
            cfg.Save(cfgPath);

            var loaded = CloverConfig.Load(cfgPath);
            var khamsin = EventCatalog.Rules.First(r => r.Id == "khamsin");
            Assert(loaded.WebhookUrl == cfg.WebhookUrl &&
                loaded.UseSharedRoMultiWebhook &&
                loaded.PingText == "<@9999>" &&
                loaded.PrivateServerCode == "srv-123" &&
                loaded.ScanIntervalSeconds == 4 &&
                loaded.AutoPeekEnabled &&
                loaded.AutoPeekIntervalSeconds == 60 &&
                loaded.GetEffectiveLevel(khamsin) == EventAlertLevel.Ping,
                "Config round-trip mismatch");

            string legacyPath = Path.Combine(_workRoot, "legacy-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(legacyPath, "{\"WebhookUrl\":\"https://discord.com/api/webhooks/9/z\",\"PingText\":\"<@1234>\",\"PrivateServerCode\":\"legacy99\",\"ScanIntervalSeconds\":3,\"AttachScreenshot\":true,\"AlertOnMapChange\":true,\"BackgroundChatHover\":true,\"WakeChatOnAntiAfk\":true,\"WatchMainToo\":false,\"AutoPeekEnabled\":false,\"AutoPeekIntervalSeconds\":60,\"AntiAfkEnabled\":true,\"EventLevels\":{\"khamsin\":\"Ping\"}}");
            var imported = CloverConfig.ImportFromLegacyFile(legacyPath);
            Assert(imported != null && imported.WebhookUrl == "https://discord.com/api/webhooks/9/z" &&
                imported.PrivateServerCode == "legacy99" &&
                !imported.UseSharedRoMultiWebhook &&
                imported.GetEffectiveLevel(khamsin) == EventAlertLevel.Ping,
                "Legacy config import mismatch");
        }

        private static void TestCatalogMatching()
        {
            var cfg = new CloverConfig();
            var matched = EventCatalog.MatchLines(new[]
            {
                "Something feels off...",
                "A strange energy feel toward kingdom",
                "[Event] The sands shift; Khamsin, the Sand Sage, emerges from the dunes.",
                "[Event] Mana fluttering can be heard across the grasslands",
                "[Event] A brand new eclipse descends upon the clover realm!"
            }, cfg);

            Assert(matched.Any(m => m.Rule.Id == "devil_rift" && m.EffectiveLevel == EventAlertLevel.Ping), "Expected devil_rift Ping");
            Assert(matched.Any(m => m.Rule.Id == "spirit_rift" && m.EffectiveLevel == EventAlertLevel.Ping), "Expected spirit_rift Ping");
            Assert(matched.Any(m => m.Rule.Id == "khamsin" && m.EffectiveLevel == EventAlertLevel.Normal), "Expected khamsin Normal");
            Assert(matched.Any(m => m.Rule.Id == "mana_wisp" && m.EffectiveLevel == EventAlertLevel.Ignore), "Expected mana_wisp Ignore");
            Assert(matched.Any(m => m.Rule.Id == "unknown_event" && m.EffectiveLevel == EventAlertLevel.Normal), "Expected unknown_event Catch-All");

            var wrapped = EventCatalog.MatchLines(new[]
            {
                "Something feels",
                "off...",
                "A mysterious energy",
                "flows toward the kingdom"
            }, cfg);
            Assert(wrapped.Any(m => m.Rule.Id == "devil_rift") && wrapped.Any(m => m.Rule.Id == "spirit_rift"),
                "Expected wrapped 2-line devil_rift & spirit_rift to match");
        }

        private static void TestDespawnSuppression()
        {
            var cfg = new CloverConfig();
            var despawnMatches = EventCatalog.MatchLines(new[]
            {
                "[Event] The Bandit Lord vanishes, leaving only whispers",
                "[Event] The Warlord retreats, vowing revenge on the winds of the plains.",
                "[Event] Khamsin, the Sand Sage, has been defeated!",
                "[Event] The Devil Rift closes.",
                "[Event] The Primal Werewolf col1apses."
            }, cfg);
            Assert(despawnMatches.Count == 0, "Expected 0 despawn matches, got " + despawnMatches.Count);

            var leak = EventCatalog.MatchLines(new[] { "[Leak] Something is leaking in the grasslands..." }, cfg);
            Assert(leak.Count == 1 && leak[0].Rule.Id == "leak_event", "Expected leak_event to survive despawn filter");
        }

        private static void TestWrappedStitchingAndPartials()
        {
            var cfg = new CloverConfig();
            var partial = EventCatalog.MatchLines(new[]
            {
                "[Event] Whispers rise; Oneofth Band• Lord emerg",
                "[Event] A warrior arrives with a fierce challenge in his eyes.",
                "[Event]uana fluttering can be heard throughthe"
            }, cfg);
            Assert(partial.Count(m => m.Rule.Id == "terra") == 1 &&
                partial.Count(m => m.Rule.Id == "warlord") == 1 &&
                partial.Count(m => m.Rule.Id == "mana_wisp") == 1 &&
                !partial.Any(m => m.Rule.Id == "unknown_event"),
                "Expected partial OCR lines to match cleanly without unknown_event");

            var stitched = EventCatalog.MatchLines(new[]
            {
                "[Event] The Bandit Lord vanishes, leaving only whispers",
                "in his wake.",
                "[Tips] Some spells have hidden requirements",
                "before you can learn them.",
                "[Event] Somebody has seen something they might not",
                "survive to tell, word has it they're in the Desert Village...",
                "[Event] A rift shrouded in sinister mana tears open - the",
                "Shadowhand stands watch, guarding what lies beyond."
            }, cfg);
            Assert(stitched.Count == 2 &&
                stitched.Count(m => m.Rule.Id == "guarded_rift") == 1 &&
                stitched.Count(m => m.Rule.Id == "devil_rumors") == 1,
                "Expected exact 1x guarded_rift + 1x devil_rumors");
        }

        private static void TestStarsAndTaglessAfterTips()
        {
            var cfg = new CloverConfig();
            var stars = EventCatalog.MatchLines(new[] { "[Event] Four stars illuminate the sky..." }, cfg);
            Assert(stars.Count == 1 && stars[0].Rule.Id == "star_4", "Expected star_4 match");

            var tipsThenRift = EventCatalog.MatchAllOccurrences(new[]
            {
                "[Tips] Find the boot icon to utilize fast travel.",
                "Something feels off...",
                "[Tips] Some spells have hidden",
                "Something feels off..."
            }, cfg);
            Assert(tipsThenRift.Count(m => m.Rule.Id == "devil_rift") == 2, "Expected 2x tagless devil_rift after Tips");
        }

        private static void TestDiscordDedupeAndPingNormalization()
        {
            var notifier = new DiscordNotifier();
            Assert(!notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: true), "Expected first event not dup");
            Assert(notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: true), "Expected second event dup");
            Assert(!notifier.IsDuplicateAndRecord(9999, "devil_rift", recordIfNew: true), "Expected other PID not dup");
            Assert(DiscordNotifier.NormalizePingText("@541205463254171649") == "<@541205463254171649>", "Expected @id normalized");
            Assert(DiscordNotifier.NormalizePingText("@everyone") == "@everyone", "Expected @everyone preserved");
        }

        private static void TestOcrAndLogHelpers()
        {
            ChatOcrEngine.PokeChatHoverBackground(IntPtr.Zero);
            Assert(RobloxServerInfo.CloverLibraryPlaceId == "14891672511", "Expected Clover Library PlaceId");
        }

        private static void TestDisposeDuringScanTick()
        {
            var ext = new CloverExtension();
            ext.Dispose();
            // Invoking scan tick synchronously after Dispose must never throw ObjectDisposedException
            ext.RunScanTickSafeForTest();
        }

        private static void TestPhysicalDpiBoundsAndCanContinue()
        {
            int vl, vt, vw, vh;
            CloverExtension.GetPhysicalVirtualScreenBounds(out vl, out vt, out vw, out vh);
            Assert(vw >= 640 && vh >= 480, "Expected physical virtual screen bounds >= 640x480");
            int nx, ny;
            CloverExtension.NormalizeVirtualScreenPoint(960, 540, 0, 0, 1920, 1080, out nx, out ny);
            Assert(nx > 32000 && nx < 33500 && ny > 32000 && ny < 33500, "Expected midpoint normalized near 32768");
            Assert(!CloverExtension.ClickNeutralViewport(new IntPtr(1), () => false),
                "Expected ClickNeutralViewport to abort when canContinue is false");
        }

        private static void TestEmptyFramesFeedBaselineGrace()
        {
            var emptyCap = new ChatCaptureResult { Captured = true, LooksBlack = false, OcrLines = new List<string>() };
            Assert(CloverExtension.ShouldProcessCaptureForBaseline(emptyCap),
                "Expected non-black empty capture to feed FilterNewOccurrencesForPid baseline grace");
            var blackCap = new ChatCaptureResult { Captured = true, LooksBlack = true, OcrLines = new List<string>() };
            Assert(!CloverExtension.ShouldProcessCaptureForBaseline(blackCap),
                "Expected black capture to be skipped");

            var notifier = new DiscordNotifier();
            var cfg = new CloverConfig();
            DateTime t0 = new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);
            bool initBase;
            int baseCount;
            notifier.FilterNewOccurrencesForPid(500, "job1", new List<string>(), new List<MatchedEvent>(), false, out initBase, out baseCount, t0);
            notifier.FilterNewOccurrencesForPid(500, "job1", new List<string>(), new List<MatchedEvent>(), false, out initBase, out baseCount, t0.AddSeconds(20));
            Assert(initBase && baseCount == 0, "Expected empty-chat grace to initialize empty baseline after 20s");

            List<string> tl;
            var vis = EventCatalog.MatchAllOccurrences(new[] { "Something feels off..." }, cfg, out tl);
            var emitted = notifier.FilterNewOccurrencesForPid(500, "job1", tl, vis, false, out initBase, out baseCount, t0.AddSeconds(25));
            Assert(!initBase && emitted.Count == 1 && emitted[0].Rule.Id == "devil_rift",
                "Expected first real devil_rift after empty grace to emit, got " + emitted.Count);
        }

        private static void TestCloverViewFits622pxPane()
        {
            Exception uiErr = null;
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    var palette = new RoMulti.Extensions.ExtensionThemePalette
                    {
                        IsDark = true,
                        BgCanvas = System.Windows.Media.Brushes.Black,
                        BgSurface = System.Windows.Media.Brushes.Black,
                        BgElevated = System.Windows.Media.Brushes.Black,
                        BgHover = System.Windows.Media.Brushes.Gray,
                        BorderSubtle = System.Windows.Media.Brushes.Gray,
                        TextPrimary = System.Windows.Media.Brushes.White,
                        TextSecondary = System.Windows.Media.Brushes.LightGray,
                        AccentBlue = System.Windows.Media.Brushes.DodgerBlue,
                        AccentBlueBg = System.Windows.Media.Brushes.Navy,
                        TealAccent = System.Windows.Media.Brushes.Teal,
                        TealBg = System.Windows.Media.Brushes.DarkSlateGray,
                        StatusGreen = System.Windows.Media.Brushes.LimeGreen,
                        StatusGreenBg = System.Windows.Media.Brushes.DarkGreen,
                        StatusAmber = System.Windows.Media.Brushes.Gold,
                        StatusAmberBg = System.Windows.Media.Brushes.DarkGoldenrod,
                        StatusRed = System.Windows.Media.Brushes.Red,
                        StatusRedBg = System.Windows.Media.Brushes.DarkRed
                    };
                    var host = new StubCloverHost(Path.Combine(_workRoot, "view-test"), palette);
                    var ext = new CloverExtension();
                    ext.Initialize(host);
                    var view = (System.Windows.Controls.UserControl)ext.CreateView();
                    var rootGrid = (System.Windows.Controls.Grid)view.Content;
                    var header = rootGrid.Children[0];
                    header.Measure(new System.Windows.Size(622, 200));
                    if (header.DesiredSize.Width > 622.5)
                        throw new InvalidOperationException("CloverView header desired width " + header.DesiredSize.Width + " exceeds 622px");
                    ext.Dispose();
                }
                catch (Exception ex) { uiErr = ex; }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.Start();
            th.Join();
            if (uiErr != null) throw uiErr;
        }

        private static void TestConfigCaseInsensitiveAndCloneIsolation()
        {
            string path = Path.Combine(_workRoot, "case-cfg-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, "{\"ScanIntervalSeconds\":4,\"EventLevels\":{\"KHAMSIN\":\"Ping\"}}");
            var loaded = CloverConfig.Load(path);
            var khamsin = EventCatalog.Rules.First(r => r.Id == "khamsin");
            Assert(loaded.GetEffectiveLevel(khamsin) == EventAlertLevel.Ping,
                "Expected case-insensitive EventLevels lookup after Load");

            var copy = loaded.Clone();
            copy.SetLevel("khamsin", EventAlertLevel.Ignore);
            Assert(loaded.GetEffectiveLevel(khamsin) == EventAlertLevel.Ping,
                "Expected Clone() to isolate EventLevels dictionary");
            Assert(copy.GetEffectiveLevel(khamsin) == EventAlertLevel.Ignore,
                "Expected cloned EventLevels update to stick on copy");
        }

        private static void TestDiscordNotifierHardening()
        {
            var notifier = new DiscordNotifier();
            Assert(!notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: false), "Expected unrecorded key not dup");
            Assert(!notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: true), "Expected first record not dup");
            Assert(notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: false), "Expected recorded key dup");
            notifier.ResetBaselines();
            Assert(!notifier.IsDuplicateAndRecord(4252, "devil_rift", recordIfNew: false),
                "Expected ResetBaselines() to clear _sentRecently");

            var cfg = new CloverConfig();
            var matched = EventCatalog.MatchLines(new[] { "Something feels off..." }, cfg).First();
            var inst = new RoMulti.Extensions.ExtensionInstanceSnapshot { ProcessId = 777, Label = "Scout #1" };
            var payload = DiscordNotifier.BuildEventPayload(
                "<@12345678901234567> <@98765432109876543> <@&11112222333344445>",
                matched, inst, null, attachImage: false, privateServerCode: "ps1");

            Assert(string.Equals(payload["username"] as string, "Clover Event Watcher", StringComparison.Ordinal),
                "Expected Clover Event Watcher branding");
            var allowed = (Dictionary<string, object>)payload["allowed_mentions"];
            var users = (string[])allowed["users"];
            var roles = (string[])allowed["roles"];
            Assert(users.Length == 2 && users.Contains("12345678901234567") && users.Contains("98765432109876543"),
                "Expected both user mentions in allowed_mentions.users");
            Assert(roles.Length == 1 && roles[0] == "11112222333344445",
                "Expected role mention in allowed_mentions.roles");
            var embeds = (Dictionary<string, object>[])payload["embeds"];
            var footer = (Dictionary<string, object>)embeds[0]["footer"];
            Assert(((string)footer["text"]).IndexOf("Clover Event Watcher", StringComparison.Ordinal) >= 0,
                "Expected Clover Event Watcher in embed footer");
        }

        private static void TestRobloxLogTrackerParsingAndPlaces()
        {
            string logPath = Path.Combine(_workRoot, "roblox-test-" + Guid.NewGuid().ToString("N") + ".log");
            File.WriteAllText(logPath,
                "2026-12-13T01:00:00Z [FLog::Output] ! Joining game '11111111-2222-3333-4444-555555555555' place 14839995292 at 127.0.0.1\r\n");

            var info = RobloxLogTracker.ParseLatestServerFromLog(logPath);
            Assert(info != null && info.HasServer && info.PlaceId == "14839995292" &&
                info.JobId == "11111111-2222-3333-4444-555555555555" &&
                info.DirectJoinUri.Contains("14839995292"),
                "Expected parsed PlaceId, JobId, and DirectJoinUri");

            File.AppendAllText(logPath, "2026-12-13T01:05:00Z [FLog::Network] Connection lost\r\n");
            var disconnected = RobloxLogTracker.ParseLatestServerFromLog(logPath);
            Assert(disconnected != null && disconnected.IsDisconnected && !disconnected.HasServer,
                "Expected Connection lost to mark IsDisconnected=true");

            var tracker = new RobloxLogTracker();
            tracker.CommitTrackedPlace(42, "14839995292");
            tracker.ResetTrackedPlaces();
        }

        private static void TestCoordinateClampAndEventBoxCrop()
        {
            int nx, ny;
            CloverExtension.NormalizeVirtualScreenPoint(-500, -200, 0, 0, 1920, 1080, out nx, out ny);
            Assert(nx == 0 && ny == 0, "Expected negative out-of-range coords clamped to 0");
            CloverExtension.NormalizeVirtualScreenPoint(9999, 9999, 0, 0, 1920, 1080, out nx, out ny);
            Assert(nx == 65535 && ny == 65535, "Expected oversized coords clamped to 65535");

            byte[] png;
            using (var bmp = new System.Drawing.Bitmap(200, 400, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                png = ms.ToArray();
            }

            var cap = new ChatCaptureResult
            {
                Captured = true,
                RawCropPng = png,
                LineBoxes = new List<OcrLineBox>
                {
                    new OcrLineBox { PreviewMaxX = 160, PreviewTopY = 10, PreviewBottomY = 24 },
                    new OcrLineBox { PreviewMaxX = 160, PreviewTopY = 300, PreviewBottomY = 314 }
                }
            };

            byte[] wideSpan = ChatOcrEngine.CropEventBoxFromCapture(cap, new[] { 0, 1 });
            Assert(object.ReferenceEquals(wideSpan, png),
                "Expected >160px DualAuto multi-line span to fall back to RawCropPng");

            byte[] tightCrop = ChatOcrEngine.CropEventBoxFromCapture(cap, new[] { 0 });
            Assert(tightCrop != null && tightCrop.Length > 0 && !object.ReferenceEquals(tightCrop, png),
                "Expected single tight line box to produce a cropped PNG");
        }

        private static void TestCloverViewCustomIntervalAndDetach()
        {
            Exception uiErr = null;
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    var dir = Path.Combine(_workRoot, "view-interval-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "clover-config.json"),
                        "{\"ScanIntervalSeconds\":4,\"AutoPeekIntervalSeconds\":50}");

                    var palette = new RoMulti.Extensions.ExtensionThemePalette
                    {
                        IsDark = true,
                        BgCanvas = System.Windows.Media.Brushes.Black,
                        BgSurface = System.Windows.Media.Brushes.Black,
                        BgElevated = System.Windows.Media.Brushes.Black,
                        BgHover = System.Windows.Media.Brushes.Gray,
                        BorderSubtle = System.Windows.Media.Brushes.Gray,
                        TextPrimary = System.Windows.Media.Brushes.White,
                        TextSecondary = System.Windows.Media.Brushes.LightGray,
                        AccentBlue = System.Windows.Media.Brushes.DodgerBlue,
                        AccentBlueBg = System.Windows.Media.Brushes.Navy,
                        TealAccent = System.Windows.Media.Brushes.Teal,
                        TealBg = System.Windows.Media.Brushes.DarkSlateGray,
                        StatusGreen = System.Windows.Media.Brushes.LimeGreen,
                        StatusGreenBg = System.Windows.Media.Brushes.DarkGreen,
                        StatusAmber = System.Windows.Media.Brushes.Gold,
                        StatusAmberBg = System.Windows.Media.Brushes.DarkGoldenrod,
                        StatusRed = System.Windows.Media.Brushes.Red,
                        StatusRedBg = System.Windows.Media.Brushes.DarkRed
                    };
                    var host = new StubCloverHost(dir, palette);
                    var ext = new CloverExtension();
                    ext.Initialize(host);
                    var view = (CloverView)ext.CreateView();
                    // Trigger "Save Config" button so SelectComboValue + ParseComboSeconds round-trip runs
                    var rootGrid = (System.Windows.Controls.Grid)view.Content;
                    var header = (System.Windows.Controls.StackPanel)rootGrid.Children[0];
                    var actionRow = (System.Windows.Controls.WrapPanel)header.Children[1];
                    var saveBtn = (System.Windows.Controls.Button)actionRow.Children[1];
                    saveBtn.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                    var persisted = CloverConfig.Load(Path.Combine(dir, "clover-config.json"));
                    Assert(persisted.ScanIntervalSeconds == 4 && persisted.AutoPeekIntervalSeconds == 50,
                        "Expected custom intervals 4s / 50s preserved across Save Config, got " +
                        persisted.ScanIntervalSeconds + "s / " + persisted.AutoPeekIntervalSeconds + "s");
                    ext.Dispose();
                    // Dispose again must be idempotent and Detach must prevent post-dispose UI crashes
                    ext.Dispose();
                    view.Detach();
                }
                catch (Exception ex) { uiErr = ex; }
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.Start();
            th.Join();
            if (uiErr != null) throw uiErr;
        }

        private sealed class StubCloverHost : RoMulti.Extensions.IRoMultiHost
        {
            private readonly RoMulti.Extensions.ExtensionThemePalette _p;
            public StubCloverHost(string dir, RoMulti.Extensions.ExtensionThemePalette p) { ExtensionDataDir = dir; _p = p; }
            public int ApiVersion { get { return 1; } }
            public string HostVersion { get { return "1.5.0"; } }
            public string ExtensionDataDir { get; private set; }
            public RoMulti.Extensions.ExtensionThemePalette CurrentTheme { get { return _p; } }
            public IReadOnlyList<RoMulti.Extensions.ExtensionInstanceSnapshot> GetInstances() { return new List<RoMulti.Extensions.ExtensionInstanceSnapshot>().AsReadOnly(); }
            public bool TryAcquireFocusLock(string o, string r, out IDisposable l) { l = null; return false; }
            public bool TryBorrowInstanceFocus(int p, string r, int m, Func<Func<bool>, bool> f) { return false; }
            public bool IsUserPhysicallyActive(int m) { return false; }
            public bool FocusInstanceWindow(int p) { return false; }
            public string GetSharedDiscordWebhookUrl() { return ""; }
            public void Log(string l, string m) { }
            public void ShowNotification(string t, string m, bool w) { }
            public event Action<IReadOnlyList<RoMulti.Extensions.ExtensionInstanceSnapshot>> InstancesUpdated { add { } remove { } }
            public event Action<RoMulti.Extensions.ExtensionThemePalette> ThemeChanged { add { } remove { } }
            public event Action<int, Func<bool>> AntiAfkInstanceFocused { add { } remove { } }
        }
    }
}
