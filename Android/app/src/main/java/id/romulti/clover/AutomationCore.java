package id.romulti.clover;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Pure-Java automation geometry, Roblox package guard, 2-stage chat wake tracker,
 * hover-before-scroll sequence builder, and Clover Retribution mobile movement-combo Anti-AFK.
 * Kept Android-free so desktop JVM checks verify the exact same decision logic shipped in the APK.
 */
final class AutomationCore {
    // Top-left Roblox Chat icon (toggle)
    static final float DEFAULT_CHAT_X = 0.115f;
    static final float DEFAULT_CHAT_Y = 0.065f;

    // Chat message list centers (for hover tap + upward scroll swipe)
    static final float DEFAULT_SCROLL_TOP_X = 0.170f;
    static final float DEFAULT_SCROLL_TOP_Y = 0.250f;

    static final float DEFAULT_SCROLL_BOT_X = 0.240f;
    static final float DEFAULT_SCROLL_BOT_Y = 0.650f;

    // Fallback Teleport Failed modal OK button
    static final float DEFAULT_OK_X = 0.500f;
    static final float DEFAULT_OK_Y = 0.620f;

    // Roblox Mobile bottom-left virtual thumbstick center (Dynamic & Classic Thumbstick)
    static final float DEFAULT_MOVE_X = 0.145f;
    static final float DEFAULT_MOVE_Y = 0.785f;

    // Roblox Mobile bottom-right Jump button
    static final float DEFAULT_AFK_X = 0.885f;
    static final float DEFAULT_AFK_Y = 0.785f;

    // Safe center-right camera pan band (clear of left chat, bottom hotbar, and right buttons)
    static final float CAMERA_LEFT_X = 0.560f;
    static final float CAMERA_RIGHT_X = 0.680f;
    static final float CAMERA_Y = 0.360f;

    // Anti-AFK movement combination modes
    static final int AFK_MODE_FULL_COMBO = 0;      // Walk round-trip + Jump + Camera pan
    static final int AFK_MODE_WALK_AND_JUMP = 1;   // Walk round-trip + Jump (camera fixed)
    static final int AFK_MODE_JUMP_AND_CAMERA = 2; // Jump + Camera pan (no walking, ledge-safe)

    // Gesture dimensions & timings
    static final float SCROLL_HALF_SPAN_Y = 0.115f;
    static final float JOYSTICK_DX = 0.065f;
    static final float JOYSTICK_DY = 0.115f;

    static final long TAP_DURATION_MS = 60L;
    static final long JUMP_TAP_DURATION_MS = 75L;
    static final long HOVER_TO_SCROLL_PAUSE_MS = 280L;
    static final long SCROLL_SWIPE_DURATION_MS = 240L;
    static final long WALK_DRAG_DURATION_MS = 460L;
    static final long CAMERA_SWIPE_DURATION_MS = 240L;
    static final long COMBO_STEP_PAUSE_MS = 220L;

    static final long HOVER_WAKE_COOLDOWN_MS = 8_000L;
    static final long HOVER_FRESH_WINDOW_MS = 10_000L;
    static final long OPEN_CHAT_AFTER_HOVER_WAIT_MS = 2_500L;
    static final long OPEN_CHAT_COOLDOWN_MS = 20_000L;
    static final long TELEPORT_DISMISS_COOLDOWN_MS = 5_000L;
    static final long ANTI_AFK_JITTER_MS = 25_000L;
    static final long MIN_ANTI_AFK_DELAY_MS = 60_000L;

    static final int[] SCROLL_INTERVAL_OPTIONS_SEC = { 6, 10, 15, 20, 30 };
    static final int[] ANTI_AFK_INTERVAL_OPTIONS_MIN = { 3, 5, 8, 12, 15 };
    static final int DEFAULT_SCROLL_INTERVAL_SEC = 10;
    static final int DEFAULT_ANTI_AFK_INTERVAL_MIN = 5;

    enum ChatWakeAction {
        NONE,
        HOVER_AND_SCROLL,
        TAP_CHAT_ICON
    }

    static final class NormPoint {
        final float x;
        final float y;

        NormPoint(float x, float y) {
            this.x = clampNorm(x);
            this.y = clampNorm(y);
        }
    }

    static final class NormSwipe {
        final float startX;
        final float startY;
        final float endX;
        final float endY;
        final long durationMs;

        NormSwipe(float startX, float startY, float endX, float endY, long durationMs) {
            this.startX = clampNorm(startX);
            this.startY = clampNorm(startY);
            this.endX = clampNorm(endX);
            this.endY = clampNorm(endY);
            this.durationMs = Math.max(80L, durationMs);
        }
    }

    static final class GestureStep {
        final boolean isSwipe;
        final float x1;
        final float y1;
        final float x2;
        final float y2;
        final long durationMs;
        final long pauseAfterMs;
        final String label;

        private GestureStep(boolean isSwipe, float x1, float y1, float x2, float y2,
                long durationMs, long pauseAfterMs, String label) {
            this.isSwipe = isSwipe;
            this.x1 = clampNorm(x1);
            this.y1 = clampNorm(y1);
            this.x2 = clampNorm(x2);
            this.y2 = clampNorm(y2);
            this.durationMs = Math.max(40L, durationMs);
            this.pauseAfterMs = Math.max(0L, pauseAfterMs);
            this.label = label == null ? "" : label;
        }

        static GestureStep tap(float normX, float normY, long durationMs, long pauseAfterMs, String label) {
            return new GestureStep(false, normX, normY, normX, normY, durationMs, pauseAfterMs, label);
        }

        static GestureStep swipe(float x1, float y1, float x2, float y2,
                long durationMs, long pauseAfterMs, String label) {
            return new GestureStep(true, x1, y1, x2, y2, Math.max(80L, durationMs), pauseAfterMs, label);
        }

        static GestureStep fromSwipe(NormSwipe s, long pauseAfterMs, String label) {
            return swipe(s.startX, s.startY, s.endX, s.endY, s.durationMs, pauseAfterMs, label);
        }
    }

    static float clampNorm(float value) {
        if (Float.isNaN(value) || Float.isInfinite(value)) return 0.5f;
        return Math.max(0.02f, Math.min(0.98f, value));
    }

    static int normalizeScrollIntervalSec(int sec) {
        for (int opt : SCROLL_INTERVAL_OPTIONS_SEC) {
            if (opt == sec) return sec;
        }
        return DEFAULT_SCROLL_INTERVAL_SEC;
    }

    static int normalizeAntiAfkIntervalMin(int min) {
        for (int opt : ANTI_AFK_INTERVAL_OPTIONS_MIN) {
            if (opt == min) return min;
        }
        return DEFAULT_ANTI_AFK_INTERVAL_MIN;
    }

    static int normalizeAntiAfkMode(int mode) {
        if (mode >= AFK_MODE_FULL_COMBO && mode <= AFK_MODE_JUMP_AND_CAMERA) return mode;
        return AFK_MODE_FULL_COMBO;
    }

    /**
     * Strict package filter: only dispatches gestures when Roblox (official, VNG, or cloned Roblox client)
     * is in the foreground. Blocks Clover Detector itself, system UI, settings, launchers, and unrelated apps.
     */
    static boolean isRobloxPackage(String packageName) {
        if (packageName == null) return false;
        String lower = packageName.trim().toLowerCase(Locale.US);
        if (lower.isEmpty()) return false;
        if (lower.equals("id.romulti.clover")) return false;
        if (lower.equals("android") || lower.startsWith("com.android.") || lower.startsWith("com.google.")
                || lower.startsWith("com.sec.") || lower.startsWith("com.samsung.")
                || lower.startsWith("com.miui.") || lower.startsWith("com.coloros.")
                || lower.startsWith("com.oplus.") || lower.startsWith("com.vivo.")) {
            return false;
        }
        return lower.equals("com.roblox.client")
            || lower.startsWith("com.roblox.")
            || lower.contains("roblox");
    }

    /**
     * Builds an upward touch swipe inside the chat box so Android scrolls the chat list DOWN
     * to reveal the latest event at the bottom.
     */
    static NormSwipe buildChatScrollSwipe(
            int region,
            Boolean lastReadableTopBand,
            boolean alternateTop,
            boolean hasCustomScroll,
            float customX,
            float customY) {
        float cx;
        float cy;
        if (hasCustomScroll) {
            cx = clampNorm(customX);
            cy = clampNorm(customY);
        } else if (region == 1) {
            cx = DEFAULT_SCROLL_TOP_X;
            cy = DEFAULT_SCROLL_TOP_Y;
        } else if (region == 2) {
            cx = DEFAULT_SCROLL_BOT_X;
            cy = DEFAULT_SCROLL_BOT_Y;
        } else if (lastReadableTopBand != null) {
            cx = lastReadableTopBand ? DEFAULT_SCROLL_TOP_X : DEFAULT_SCROLL_BOT_X;
            cy = lastReadableTopBand ? DEFAULT_SCROLL_TOP_Y : DEFAULT_SCROLL_BOT_Y;
        } else {
            cx = alternateTop ? DEFAULT_SCROLL_TOP_X : DEFAULT_SCROLL_BOT_X;
            cy = alternateTop ? DEFAULT_SCROLL_TOP_Y : DEFAULT_SCROLL_BOT_Y;
        }

        // Swipe UP (startY > endY) pulls bottom chat messages up into view.
        float startY = Math.min(0.90f, Math.max(0.22f, cy + SCROLL_HALF_SPAN_Y));
        float endY = Math.max(0.09f, Math.min(startY - 0.14f, cy - SCROLL_HALF_SPAN_Y));
        return new NormSwipe(cx, startY, cx, endY, SCROLL_SWIPE_DURATION_MS);
    }

    /**
     * Computes a safe hover/wake tap point inside the upper portion of the chat message list so
     * Roblox un-fades the chat history WITHOUT hitting the bottom "Tap here to chat" input strip.
     */
    static NormPoint buildChatHoverPoint(NormSwipe scrollSwipe) {
        float hoverX = scrollSwipe.startX;
        float span = Math.max(0.04f, scrollSwipe.startY - scrollSwipe.endY);
        float hoverY = Math.max(0.10f, scrollSwipe.endY + (span * 0.25f));
        return new NormPoint(hoverX, hoverY);
    }

    /**
     * Builds the 1-step (scroll only) or 2-step (hover tap -> pause -> scroll up) chat refresh combo.
     */
    static List<GestureStep> buildChatScrollSequence(NormSwipe scrollSwipe, boolean hoverFirst) {
        List<GestureStep> steps = new ArrayList<>(2);
        if (hoverFirst) {
            NormPoint hover = buildChatHoverPoint(scrollSwipe);
            steps.add(GestureStep.tap(hover.x, hover.y, TAP_DURATION_MS, HOVER_TO_SCROLL_PAUSE_MS, "hover_chat"));
        }
        steps.add(GestureStep.fromSwipe(scrollSwipe, 0L, "scroll_chat"));
        return steps;
    }

    /**
     * Builds a balanced, non-drifting multi-action movement combination for Clover Retribution mobile
     * (thumbstick walk out + jump + symmetric thumbstick walk back + gentle reversible camera pan).
     * Cycles across 4 distinct movement patterns so Clover's AFK check always sees real varied input.
     */
    static List<GestureStep> buildAntiAfkCombo(
            int mode,
            int cycleIndex,
            NormPoint moveCenter,
            NormPoint jumpPin) {
        int safeMode = normalizeAntiAfkMode(mode);
        int pattern = Math.abs(cycleIndex) % 4;
        float mx = moveCenter != null ? clampNorm(moveCenter.x) : DEFAULT_MOVE_X;
        float my = moveCenter != null ? clampNorm(moveCenter.y) : DEFAULT_MOVE_Y;
        float jx = jumpPin != null ? clampNorm(jumpPin.x) : DEFAULT_AFK_X;
        float jy = jumpPin != null ? clampNorm(jumpPin.y) : DEFAULT_AFK_Y;

        List<GestureStep> steps = new ArrayList<>(6);

        if (safeMode == AFK_MODE_JUMP_AND_CAMERA) {
            // Ledge-safe mode: Jump + reversible camera pan + Jump (zero character translation)
            steps.add(GestureStep.tap(jx, jy, JUMP_TAP_DURATION_MS, COMBO_STEP_PAUSE_MS, "afk_jump_1"));
            boolean rightFirst = (pattern % 2) == 0;
            addReversibleCameraPan(steps, rightFirst);
            steps.add(GestureStep.tap(jx, jy, JUMP_TAP_DURATION_MS, 0L, "afk_jump_2"));
            return steps;
        }

        // Clamp effective joystick center inside safe margins so walk-out and walk-back are strictly symmetric.
        float safeMx = Math.max(0.06f, Math.min(0.94f, mx));
        float safeMy = Math.max(0.08f, Math.min(0.92f, my));
        float availDx = Math.min(JOYSTICK_DX, Math.min(safeMx - 0.03f, 0.97f - safeMx));
        float availDy = Math.min(JOYSTICK_DY, Math.min(safeMy - 0.03f, 0.97f - safeMy));
        mx = safeMx;
        my = safeMy;

        float dx;
        float dy;
        switch (pattern) {
            case 0: // Forward-right out -> Backward-left back
                dx = availDx * 0.45f;
                dy = -availDy * 0.90f;
                break;
            case 1: // Strafe Right -> Strafe Left
                dx = availDx;
                dy = 0f;
                break;
            case 2: // Strafe Left -> Strafe Right
                dx = -availDx;
                dy = 0f;
                break;
            default: // Backward-left out -> Forward-right back
                dx = -availDx * 0.45f;
                dy = availDy * 0.90f;
                break;
        }

        // 1. Walk out from safe spot
        steps.add(GestureStep.swipe(mx, my, mx + dx, my + dy, WALK_DRAG_DURATION_MS, COMBO_STEP_PAUSE_MS, "afk_walk_out"));

        // 2. Jump while paused at outer step (keeps camera heading fixed until walk-back completes)
        steps.add(GestureStep.tap(jx, jy, JUMP_TAP_DURATION_MS, COMBO_STEP_PAUSE_MS, "afk_jump_1"));

        // 3. Walk symmetrically back to exact starting spot
        boolean hasTrailingAction = (safeMode == AFK_MODE_FULL_COMBO) || (pattern == 1);
        steps.add(GestureStep.swipe(
            mx, my, mx - dx, my - dy,
            WALK_DRAG_DURATION_MS,
            hasTrailingAction ? COMBO_STEP_PAUSE_MS : 0L,
            "afk_walk_back"));

        // 4. Trailing varied input (Camera pan or second jump)
        if (safeMode == AFK_MODE_FULL_COMBO) {
            if (pattern == 1) {
                steps.add(GestureStep.tap(jx, jy, JUMP_TAP_DURATION_MS, COMBO_STEP_PAUSE_MS, "afk_jump_2"));
                addReversibleCameraPan(steps, true);
            } else {
                addReversibleCameraPan(steps, (pattern % 2) == 0);
            }
        } else if (pattern == 1) {
            steps.add(GestureStep.tap(jx, jy, JUMP_TAP_DURATION_MS, 0L, "afk_jump_2"));
        }

        return steps;
    }

    private static void addReversibleCameraPan(List<GestureStep> steps, boolean rightFirst) {
        float xA = rightFirst ? CAMERA_LEFT_X : CAMERA_RIGHT_X;
        float xB = rightFirst ? CAMERA_RIGHT_X : CAMERA_LEFT_X;
        steps.add(GestureStep.swipe(xA, CAMERA_Y, xB, CAMERA_Y, CAMERA_SWIPE_DURATION_MS, 180L, "afk_cam_out"));
        steps.add(GestureStep.swipe(xB, CAMERA_Y, xA, CAMERA_Y, CAMERA_SWIPE_DURATION_MS, 180L, "afk_cam_back"));
    }

    static long computeNextAntiAfkDelayMs(int intervalMinutes, double randomUnitSigned) {
        int clampedMin = normalizeAntiAfkIntervalMin(intervalMinutes);
        double clampedRand = Math.max(-1.0, Math.min(1.0, randomUnitSigned));
        long baseMs = clampedMin * 60_000L;
        long jitterMs = Math.round(clampedRand * ANTI_AFK_JITTER_MS);
        return Math.max(MIN_ANTI_AFK_DELAY_MS, baseMs + jitterMs);
    }

    /**
     * 2-stage chat wake controller:
     * Stage 1 ALWAYS tries Hover + Scroll inside the chat box first (and tries both top + bottom bands
     * when region is Auto without custom pins) so a merely faded-out chat is revealed without ever
     * accidentally tapping the top-left Chat toggle icon (which would close it!).
     * Stage 2 only taps the top-left Chat icon if a fresh Stage 1 hover actually completed on screen,
     * enough time passed for a post-hover OCR frame, and chat is STILL unreadable.
     */
    static final class ChatWakeTracker {
        private int completedHoverAttempts;
        private boolean hoverPending;
        private long lastHoverDispatchedMs = -HOVER_WAKE_COOLDOWN_MS;
        private long lastHoverCompletedMs = -HOVER_WAKE_COOLDOWN_MS;
        private long lastOpenTapMs = -OPEN_CHAT_COOLDOWN_MS;

        void reset() {
            completedHoverAttempts = 0;
            hoverPending = false;
            lastHoverDispatchedMs = -HOVER_WAKE_COOLDOWN_MS;
            lastHoverCompletedMs = -HOVER_WAKE_COOLDOWN_MS;
            lastOpenTapMs = -OPEN_CHAT_COOLDOWN_MS;
        }

        int getCompletedHoverAttempts() {
            return completedHoverAttempts;
        }

        long getLastHoverCompletedMs() {
            return lastHoverCompletedMs;
        }

        /** Called by autoTicker when periodic hover+scroll runs so maybeWakeChat won't double-fire. */
        void noteExternalHoverDispatched(long nowElapsedMs) {
            lastHoverDispatchedMs = Math.max(lastHoverDispatchedMs, nowElapsedMs);
        }

        /** Called strictly when a hover/scroll gesture actually completes on screen. */
        void markHoverCompleted(long completedElapsedMs, boolean wasWakeAttempt) {
            lastHoverCompletedMs = Math.max(lastHoverCompletedMs, completedElapsedMs);
            if (wasWakeAttempt && hoverPending) {
                hoverPending = false;
                completedHoverAttempts++;
            }
        }

        /** Called if a queued wake hover was aborted/cancelled (e.g. user touched screen). */
        void clearHoverPending() {
            hoverPending = false;
        }

        ChatWakeAction nextAction(
                boolean chatReadable,
                boolean allowHoverWake,
                boolean allowOpenChatIcon,
                int requiredHoverAttempts,
                long frameCapturedAtMs,
                long nowElapsedMs) {
            if (chatReadable) {
                completedHoverAttempts = 0;
                hoverPending = false;
                return ChatWakeAction.NONE;
            }

            int reqHovers = Math.max(1, requiredHoverAttempts);

            // If a wake hover is currently pending/queued, wait for it to finish (with 8s safety timeout)
            if (hoverPending) {
                if (nowElapsedMs - lastHoverDispatchedMs < HOVER_WAKE_COOLDOWN_MS) {
                    return ChatWakeAction.NONE;
                }
                hoverPending = false;
            }

            // Ignore OCR frames captured BEFORE or immediately as the last hover completed
            if (lastHoverCompletedMs > 0L && frameCapturedAtMs < lastHoverCompletedMs + 350L) {
                return ChatWakeAction.NONE;
            }

            // Never escalate to TAP_CHAT_ICON based on a stale hover from an earlier loading screen
            if (allowHoverWake && completedHoverAttempts > 0
                    && (nowElapsedMs - lastHoverCompletedMs) > HOVER_FRESH_WINDOW_MS) {
                completedHoverAttempts = 0;
            }

            // Stage 1: Try Hover + Scroll inside the chat box first (up to reqHovers bands).
            if (allowHoverWake && completedHoverAttempts < reqHovers) {
                long cooldown = completedHoverAttempts == 0
                    ? HOVER_WAKE_COOLDOWN_MS
                    : OPEN_CHAT_AFTER_HOVER_WAIT_MS;
                if (nowElapsedMs - lastHoverDispatchedMs < cooldown) {
                    return ChatWakeAction.NONE;
                }
                hoverPending = true;
                lastHoverDispatchedMs = nowElapsedMs;
                return ChatWakeAction.HOVER_AND_SCROLL;
            }

            // Stage 2: If chat is STILL unreadable after fresh completed hover(s) (or hover is disabled),
            // tap the top-left Roblox Chat icon to open a closed chat box.
            if (allowOpenChatIcon) {
                if (allowHoverWake && (nowElapsedMs - lastHoverCompletedMs) < OPEN_CHAT_AFTER_HOVER_WAIT_MS) {
                    return ChatWakeAction.NONE;
                }
                if (nowElapsedMs - lastOpenTapMs < OPEN_CHAT_COOLDOWN_MS) {
                    return ChatWakeAction.NONE;
                }
                lastOpenTapMs = nowElapsedMs;
                completedHoverAttempts = 0;
                hoverPending = false;
                return ChatWakeAction.TAP_CHAT_ICON;
            }

            // If only hover-wake is enabled (auto-open icon disabled), periodically re-hover on cooldown.
            if (allowHoverWake && (nowElapsedMs - lastHoverDispatchedMs) >= HOVER_WAKE_COOLDOWN_MS) {
                hoverPending = true;
                lastHoverDispatchedMs = nowElapsedMs;
                return ChatWakeAction.HOVER_AND_SCROLL;
            }

            return ChatWakeAction.NONE;
        }
    }

    private AutomationCore() {}
}
