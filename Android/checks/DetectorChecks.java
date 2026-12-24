package id.romulti.clover;

import java.util.Arrays;
import java.util.Collections;
import java.util.List;

public final class DetectorChecks {
    private static EventMatcher.Frame scan(String... lines) {
        return EventMatcher.scan(Arrays.asList(lines), false);
    }

    private static void expectIds(EventMatcher.Frame frame, String... ids) {
        List<EventMatcher.Detection> detections = frame.events;
        if (detections.size() != ids.length)
            throw new AssertionError("Unexpected match count: " + detections.size());
        for (int i = 0; i < ids.length; i++) {
            if (!detections.get(i).rule.id.equals(ids[i]))
                throw new AssertionError("Expected " + ids[i] + ", got " + detections.get(i).rule.id);
        }
    }

    public static void main(String[] args) {
        expectIds(scan("[Tips] Some spells have hidden requirements", "Something feels", "off...",
            "A strange energy feels toward the kingdom"), "devil_rift", "spirit_rift");
        expectIds(scan("Event] A rift shrouded in sinister mana tears open - the",
            "Shadowhand stands watch, guarding what lies beyond."), "guarded_rift");
        expectIds(scan("[Event] The Bandit Lord vanishes, leaving only whispers", "in his wake.",
            "[Event] Khamsin has been defeated!", "[Event] The Devil Rift closes.", "Player123: Something feels off..."));
        expectIds(scan("[Event] Mana fluttering can be heard across the grasslands"));
        expectIds(EventMatcher.scan(Collections.singletonList("[Event] A warrior arrives with a fierce challenge in his eyes."),
            true), "warlord");
        expectIds(scan("[Event] A brand new eclipse descends upon the clover realm."), "unknown_event");

        EventHistory session = new EventHistory();
        EventMatcher.Frame oldChat = scan("[Event] The sands shift, Khamsin emerges from the dunes.");
        if (!session.observe(oldChat, 0).isEmpty() || !session.observe(oldChat, 3000).isEmpty()
                || !session.observe(scan(), 6000).isEmpty() || !session.observe(oldChat, 9000).isEmpty()) {
            throw new AssertionError("Baseline or temporarily faded chat emitted an old event.");
        }
        EventMatcher.Frame fresh = scan("[Event] The sands shift, Khamsin emerges from the dunes.", "Something feels off...");
        List<EventMatcher.Detection> alerts = session.observe(fresh, 12000);
        if (alerts.size() != 1 || !alerts.get(0).rule.id.equals("devil_rift")
                || !session.observe(fresh, 15000).isEmpty()) {
            throw new AssertionError("A new rift should alert once.");
        }

        verifyOcrTextCore();
        // An hour of empty chat with healthy frames should never reset capture.
        for (long t = 3000; t <= 3600000; t += 3000) {
            if (OcrTextCore.needsRecovery(t, t - 100, false, 0, 0)
                    || OcrTextCore.needsRecovery(t, t - 100, true, t - 2000, 0))
                throw new AssertionError("healthy stream reset");
        }
        if (!OcrTextCore.needsRecovery(60000, 30000, false, 0, 0)
                || !OcrTextCore.needsRecovery(60000, 59999, true, 20000, 0)
                || OcrTextCore.needsRecovery(60000, 10000, true, 10000, 50000))
            throw new AssertionError("stalled capture recovery or cooldown");
        if (OcrTextCore.passScale(4, true) != 2 || OcrTextCore.passScale(4, false) != 4
                || OcrTextCore.passScale(1, true) != 1)
            throw new AssertionError("memory pressure scaling");
        verifyCompetingReads();
        verifyAuditCases();
        verifyAutomationAndTeleportPopup();
        System.out.println("Android detector checks passed.");
    }

    private static OcrTextCore.PositionedLine row(String pass, String text) {
        return new OcrTextCore.PositionedLine(30, 12, 270, 12, text, pass);
    }

    private static void verifyAuditCases() {
        for (String tag : Arrays.asList("vent", "Eent", "Evnt", "Evet", "Even")) {
            expectIds(scan("[" + tag + "] Four stars glow in the sky."), "star_4");
            expectIds(scan("[" + tag + "] A silver comet passes over the valley."));
            expectIds(scan("[" + tag + "] Alice: Something feels off..."));
            expectIds(scan("[" + tag + "] A blood wisp vanished."));
        }
        expectIds(scan("[Event] A", "blood", "wisp has appeared across the grasslands"), "blood_wisp");
        expectIds(EventMatcher.scan(Arrays.asList("[Event] The Bandit Lord", "of the grasslands has now",
            "vanished into the distance."), true));
        expectIds(scan("[Event] A", "", "blood", "wisp has appeared"));
        for (String body : Arrays.asList("A wild wisp appears in the grasslands", "A slight wisp appears in the jungle",
                "The flood has appeared across the grasslands", "Something is off about the price of this item.")) {
            expectIds(scan("[Event] " + body), "unknown_event");
            expectIds(scan(body));
        }
        expectIds(scan("[Event] The Banon Loco of the grau1and8 has now Into the dbfanoe."));
        expectIds(scan("[Event] The Bandh Lota of the grasslands has"));
        List<OcrTextCore.PositionedLine> split = Arrays.asList(
            new OcrTextCore.PositionedLine(30, 12, 65, 12, "[Event]", "top:p1"),
            new OcrTextCore.PositionedLine(30, 66, 222, 12, "Something feels off...", "top:p1"));
        List<OcrTextCore.PositionedLine> whole = Collections.singletonList(row("top:p2", "[Event] Something feels off..."));
        for (boolean reverse : new boolean[]{true, false}) {
            List<OcrTextCore.PositionedLine> merged = OcrTextCore.mergePasses(reverse ? whole : split, reverse ? split : whole);
            if (merged.size() != 1) throw new AssertionError("split row duplicated");
            expectIds(scan(merged.get(0).text), "devil_rift");
        }
        expectIds(scan("[Evnt] [Tips] Something feels off..."));
        expectIds(scan("[Event] A strnge scientist has arrived."), "strange_scientist");
        expectIds(scan("Player: [Evnt] Something feels off..."));
        List<OcrTextCore.PositionedLine> hud = Arrays.asList(row("bot:p1", "Inventory"),
            row("bot:p1", "HP 190"), row("bot:p1", "Unlock chat"), row("top:p3", "[Event] Something feels off..."));
        if (!Boolean.TRUE.equals(OcrTextCore.preferredBand(hud, false))
                || OcrTextCore.preferredBand(hud.subList(0, 3), null) != null)
            throw new AssertionError("HUD outvoted chat");
        int[] mask = new int[749 * 280];
        Arrays.fill(mask, 0xffffffff);
        Arrays.fill(mask, 650, 700, 0xff000000);
        if (OcrTextCore.colorWidth(mask, 749, 280) != 0) throw new AssertionError("HUD-only accent");
        Arrays.fill(mask, 24, 365, 0xff000000);
        int width = OcrTextCore.colorWidth(mask, 749, 280);
        if (width < 365 || width >= 650 || OcrTextCore.colorScale(width, 280) != 4)
            throw new AssertionError("adaptive color scale");
        Arrays.fill(mask, 365, 740, 0xff000000);
        if (OcrTextCore.colorWidth(mask, 749, 280) != 749) throw new AssertionError("long row clipped");
        for (int i = 0; i < 6; i++) {
            OcrTextCore.RowMemory memory = new OcrTextCore.RowMemory();
            memory.recover(Collections.singletonList(row("top:p1", "[Event] The air grows")), 1000);
            String body = i == 3 ? "The sky grows heavy" : "The air grows heavy";
            if (i == 4) body += " and fades.";
            if (i == 5) body = "[Tips] " + body;
            List<OcrTextCore.PositionedLine> recovered = memory.recover(
                Collections.singletonList(row(i == 2 ? "bot:p1" : "top:p2", body)), i == 1 ? 10000 : 4000);
            expectIds(scan(recovered.get(0).text), i == 0 ? new String[]{"corrupted_night"} : new String[0]);
            expectIds(scan(memory.recover(Collections.singletonList(row("top:p2", "The air grows heavy")), 12000).get(0).text));
        }
        String wisp = "[Event] A blood wisp has appeared";
        List<OcrTextCore.PositionedLine> votes = Collections.singletonList(row("top:p1",
            "A blxxd wisp has appeared across the grasslands"));
        votes = OcrTextCore.mergePasses(votes, Collections.singletonList(row("top:p2", wisp)));
        expectIds(scan(votes.get(0).text), "blood_wisp");
        votes = OcrTextCore.mergePasses(votes, Collections.singletonList(row("top:p3",
            "[Event] A light wisp has appeared across the grasslands")));
        votes = OcrTextCore.mergePasses(votes, Collections.singletonList(row("top:p4", wisp)));
        expectIds(scan(votes.get(0).text), "blood_wisp");
        votes = OcrTextCore.mergePasses(Collections.singletonList(row("p1",
            "[Event] The Warlord of the Grasslands steps forward")), Collections.singletonList(
            row("p2", "[Event] Warlord vanished")));
        expectIds(EventMatcher.scan(OcrTextCore.toLineTexts(votes), true));
        EventHistory history = new EventHistory();
        String tip = "[Tips] You must have your grimoire";
        history.observe(scan("[Tips] Ready."), 0);
        if (history.observe(scan(wisp), 3000).size() != 1) throw new AssertionError("first spawn");
        history.observe(scan(tip, "equipped to cast spells."), 6000);
        history.observe(scan(tip), 9000);
        history.observe(scan(tip), 297000);
        if (history.observe(scan(wisp, tip, "equipped to cast spells."), 300000).size() != 1)
            throw new AssertionError("generic tip blocked respawn");
    }

    private static void verifyCompetingReads() {
        OcrTextCore.PositionedLine partial = new OcrTextCore.PositionedLine(
            22, 6, 190, 13, "[Event] A blood wisp has appeared", "red");
        OcrTextCore.PositionedLine noisy = new OcrTextCore.PositionedLine(
            23, 6, 290, 13, "[Event] A blxxd wisp has appeared across the grasslands", "gray");
        for (boolean reverse : new boolean[] { false, true }) {
            List<OcrTextCore.PositionedLine> result = OcrTextCore.mergePasses(
                Collections.singletonList(reverse ? noisy : partial),
                Collections.singletonList(reverse ? partial : noisy));
            expectIds(EventMatcher.scan(OcrTextCore.toLineTexts(result), true), "blood_wisp");
        }
        OcrTextCore.PositionedLine isolated = new OcrTextCore.PositionedLine(
            22, 8, 200, 13, "A bleed wisp has appeared", "red");
        expectIds(EventMatcher.scan(OcrTextCore.toLineTexts(OcrTextCore.mergePasses(
            Collections.singletonList(noisy), Collections.singletonList(isolated))), true), "blood_wisp");
        OcrTextCore.PositionedLine end = new OcrTextCore.PositionedLine(
            22, 6, 290, 13, "[Event] A blood wisp has vanished from the grasslands", "gray");
        expectIds(EventMatcher.scan(OcrTextCore.toLineTexts(OcrTextCore.mergePasses(
            Collections.singletonList(partial), Collections.singletonList(end))), true));
    }

    private static void verifyAutomationAndTeleportPopup() {
        // 1. Strict Roblox package allowlist
        if (!AutomationCore.isRobloxPackage("com.roblox.client")
                || !AutomationCore.isRobloxPackage("com.roblox.client.vng")
                || !AutomationCore.isRobloxPackage("com.clone.roblox.two")) {
            throw new AssertionError("Roblox package allowlist rejected a valid Roblox client.");
        }
        if (AutomationCore.isRobloxPackage("id.romulti.clover")
                || AutomationCore.isRobloxPackage("com.android.settings")
                || AutomationCore.isRobloxPackage("com.android.systemui")
                || AutomationCore.isRobloxPackage("com.whatsapp")
                || AutomationCore.isRobloxPackage(null)
                || AutomationCore.isRobloxPackage("")) {
            throw new AssertionError("Roblox package allowlist accepted a non-Roblox package.");
        }

        // 2. Chat scroll direction + hover-before-scroll sequence
        AutomationCore.NormSwipe jungle = AutomationCore.buildChatScrollSwipe(1, null, true, false, 0f, 0f);
        if (!(jungle.startY > jungle.endY && jungle.startY <= 0.50f && jungle.endY >= 0.08f)) {
            throw new AssertionError("Jungle top-left scroll swipe geometry invalid.");
        }
        AutomationCore.NormSwipe kingdom = AutomationCore.buildChatScrollSwipe(2, null, true, false, 0f, 0f);
        if (!(kingdom.startY > kingdom.endY && kingdom.startY >= 0.70f)) {
            throw new AssertionError("First Kingdom bottom-left scroll swipe geometry invalid.");
        }
        AutomationCore.NormSwipe autoBot = AutomationCore.buildChatScrollSwipe(0, Boolean.FALSE, true, false, 0f, 0f);
        if (Math.abs(autoBot.startX - AutomationCore.DEFAULT_SCROLL_BOT_X) > 0.001f || autoBot.startY < 0.70f) {
            throw new AssertionError("Auto scroll should target last readable bottom band.");
        }
        AutomationCore.NormSwipe custom = AutomationCore.buildChatScrollSwipe(0, Boolean.TRUE, true, true, 0.22f, 0.44f);
        if (Math.abs(custom.startX - 0.22f) > 0.001f || !(custom.startY > custom.endY)) {
            throw new AssertionError("Custom scroll pin override failed.");
        }

        List<AutomationCore.GestureStep> hoverScroll = AutomationCore.buildChatScrollSequence(jungle, true);
        if (hoverScroll.size() != 2 || hoverScroll.get(0).isSwipe || !hoverScroll.get(1).isSwipe
                || hoverScroll.get(0).pauseAfterMs < 200L
                || hoverScroll.get(0).y1 >= jungle.startY) {
            throw new AssertionError("Hover-before-scroll sequence must tap upper chat box first, then swipe up.");
        }
        List<AutomationCore.GestureStep> scrollOnly = AutomationCore.buildChatScrollSequence(jungle, false);
        if (scrollOnly.size() != 1 || !scrollOnly.get(0).isSwipe) {
            throw new AssertionError("Scroll-only sequence must contain a single upward swipe.");
        }

        // 3. 2-Stage ChatWakeTracker: completion-gated hover, dual-band auto region, freshness window, external hover
        AutomationCore.ChatWakeTracker wake = new AutomationCore.ChatWakeTracker();
        // Stage 1 fires HOVER_AND_SCROLL
        if (wake.nextAction(false, true, true, 1, 900L, 1000L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("First unreadable scan must try Hover+Scroll before toggling Chat icon.");
        }
        // While hover is still queued/in-flight (not yet marked completed), MUST NOT escalate to TAP_CHAT_ICON!
        if (wake.nextAction(false, true, true, 1, 3800L, 4000L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("Pending hover must block escalation to TAP_CHAT_ICON.");
        }
        // Hover finishes at t=4200ms; a stale OCR frame captured at t=4100ms (before hover finished) must be ignored!
        wake.markHoverCompleted(4200L, true);
        if (wake.nextAction(false, true, true, 1, 4100L, 7000L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("OCR frame captured before hover completed must not trigger TAP_CHAT_ICON.");
        }
        // If chat was only faded and becomes readable after hover, top-left icon is NEVER tapped!
        if (wake.nextAction(true, true, true, 1, 4700L, 4800L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("Readable chat must reset wake tracker and return NONE.");
        }

        // Simulate genuinely closed chat on single fixed region (requiredHoverAttempts = 1)
        if (wake.nextAction(false, true, true, 1, 10_000L, 10_100L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("Next unreadable cycle past hover cooldown should start with Hover+Scroll.");
        }
        wake.markHoverCompleted(10_800L, true);
        if (wake.nextAction(false, true, true, 1, 11_500L, 12_000L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("Must wait OPEN_CHAT_AFTER_HOVER_WAIT_MS after hover completion before TAP_CHAT_ICON.");
        }
        if (wake.nextAction(false, true, true, 1, 13_400L, 13_500L) != AutomationCore.ChatWakeAction.TAP_CHAT_ICON) {
            throw new AssertionError("Still-unreadable fresh frame after completed hover should escalate to TAP_CHAT_ICON.");
        }
        if (wake.nextAction(false, true, true, 1, 16_000L, 16_100L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("Cooldown must prevent rapid chat toggle loop.");
        }

        // Dual-band auto-region (requiredHoverAttempts = 2): MUST hover BOTH top & bottom bands before TAP_CHAT_ICON!
        AutomationCore.ChatWakeTracker dualWake = new AutomationCore.ChatWakeTracker();
        if (dualWake.nextAction(false, true, true, 2, 1000L, 1100L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("Auto-region 1st hover should fire.");
        }
        dualWake.markHoverCompleted(1600L, true);
        if (dualWake.nextAction(false, true, true, 2, 4200L, 4300L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("Auto-region must try 2nd band hover before escalating to TAP_CHAT_ICON.");
        }
        dualWake.markHoverCompleted(4800L, true);
        if (dualWake.nextAction(false, true, true, 2, 7400L, 7500L) != AutomationCore.ChatWakeAction.TAP_CHAT_ICON) {
            throw new AssertionError("After both auto-region bands failed hover, should escalate to TAP_CHAT_ICON.");
        }

        // Stale hover freshness ceiling: a hover > HOVER_FRESH_WINDOW_MS old must re-hover, NOT tap Chat icon!
        AutomationCore.ChatWakeTracker staleWake = new AutomationCore.ChatWakeTracker();
        if (staleWake.nextAction(false, true, true, 1, 1000L, 1100L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("Initial hover expected.");
        }
        staleWake.markHoverCompleted(1600L, true);
        if (staleWake.nextAction(false, true, true, 1, 15_000L, 15_100L) != AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            throw new AssertionError("Stale hover past HOVER_FRESH_WINDOW_MS must trigger a fresh Hover+Scroll, not TAP_CHAT_ICON.");
        }

        // External hover from autoTicker suppresses redundant wake hover
        AutomationCore.ChatWakeTracker extWake = new AutomationCore.ChatWakeTracker();
        extWake.noteExternalHoverDispatched(5000L);
        if (extWake.nextAction(false, true, true, 1, 5200L, 5300L) != AutomationCore.ChatWakeAction.NONE) {
            throw new AssertionError("External autoTicker hover should prevent redundant wake hover.");
        }

        // Hover disabled -> goes straight to TAP_CHAT_ICON
        AutomationCore.ChatWakeTracker iconOnlyWake = new AutomationCore.ChatWakeTracker();
        if (iconOnlyWake.nextAction(false, false, true, 1, 1000L, 1100L) != AutomationCore.ChatWakeAction.TAP_CHAT_ICON) {
            throw new AssertionError("With hover disabled, unreadable chat should tap Chat icon directly.");
        }

        // 4. Anti-AFK movement combinations (Clover Retribution mobile) + jitter bounds
        long minDelay = AutomationCore.computeNextAntiAfkDelayMs(5, -1.0);
        long maxDelay = AutomationCore.computeNextAntiAfkDelayMs(5, 1.0);
        if (minDelay != (5 * 60_000L - AutomationCore.ANTI_AFK_JITTER_MS)
                || maxDelay != (5 * 60_000L + AutomationCore.ANTI_AFK_JITTER_MS)) {
            throw new AssertionError("Anti-AFK jitter bounds unexpected: " + minDelay + " .. " + maxDelay);
        }

        AutomationCore.NormPoint cornerMove = new AutomationCore.NormPoint(0.02f, 0.96f);
        AutomationCore.NormPoint jumpPin = new AutomationCore.NormPoint(0.885f, 0.785f);
        for (int p = 0; p < 4; p++) {
            List<AutomationCore.GestureStep> full = AutomationCore.buildAntiAfkCombo(
                AutomationCore.AFK_MODE_FULL_COMBO, p, cornerMove, jumpPin);
            float netWalkDx = 0f, netWalkDy = 0f, netCamDx = 0f;
            int walkSteps = 0, jumpSteps = 0, camSteps = 0;
            for (AutomationCore.GestureStep st : full) {
                if (st.label.startsWith("afk_walk")) {
                    walkSteps++;
                    netWalkDx += (st.x2 - st.x1);
                    netWalkDy += (st.y2 - st.y1);
                } else if (st.label.startsWith("afk_jump")) {
                    jumpSteps++;
                } else if (st.label.startsWith("afk_cam")) {
                    camSteps++;
                    netCamDx += (st.x2 - st.x1);
                }
            }
            if (walkSteps != 2 || jumpSteps < 1 || camSteps != 2) {
                throw new AssertionError("Full Anti-AFK combo pattern " + p + " missing movement actions.");
            }
            if (Math.abs(netWalkDx) > 0.0005f || Math.abs(netWalkDy) > 0.0005f || Math.abs(netCamDx) > 0.0005f) {
                throw new AssertionError("Full Anti-AFK combo pattern " + p + " is asymmetric (would drift): "
                    + netWalkDx + "," + netWalkDy + "," + netCamDx);
            }
        }
        List<AutomationCore.GestureStep> walkJumpOnly = AutomationCore.buildAntiAfkCombo(
            AutomationCore.AFK_MODE_WALK_AND_JUMP, 0, new AutomationCore.NormPoint(0.145f, 0.785f), jumpPin);
        for (AutomationCore.GestureStep st : walkJumpOnly) {
            if (st.label.startsWith("afk_cam")) {
                throw new AssertionError("Walk+Jump mode must not include camera pan.");
            }
        }
        List<AutomationCore.GestureStep> ledgeSafe = AutomationCore.buildAntiAfkCombo(
            AutomationCore.AFK_MODE_JUMP_AND_CAMERA, 1, new AutomationCore.NormPoint(0.145f, 0.785f), jumpPin);
        for (AutomationCore.GestureStep st : ledgeSafe) {
            if (st.label.startsWith("afk_walk")) {
                throw new AssertionError("Jump+Camera ledge-safe mode must not include thumbstick walk.");
            }
        }

        // 5. Teleport Failed / Maturity popup OCR detection + exact OK coordinate extraction
        // Simulate 1600x900 landscape frame, center crop origin (288, 144), scale=0.703125
        int fw = 1600, fh = 900, ox = 288, oy = 144;
        float sc = 720.0f / 1024.0f;
        List<OcrTextCore.RawLine> tpLines = Arrays.asList(
            new OcrTextCore.RawLine(120, 40, 580, 90, "Teleport Failed", Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(60, 120, 660, 170, "Attempted to teleport to a place that is restricted.",
                Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(220, 180, 500, 220, "(Error Code: 773)",
                Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(300, 290, 420, 340, "Ok",
                Collections.singletonList(new OcrTextCore.RawWord(320, 295, 400, 335, "Ok")))
        );
        TeleportPopupDetector.PopupMatch tpMatch = TeleportPopupDetector.detect(tpLines, ox, oy, sc, fw, fh);
        if (!tpMatch.detected || !tpMatch.hasButtonCoordinates) {
            throw new AssertionError("Teleport Failed popup + OK button was not detected.");
        }
        float expectedOkX = (ox + 360f / sc) / fw;
        float expectedOkY = (oy + 315f / sc) / fh;
        if (Math.abs(tpMatch.buttonNormX - expectedOkX) > 0.01f || Math.abs(tpMatch.buttonNormY - expectedOkY) > 0.01f) {
            throw new AssertionError("OK button normalized coordinates inaccurate: " + tpMatch.buttonNormX + "," + tpMatch.buttonNormY);
        }

        // Popup detected even if OK button text is unreadable -> falls back cleanly (hasButtonCoordinates=false)
        List<OcrTextCore.RawLine> noOkLines = Collections.singletonList(
            new OcrTextCore.RawLine(80, 60, 620, 140, "Failed to teleport to restricted place", Collections.<OcrTextCore.RawWord>emptyList())
        );
        TeleportPopupDetector.PopupMatch fallbackMatch = TeleportPopupDetector.detect(noOkLines, ox, oy, sc, fw, fh);
        if (!fallbackMatch.detected || fallbackMatch.hasButtonCoordinates) {
            throw new AssertionError("Failed to teleport without readable OK must signal pin fallback.");
        }

        // Full Disconnect modal (Error 277 with Leave + Reconnect) must NOT trigger teleport dismiss
        List<OcrTextCore.RawLine> dcLines = Arrays.asList(
            new OcrTextCore.RawLine(120, 40, 560, 90, "Disconnected", Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(80, 120, 620, 180, "Please check your internet connection (Error Code: 277)",
                Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(180, 290, 300, 340, "Leave", Collections.<OcrTextCore.RawWord>emptyList()),
            new OcrTextCore.RawLine(420, 290, 560, 340, "Reconnect", Collections.<OcrTextCore.RawWord>emptyList())
        );
        if (TeleportPopupDetector.detect(dcLines, ox, oy, sc, fw, fh).detected) {
            throw new AssertionError("Normal Disconnect Error 277 modal must not trigger Failed-to-Teleport dismiss.");
        }
    }

    private static void verifyOcrTextCore() {
        if (OcrTextCore.computeUpscaleFactor(360, 150) != 4
                || OcrTextCore.computeUpscaleFactor(700, 300) != 3
                || OcrTextCore.computeUpscaleFactor(1050, 420) != 2) {
            throw new AssertionError("Unexpected adaptive low-res upscale factor.");
        }

        // Uniform orange wall must wipe cleanly to pure white (0xFFFFFFFF), while outlined purple text becomes dark ink.
        int w = 15, h = 15;
        int[] orangeWall = new int[w * h];
        Arrays.fill(orangeWall, 0xFFCC7030);
        int[] wallOut = OcrTextCore.isolateOutlinedChatPixels(orangeWall, w, h);
        for (int px : wallOut) {
            if (px != 0xFFFFFFFF) throw new AssertionError("Uniform orange wall was not wiped clean.");
        }

        int[] outlinedText = new int[w * h];
        Arrays.fill(outlinedText, 0xFF887766);
        // 1px dark outline ring around bright purple letter core at center (7,7)
        for (int y = 5; y <= 9; y++) {
            for (int x = 5; x <= 9; x++) {
                outlinedText[y * w + x] = 0xFF1E1E22;
            }
        }
        outlinedText[7 * w + 7] = 0xFFD068FF;
        int[] textOut = OcrTextCore.isolateOutlinedChatPixels(outlinedText, w, h);
        int centerVal = textOut[7 * w + 7] & 0xFF;
        if (centerVal >= 120) {
            throw new AssertionError("Outlined purple text core was not isolated to dark ink: " + centerVal);
        }

        // Dedicated purple Devil Rift isolator: rejects uniform purple floor & cyan [Tips], isolates outlined purple text
        int pw = 24, ph = 24;
        int[] uniformPurple = new int[pw * ph];
        Arrays.fill(uniformPurple, 0xFF9C4BF5);
        if (OcrTextCore.isolatePurpleEventPixels(uniformPurple, pw, ph) != null) {
            throw new AssertionError("Uniform neon purple floor must not trigger purple event pass.");
        }
        int[] outlinedPurpleBlock = new int[pw * ph];
        Arrays.fill(outlinedPurpleBlock, 0xFF1A1A20);
        for (int y = 6; y < 14; y++) {
            for (int x = 4; x < 16; x++) {
                outlinedPurpleBlock[y * pw + x] = 0xFF9C4BF5;
            }
        }
        // Add cyan [Tips] pixels below: must be wiped to pure white
        for (int y = 17; y < 21; y++) {
            for (int x = 4; x < 16; x++) {
                outlinedPurpleBlock[y * pw + x] = 0xFF4CC4F0;
            }
        }
        int[] purpleOut = OcrTextCore.isolatePurpleEventPixels(outlinedPurpleBlock, pw, ph);
        if (purpleOut == null || (purpleOut[7 * pw + 5] & 0xFF) >= 120 || purpleOut[18 * pw + 8] != 0xFFFFFFFF) {
            throw new AssertionError("Purple Devil Rift isolator failed to keep purple strokes or wipe cyan [Tips].");
        }

        // Priority Accent (Yellow/Green/Red) isolator: rejects uniform yellow wall & purple/cyan-only crops,
        // keeps outlined Yellow (Spirit Rift), Green (Wind Wisp), Red (Blood Wisp), wipes purple & cyan to white.
        int[] uniformYellow = new int[pw * ph];
        Arrays.fill(uniformYellow, 0xFFE5D850);
        if (OcrTextCore.isolatePriorityAccentPixels(uniformYellow, pw, ph) != null) {
            throw new AssertionError("Uniform yellow wall must not trigger Priority Accent pass.");
        }
        if (OcrTextCore.isolatePriorityAccentPixels(outlinedPurpleBlock, pw, ph) != null) {
            throw new AssertionError("Purple + cyan only crop must not trigger Priority Accent pass.");
        }
        int aw = 28, ah = 28;
        int[] accentCrop = new int[aw * ah];
        Arrays.fill(accentCrop, 0xFF1A1A20);
        // Outlined Yellow row (Spirit Rift / Light Wisp)
        for (int y = 3; y <= 6; y++) for (int x = 3; x <= 14; x++) accentCrop[y * aw + x] = 0xFFE2E668;
        // Outlined Mint-Green row (Wind Wisp)
        for (int y = 9; y <= 12; y++) for (int x = 3; x <= 14; x++) accentCrop[y * aw + x] = 0xFF5EE0A8;
        // Outlined Red row (Blood Wisp / Leak)
        for (int y = 15; y <= 18; y++) for (int x = 3; x <= 14; x++) accentCrop[y * aw + x] = 0xFFEF5555;
        // Outlined Purple row (Mammoth — must be wiped to pure white!)
        for (int y = 21; y <= 24; y++) for (int x = 3; x <= 14; x++) accentCrop[y * aw + x] = 0xFF9C4BF5;
        int[] accentOut = OcrTextCore.isolatePriorityAccentPixels(accentCrop, aw, ah);
        if (accentOut == null
                || (accentOut[4 * aw + 5] & 0xFF) >= 120
                || (accentOut[10 * aw + 5] & 0xFF) >= 120
                || (accentOut[16 * aw + 5] & 0xFF) >= 120
                || accentOut[22 * aw + 5] != 0xFFFFFFFF) {
            throw new AssertionError("Priority Accent isolator failed to isolate Yellow/Green/Red or wipe Purple.");
        }

        // Full-frame Y coordinate cross-band overlap deduplication (top band originY=0, bottom band originY=480)
        int bandScale = 2;
        int bandPad = OcrTextCore.PAD_PX;
        List<OcrTextCore.RawLine> topBandRaw = Collections.singletonList(
            new OcrTextCore.RawLine(bandPad + 10 * bandScale, bandPad + 495 * bandScale,
                bandPad + 220 * bandScale, bandPad + 509 * bandScale,
                "[Event] A strange energy is felt throughout the kingdom", Collections.<OcrTextCore.RawWord>emptyList()));
        List<OcrTextCore.RawLine> botBandRaw = Collections.singletonList(
            new OcrTextCore.RawLine(bandPad + 10 * bandScale, bandPad + 15 * bandScale,
                bandPad + 220 * bandScale, bandPad + 29 * bandScale,
                "[Event] A strange energy is felt throughout the kingdom", Collections.<OcrTextCore.RawWord>emptyList()));
        List<OcrTextCore.PositionedLine> topPos = OcrTextCore.filterAndNormalizeLines(topBandRaw, "top:p1", bandScale, bandPad, 600, 0);
        List<OcrTextCore.PositionedLine> botPos = OcrTextCore.filterAndNormalizeLines(botBandRaw, "bot:p1", bandScale, bandPad, 600, 480);
        List<OcrTextCore.PositionedLine> mergedBands = OcrTextCore.mergePasses(topPos, botPos);
        if (mergedBands.size() != 1) {
            throw new AssertionError("Cross-band overlap line was duplicated! count=" + mergedBands.size());
        }

        // Geometric HUD slicing + right-shifted HUD removal + Y-band quality merge
        int scale = 3;
        int pad = OcrTextCore.PAD_PX;
        List<OcrTextCore.RawWord> wordsWithHud = Arrays.asList(
            new OcrTextCore.RawWord(pad + 10 * scale, pad + 20 * scale, pad + 60 * scale, pad + 32 * scale, "[Event]"),
            new OcrTextCore.RawWord(pad + 64 * scale, pad + 20 * scale, pad + 120 * scale, pad + 32 * scale, "Corrupted"),
            new OcrTextCore.RawWord(pad + 124 * scale, pad + 20 * scale, pad + 170 * scale, pad + 32 * scale, "Night"),
            new OcrTextCore.RawWord(pad + 290 * scale, pad + 20 * scale, pad + 340 * scale, pad + 32 * scale, "4900$")
        );
        List<OcrTextCore.RawLine> p1Raw = Arrays.asList(
            new OcrTextCore.RawLine(pad + 10 * scale, pad + 20 * scale, pad + 340 * scale, pad + 32 * scale,
                "[Event] Corrupted Night 4900$", wordsWithHud),
            new OcrTextCore.RawLine(pad + 220 * scale, pad + 80 * scale, pad + 310 * scale, pad + 92 * scale,
                "Cooking Sheep", Collections.<OcrTextCore.RawWord>emptyList())
        );
        List<OcrTextCore.PositionedLine> p1 = OcrTextCore.filterAndNormalizeLines(p1Raw, "p1", scale, pad, 360);
        if (p1.size() != 1 || p1.get(0).text.contains("4900")) {
            throw new AssertionError("HUD filtering failed: " + (p1.isEmpty() ? "empty" : p1.get(0).text));
        }
        List<OcrTextCore.PositionedLine> p2 = Arrays.asList(
            new OcrTextCore.PositionedLine(26.0, 10.0, 170.0, 12.0, "[Event] C0rrupt!d N!ght", "p2"),
            new OcrTextCore.PositionedLine(42.0, 10.0, 210.0, 12.0, "[Leak] Something is leaking in the grasslands...", "p2")
        );
        List<OcrTextCore.PositionedLine> merged = OcrTextCore.mergePasses(p1, p2);
        if (merged.size() != 2 || !merged.get(0).text.equals("[Event] Corrupted Night")
                || !merged.get(1).text.contains("leaking")) {
            throw new AssertionError("Multi-pass Y-band merge failed: " + merged.size());
        }
    }
}
