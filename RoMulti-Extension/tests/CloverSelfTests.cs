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
            Run("CloverView saves every change at once, sets rule levels directly and filters the rules", TestCloverViewSavesAndFilters);
            Run("DiscordNotifier chrome line does not suppress 2nd spawn and server-hop re-arms baseline safely", TestChromeReplayAndServerHopBaseline);
            Run("DiscordNotifier readable player chat, Auto-Peek baseline gating, lowercase mentions, and 15s Retry-After cap", TestReadableChatAutoPeekAndRetry);
            Run("ChatOcrEngine MergePositionedLines absorbs split fragments and CropEventBox rejects mixed Top/Bottom sections", TestMergeFragmentsAndMixedCropSections);
            Run("RobloxLogTracker incremental stream tailing and multi-instance log reservation", TestIncrementalLogTailAndReservation);
            Run("EventCatalog tag-less 7 Stars, 3-line despawn, word-boundary off, null SameBroadcastText, and enum validation", TestCatalogAndConfigEdgeCases);
            Run("OCR audit cases", TestOcrAudit);
            return _failures == 0 ? 0 : 1;
        }

        private static ChatOcrEngine.PositionedOcrLine Row(string tag, string text)
        {
            return new ChatOcrEngine.PositionedOcrLine { CenterY = 30, MinX = 12, MaxX = 270, LineHeight = 12, Text = text, SourceTag = tag };
        }

        private static void TestOcrAudit()
        {
            var cfg = new CloverConfig();
            Func<string, string> id = text => string.Join(",", EventCatalog.MatchLines(new[] { text }, cfg).Select(e => e.Rule.Id));
            foreach (var tag in new[] { "vent", "Eent", "Evnt", "Evet", "Even" })
            {
                var prefix = "[" + tag + "] ";
                Assert(id(prefix + "Four stars glow in the sky.") == "star_4", "broken tag " + tag);
                Assert(id(prefix + "A silver comet passes over the valley.") == "", "unknown from broken tag");
                Assert(id(prefix + "Alice: Something feels off...") == "", "player from broken tag");
                Assert(id(prefix + "A blood wisp vanished.") == "", "despawn from broken tag");
            }
            Assert(id("[Event] A bleed wisp has appeared across the grasslands") == "blood_wisp", "bleed");
            Assert(id("[Event] Someb\u014ddy hl might not survive to") == "devil_rumors", "accent");
            Assert(EventCatalog.MatchLines(new[] { "[Event] The", "", "Bandit Lord has arrived." }, cfg).Count == 0, "gap");
            foreach (var body in new[] { "A wild wisp appears in the grasslands", "A slight wisp appears in the jungle",
                "The flood has appeared across the grasslands", "Something is off about the price of this item." })
            {
                Assert(id("[Event] " + body) == "unknown_event", body);
                Assert(id(body) == "", "tagless " + body);
            }
            var notifier = new DiscordNotifier();
            DateTime start = DateTime.UtcNow;
            Func<int, string[], int> alerts = (seconds, lines) => {
                List<string> timeline;
                bool baseline;
                int count;
                var matches = EventCatalog.MatchAllOccurrences(lines, cfg, out timeline);
                return notifier.FilterNewOccurrencesForPid(81, "job", timeline, matches, false,
                    out baseline, out count, start.AddSeconds(seconds)).Count;
            };
            var tip = new[] { "[Tips] You must have your grimoire", "equipped to cast spells." };
            var spawn = new[] { "[Event] A blood wisp has appeared across the grasslands." };
            Assert(alerts(0, tip) == 0 && alerts(3, spawn) == 1, "initial spawn");
            for (int t = 6; t <= 30; t += 3) alerts(t, tip);
            Assert(alerts(300, spawn.Concat(tip).ToArray()) == 1, "wrapped tip blocked respawn");
            Assert(alerts(303, spawn.Concat(tip).ToArray()) == 0, "duplicate visible spawn");
            Assert(id("[Event] A strnge scientist has arrived.") == "strange_scientist", "deleted vowel");
            Assert(id("[Evnt] [Tips] Something feels off...") == "", "embedded tip");
            Assert(id("Player: [Evnt] Something feels off...") == "", "player quoting event");
            Assert(id("(Event) The Banon Loco of the grau1and8 has now Into the dbfanoe.") == "", "garbled despawn");
            Assert(id("(Event) The Bandh Lota of the grasslands has") == "", "clipped auxiliary");
            var full = new List<ChatOcrEngine.PositionedOcrLine> { Row("p1", "[Event: Sornething feels off..") };
            ChatOcrEngine.MergePositionedLines(full, new List<ChatOcrEngine.PositionedOcrLine> {
                Row("p2", "[Event]"), Row("p2", "...ng feels off...") });
            Assert(id(full.Single().Text) == "devil_rift", "fragment duplicated rift");
            var ink = new int[749];
            for (int x = 650; x < 700; x++) ink[x] = 1;
            Assert(ChatOcrEngine.ColorWidth(ink) == 0, "HUD only");
            for (int x = 24; x < 365; x++) ink[x] = 1;
            Assert(ChatOcrEngine.ColorWidth(ink) == 396, "adaptive width");
            for (int x = 365; x < 740; x++) ink[x] = 1;
            Assert(ChatOcrEngine.ColorWidth(ink) == 749, "full width");
            for (int i = 0; i < 7; i++)
            {
                var memory = new ChatOcrEngine.RowMemory();
                var cap = new ChatCaptureResult();
                var now = DateTime.UtcNow;
                cap.LineBoxes.Add(new OcrLineBox { CropSection = "top", PreviewTopY = 100 });
                cap.OcrLines.Add("[Event] The air grows");
                memory.Recover(cap, "first", now);
                cap.OcrLines[0] = i == 3 ? "The sky grows heavy" : "The air grows heavy";
                if (i == 2) cap.LineBoxes[0].CropSection = "bot";
                if (i == 4) cap.OcrLines[0] += " and fades.";
                if (i == 5) cap.OcrLines[0] = "[Tips] The air grows heavy";
                memory.Recover(cap, i == 6 ? "second" : "first", now.AddSeconds(i == 1 ? 9 : 3));
                Assert(id(cap.OcrLines[0]) == (i == 0 ? "corrupted_night" : ""), "cross-frame " + i);
            }
            string wisp = "[Event] A blood wisp has appeared";
            var rows = new List<ChatOcrEngine.PositionedOcrLine> { Row("p1", "A blxxd wisp has appeared across the grasslands") };
            ChatOcrEngine.MergePositionedLines(rows, new List<ChatOcrEngine.PositionedOcrLine> { Row("p2", wisp) });
            Assert(id(rows.Single().Text) == "blood_wisp", "shorter named read");
            ChatOcrEngine.MergePositionedLines(rows, new List<ChatOcrEngine.PositionedOcrLine> {
                Row("p3", "[Event] A light wisp has appeared across the grasslands"), Row("p4", wisp) });
            Assert(id(rows.Single().Text) == "blood_wisp", "multiple votes");
            rows = new List<ChatOcrEngine.PositionedOcrLine> { Row("p1", "[Event] The Warlord of the Grasslands steps forward") };
            ChatOcrEngine.MergePositionedLines(rows, new List<ChatOcrEngine.PositionedOcrLine> { Row("p2", "[Event] Warlord vanished") });
            Assert(id(rows.Single().Text) == "", "despawn vote");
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

        private static void TestChromeReplayAndServerHopBaseline()
        {
            var notifier = new DiscordNotifier();
            var cfg = new CloverConfig();
            DateTime t0 = new DateTime(2026, 12, 13, 1, 0, 0, DateTimeKind.Utc);
            bool initBase;
            int baseCount;

            // Baseline with 1st Devil Rift + static bottom chat chrome
            List<string> tl1;
            var vis1 = EventCatalog.MatchAllOccurrences(new[]
            {
                "[Event] Something feels off...",
                "To chat click here or press '/' key"
            }, cfg, out tl1);
            var e1 = notifier.FilterNewOccurrencesForPid(700, "jobA", tl1, vis1, false, out initBase, out baseCount, t0);
            Assert(initBase && e1.Count == 0, "Expected initial baseline to suppress existing Devil Rift");

            // 5 consecutive scans of normal chat (Devil Rift scrolled off, chrome remains at bottom) -> lowers VisibleCount to 0
            List<string> tlChat;
            var visChat = EventCatalog.MatchAllOccurrences(new[]
            {
                "PlayerOne: trading grimoire",
                "To chat click here or press '/' key"
            }, cfg, out tlChat);
            for (int i = 1; i <= 5; i++)
            {
                notifier.FilterNewOccurrencesForPid(700, "jobA", tlChat, visChat, false, out initBase, out baseCount, t0.AddSeconds(10 * i));
            }

            // 2nd Devil Rift spawns 5 minutes later, physically ABOVE the persistent chat chrome
            List<string> tl2;
            var vis2 = EventCatalog.MatchAllOccurrences(new[]
            {
                "PlayerTwo: nice",
                "[Event] Something feels off...",
                "To chat click here or press '/' key"
            }, cfg, out tl2);
            var e2 = notifier.FilterNewOccurrencesForPid(700, "jobA", tl2, vis2, false, out initBase, out baseCount, t0.AddMinutes(5));
            Assert(!initBase && e2.Count == 1 && e2[0].Rule.Id == "devil_rift",
                "Expected 2nd Devil Rift above static chat chrome to emit, got " + e2.Count);

            // Server hop to jobB while Server A's old Devil Rift is still visible -> MUST re-arm baseline instead of false alert!
            var eHop = notifier.FilterNewOccurrencesForPid(700, "jobB", tl2, vis2, false, out initBase, out baseCount, t0.AddMinutes(6));
            Assert(initBase && eHop.Count == 0,
                "Expected server hop with still-rendered Server A chat to re-arm baseline without re-alerting");
        }

        private static void TestReadableChatAutoPeekAndRetry()
        {
            var notifier = new DiscordNotifier();
            DateTime t0 = new DateTime(2026, 12, 13, 2, 0, 0, DateTimeKind.Utc);
            bool initBase;
            int baseCount;

            // With waitForAutoPeekBaseline=true and NO peek completed yet, 80s of faded empty chat must NOT arm empty baseline
            notifier.FilterNewOccurrencesForPid(800, "job1", new List<string>(), new List<MatchedEvent>(), true, out initBase, out baseCount, t0, autoPeekAttempted: false);
            notifier.FilterNewOccurrencesForPid(800, "job1", new List<string>(), new List<MatchedEvent>(), true, out initBase, out baseCount, t0.AddSeconds(85), autoPeekAttempted: false);
            Assert(!initBase, "Expected Auto-Peek baseline NOT to arm empty at 85s before any peek ran");

            // Once an Auto-Peek actually runs and sees empty chat, baseline arms cleanly
            notifier.FilterNewOccurrencesForPid(800, "job1", new List<string>(), new List<MatchedEvent>(), true, out initBase, out baseCount, t0.AddSeconds(90), autoPeekAttempted: true);
            Assert(initBase && baseCount == 0, "Expected Auto-Peek baseline to arm once a peek succeeded");

            Assert(EventCatalog.IsReadableChatMessageLine("Alice: hello world"), "Expected player chat recognized as readable");
            Assert(EventCatalog.IsReadableChatMessageLine("[Raid] Boss raid starting!"), "Expected [Raid] recognized as readable");
            Assert(!EventCatalog.IsReadableChatMessageLine("To chat click here or press '/' key"), "Expected chrome rejected as non-readable");

            Assert(DiscordNotifier.NormalizePingText("@EVERYONE") == "@everyone", "Expected @EVERYONE lowercased");
            Assert(DiscordNotifier.NormalizePingText("@HERE") == "@here", "Expected @HERE lowercased");
            Assert(DiscordNotifier.ComputeRetryDelayMs(1, TimeSpan.FromSeconds(12)) == 12000, "Expected 12s Retry-After respected up to 15s cap");
            Assert(DiscordNotifier.ComputeRetryDelayMs(1, TimeSpan.FromSeconds(30)) == 15000, "Expected 30s Retry-After capped at 15s");
        }

        private static void TestMergeFragmentsAndMixedCropSections()
        {
            var target = new List<ChatOcrEngine.PositionedOcrLine>
            {
                new ChatOcrEngine.PositionedOcrLine { CenterY = 100, MinX = 10, MaxX = 65, LineHeight = 14, Text = "[Event]", SourceTag = "bot:p1" },
                new ChatOcrEngine.PositionedOcrLine { CenterY = 101, MinX = 72, MaxX = 240, LineHeight = 14, Text = "Something feels off...", SourceTag = "bot:p1" }
            };
            var incoming = new List<ChatOcrEngine.PositionedOcrLine>
            {
                new ChatOcrEngine.PositionedOcrLine { CenterY = 100, MinX = 10, MaxX = 242, LineHeight = 14, Text = "[Event] Something feels off...", SourceTag = "bot:p2" }
            };
            ChatOcrEngine.MergePositionedLines(target, incoming);
            Assert(target.Count == 1 && target[0].Text == "[Event] Something feels off...",
                "Expected full row from p2 to absorb both split fragments from p1, got count=" + target.Count);

            byte[] png;
            using (var bmp = new System.Drawing.Bitmap(200, 300, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                png = ms.ToArray();
            }
            var mixedCap = new ChatCaptureResult
            {
                Captured = true,
                RawCropPng = png,
                LineBoxes = new List<OcrLineBox>
                {
                    new OcrLineBox { PreviewMaxX = 150, PreviewTopY = 120, PreviewBottomY = 134, CropSection = "top" },
                    new OcrLineBox { PreviewMaxX = 150, PreviewTopY = 155, PreviewBottomY = 169, CropSection = "bot" }
                }
            };
            byte[] mixedRes = ChatOcrEngine.CropEventBoxFromCapture(mixedCap, new[] { 0, 1 });
            Assert(object.ReferenceEquals(mixedRes, png),
                "Expected mixed Top+Bottom CropSection indices (even <=160px apart) to fall back to RawCropPng");
        }

        private static void TestIncrementalLogTailAndReservation()
        {
            string logDir = Path.Combine(_workRoot, "inc-logs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(logDir);
            DateTime t0 = DateTime.UtcNow.AddSeconds(-20);
            string tsMain = t0.ToString("yyyyMMdd'T'HHmmss'Z'");
            string tsScout = t0.AddSeconds(2).ToString("yyyyMMdd'T'HHmmss'Z'");
            string mainLog = Path.Combine(logDir, "0.750_" + tsMain + "_Player_MAIN_last.log");
            string scoutLog = Path.Combine(logDir, "0.750_" + tsScout + "_Player_SCOUT_last.log");

            File.WriteAllText(mainLog, "! Joining game 'aaaa-1111' place 14891672511\r\n");
            File.WriteAllText(scoutLog, "! Joining game 'bbbb-2222' place 14839995292\r\n");

            var tracker = new RobloxLogTracker();
            string prev;
            var mainInfo = tracker.GetServerInfoForInstance(100, t0, out prev, updateTrackedPlace: true, logsDirOverride: logDir);
            var scoutInfo = tracker.GetServerInfoForInstance(200, t0.AddSeconds(2), out prev, updateTrackedPlace: true, logsDirOverride: logDir);
            Assert(mainInfo != null && mainInfo.PlaceId == "14891672511", "Expected Main bound to Main log");
            Assert(scoutInfo != null && scoutInfo.PlaceId == "14839995292", "Expected Scout bound to Scout log");

            // Append a teleport to Jungle in scoutLog -> incremental stream read detects it without stale metadata
            File.AppendAllText(scoutLog, "! Joining game 'cccc-3333' place 140627118796712\r\n");
            var scoutAfter = tracker.GetServerInfoForInstance(200, t0.AddSeconds(2), out prev, updateTrackedPlace: false, logsDirOverride: logDir);
            Assert(scoutAfter != null && scoutAfter.PlaceId == "140627118796712" && prev == "14839995292",
                "Expected incremental tail to detect map change to Jungle");
        }

        private static void TestCatalogAndConfigEdgeCases()
        {
            var cfg = new CloverConfig();

            // Tag-less 7 Stars starting with "As seven stars..."
            var star7 = EventCatalog.MatchLines(new[] { "As seven stars converge, the heavens themselves pause" }, cfg);
            Assert(star7.Count == 1 && star7[0].Rule.Id == "star_7", "Expected tag-less 7 Stars to match star_7");

            // 3-line wrapped despawn message on narrow AFK window must be suppressed
            var despawn3 = EventCatalog.MatchLines(new[]
            {
                "[Event] Khamsin, the Sand Sage,",
                "ruler of the burning dunes,",
                "has been defeated!"
            }, cfg);
            Assert(despawn3.Count == 0, "Expected 3-line wrapped despawn to be suppressed, got " + despawn3.Count);

            // Word-boundary check on short token "off": "offering" must NOT false-match devil_rift
            var notRift = EventCatalog.MatchLines(new[] { "[Event] Something special is offering rewards in the plaza." }, cfg);
            Assert(!notRift.Any(m => m.Rule.Id == "devil_rift"), "Expected 'offering' NOT to false-match devil_rift");

            // Null safety in SameBroadcastText
            Assert(!EventCatalog.SameBroadcastText(null, null), "Expected SameBroadcastText(null, null) == false");

            // Undefined numeric enum string in EventLevels must fall back to DefaultLevel
            var badEnumCfg = new CloverConfig();
            badEnumCfg.EventLevels["khamsin"] = "999";
            var khamsin = EventCatalog.Rules.First(r => r.Id == "khamsin");
            Assert(badEnumCfg.GetEffectiveLevel(khamsin) == khamsin.DefaultLevel,
                "Expected undefined numeric enum string '999' to fall back to rule DefaultLevel");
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
                    // Any change writes all controls back, so SelectComboValue + ParseComboSeconds round-trip runs
                    Click(Field<System.Windows.Controls.CheckBox>(view, "_mapChangeCheck"));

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

        private static T Field<T>(CloverView view, string name)
        {
            return (T)typeof(CloverView).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(view);
        }

        // Like a click of the user: changes the state and then raises Click.
        private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        {
            typeof(System.Windows.Controls.Primitives.ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(button, null);
        }

        private static void TestCloverViewSavesAndFilters()
        {
            Exception uiErr = null;
            var th = new System.Threading.Thread(() =>
            {
                try
                {
                    var dir = Path.Combine(_workRoot, "view-save-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "clover-config.json");
                    File.WriteAllText(file, "{\"ScanIntervalSeconds\":4,\"WatchMainToo\":false,\"PrivateServerCode\":\"abc\"}");
                    var ext = new CloverExtension();
                    ext.Initialize(new StubCloverHost(dir, new RoMulti.Extensions.ExtensionThemePalette { IsDark = true }));
                    DateTime before = File.GetLastWriteTimeUtc(file);
                    var view = (CloverView)ext.CreateView();
                    Assert(File.GetLastWriteTimeUtc(file) == before, "Opening the page must not write the settings");

                    Click(Field<System.Windows.Controls.CheckBox>(view, "_watchMainCheck"));
                    CloverConfig saved = CloverConfig.Load(file);
                    Assert(saved.WatchMainToo && saved.ScanIntervalSeconds == 4 && saved.PrivateServerCode == "abc", "A switch is saved at once and keeps the other settings");
                    Field<System.Windows.Controls.ComboBox>(view, "_scanIntervalCombo").SelectedItem = "8s";
                    Assert(CloverConfig.Load(file).ScanIntervalSeconds == 8, "A new interval is saved at once");

                    var filters = Field<List<System.Windows.Controls.RadioButton>>(view, "_filters");
                    var search = Field<System.Windows.Controls.TextBox>(view, "_ruleSearch");
                    var rows = (System.Collections.IDictionary)Field<object>(view, "_ruleRows");
                    Func<string, object, object> get = (name, row) => row.GetType().GetField(name).GetValue(row);
                    Func<int> shown = () => rows.Values.Cast<object>().Count(x => ((System.Windows.UIElement)get("Box", x)).Visibility == System.Windows.Visibility.Visible);
                    Assert(shown() == EventCatalog.Rules.Count, "All rules are shown at first");

                    object devil = rows["devil_rift"];
                    var choices = (Dictionary<EventAlertLevel, System.Windows.Controls.RadioButton>)get("Choices", devil);
                    Click(choices[EventAlertLevel.Ignore]);
                    EventRule rule = EventCatalog.Rules.First(x => x.Id == "devil_rift");
                    Assert(CloverConfig.Load(file).GetEffectiveLevel(rule) == EventAlertLevel.Ignore, "Off is one click away and saved");
                    Assert(choices.Values.Count(x => x.IsChecked == true) == 1 && choices[EventAlertLevel.Ignore].IsChecked == true, "Only the picked level is marked");
                    Click(choices[EventAlertLevel.Ping]);
                    Assert(CloverConfig.Load(file).GetEffectiveLevel(rule) == EventAlertLevel.Ping, "And back to Ping");

                    Click(filters[1]);
                    int pings = EventCatalog.Rules.Count(x => CloverConfig.Load(file).GetEffectiveLevel(x) == EventAlertLevel.Ping);
                    Assert(shown() == pings && (string)filters[1].Content == "Ping " + pings, "The Ping filter shows the rules that ping: " + shown() + " of " + pings);
                    search.Text = "devil";
                    Assert(shown() == 1, "Search works together with the filter, got " + shown());
                    search.Text = "no such event";
                    Assert(shown() == 0 && Field<System.Windows.Controls.TextBlock>(view, "_noRules").Visibility == System.Windows.Visibility.Visible, "An empty result says so");

                    ext.Dispose();
                    before = File.GetLastWriteTimeUtc(file);
                    Click(Field<System.Windows.Controls.CheckBox>(view, "_watchMainCheck"));
                    Assert(CloverConfig.Load(file).WatchMainToo, "A closed page no longer saves");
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
