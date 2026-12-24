package id.romulti.clover;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.GestureDescription;
import android.app.KeyguardManager;
import android.content.Intent;
import android.graphics.Path;
import android.graphics.Point;
import android.graphics.Rect;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.view.WindowManager;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Deque;
import java.util.List;

/**
 * Lightweight Android AccessibilityService that dispatches serialized atomic touch sequences
 * (hover + scroll chat, open chat, dismiss Failed to Teleport OK, multi-step Anti-AFK combos)
 * strictly while Roblox is in the foreground in landscape orientation.
 */
public final class CloverAutoService extends AccessibilityService {
    private static final int MAX_QUEUE_SEQUENCES = 4;
    private static final long MIN_STEP_GAP_MS = 120L;
    private static final long GESTURE_GAP_MS = 180L;
    private static final long GESTURE_WATCHDOG_MS = 3000L;

    private static volatile CloverAutoService activeInstance;
    private static volatile String lastKnownPackage = "";
    private static volatile boolean busyWithGestures;

    private final Handler mainHandler = new Handler(Looper.getMainLooper());
    private final Deque<PendingSequence> queue = new ArrayDeque<>();
    private PendingSequence activeSequence;
    private int activeStepIndex;
    private boolean gestureInFlight;
    private int gestureSeq;

    private static final class PendingSequence {
        final List<AutomationCore.GestureStep> steps;
        final String tag;
        final boolean highPriority;
        final Runnable onCompleted;
        final Runnable onAborted;

        PendingSequence(List<AutomationCore.GestureStep> steps, String tag, boolean highPriority,
                Runnable onCompleted, Runnable onAborted) {
            this.steps = new ArrayList<>(steps);
            this.tag = tag;
            this.highPriority = highPriority;
            this.onCompleted = onCompleted;
            this.onAborted = onAborted;
        }
    }

    static boolean isServiceConnected() {
        return activeInstance != null;
    }

    static boolean hasPendingOrActiveGesture() {
        return activeInstance != null && busyWithGestures;
    }

    static boolean isRobloxInForeground() {
        CloverAutoService service = activeInstance;
        if (service == null || !service.isScreenUnlockedAndInteractive()) return false;
        String pkg = service.resolveForegroundPackage();
        return AutomationCore.isRobloxPackage(pkg);
    }

    static boolean enqueueTap(float normX, float normY, long durationMs, String tag, Runnable onCompleted) {
        return enqueueTap(normX, normY, durationMs, tag, onCompleted, null);
    }

    static boolean enqueueTap(float normX, float normY, long durationMs, String tag,
            Runnable onCompleted, Runnable onAborted) {
        AutomationCore.GestureStep step = AutomationCore.GestureStep.tap(normX, normY, durationMs, 0L, tag);
        boolean highPriority = "dismiss_tp".equals(tag);
        return enqueueSequenceInternal(Collections.singletonList(step), tag, highPriority, onCompleted, onAborted);
    }

    static boolean enqueueSwipe(AutomationCore.NormSwipe swipe, String tag, Runnable onCompleted) {
        if (swipe == null) return false;
        AutomationCore.GestureStep step = AutomationCore.GestureStep.fromSwipe(swipe, 0L, tag);
        return enqueueSequenceInternal(Collections.singletonList(step), tag, false, onCompleted, null);
    }

    static boolean enqueueSequence(List<AutomationCore.GestureStep> steps, String tag, Runnable onCompleted) {
        return enqueueSequenceInternal(steps, tag, false, onCompleted, null);
    }

    static boolean enqueueSequence(List<AutomationCore.GestureStep> steps, String tag,
            Runnable onCompleted, Runnable onAborted) {
        return enqueueSequenceInternal(steps, tag, false, onCompleted, onAborted);
    }

    private static boolean enqueueSequenceInternal(
            List<AutomationCore.GestureStep> steps,
            String tag,
            boolean highPriority,
            Runnable onCompleted,
            Runnable onAborted) {
        if (steps == null || steps.isEmpty()) return false;
        CloverAutoService service = activeInstance;
        if (service == null || PinOverlayManager.isShowing()) return false;
        PendingSequence item = new PendingSequence(steps, tag, highPriority, onCompleted, onAborted);
        busyWithGestures = true;
        service.mainHandler.post(() -> service.enqueueOnMain(item));
        return true;
    }

    static void clearPendingGestures() {
        CloverAutoService service = activeInstance;
        if (service == null) return;
        service.mainHandler.post(() -> {
            service.abortAllPending();
            service.gestureSeq++;
            service.gestureInFlight = false;
            busyWithGestures = false;
        });
    }

    @Override
    protected void onServiceConnected() {
        super.onServiceConnected();
        WatchService.reportInterruptedCapture(this);
        activeInstance = this;
        lastKnownPackage = resolveForegroundPackage();
        DetectorSettings.get(this).edit().putBoolean(DetectorSettings.SERVICE_CONNECTED, true).apply();
    }

    @Override
    public void onAccessibilityEvent(AccessibilityEvent event) {
        if (event == null || event.getEventType() != AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED) return;
        CharSequence className = event.getClassName();
        if (className != null && className.toString().contains("Toast")) return;
        CharSequence pkgSeq = event.getPackageName();
        if (pkgSeq == null) return;
        String pkg = pkgSeq.toString();
        // Ignore transient SystemUI toasts/volume HUD so Roblox stays tracked while they auto-hide;
        // getRootInActiveWindow() still catches real notification-shade pulls live.
        if ("com.android.systemui".equals(pkg)) return;
        lastKnownPackage = pkg;
    }

    @Override
    public void onInterrupt() {
        mainHandler.post(() -> {
            abortAllPending();
            gestureSeq++;
            gestureInFlight = false;
            busyWithGestures = false;
        });
    }

    @Override
    public boolean onUnbind(Intent intent) {
        cleanupInstance();
        return super.onUnbind(intent);
    }

    @Override
    public void onDestroy() {
        cleanupInstance();
        super.onDestroy();
    }

    private void cleanupInstance() {
        if (activeInstance == this) {
            activeInstance = null;
        }
        gestureSeq++;
        mainHandler.removeCallbacksAndMessages(null);
        abortAllPending();
        gestureInFlight = false;
        busyWithGestures = false;
        DetectorSettings.get(this).edit().putBoolean(DetectorSettings.SERVICE_CONNECTED, false).apply();
    }

    private boolean isScreenUnlockedAndInteractive() {
        try {
            PowerManager pm = getSystemService(PowerManager.class);
            if (pm != null && !pm.isInteractive()) return false;
            KeyguardManager km = getSystemService(KeyguardManager.class);
            if (km != null && km.isKeyguardLocked()) return false;
            return true;
        } catch (RuntimeException ignored) {
            return true;
        }
    }

    private String resolveForegroundPackage() {
        AccessibilityNodeInfo root = null;
        try {
            root = getRootInActiveWindow();
            if (root != null) {
                CharSequence pkg = root.getPackageName();
                if (pkg != null && pkg.length() > 0) {
                    String resolved = pkg.toString();
                    if (!"com.android.systemui".equals(resolved)) {
                        lastKnownPackage = resolved;
                    }
                    return resolved;
                }
            }
        } catch (RuntimeException ignored) {
            // Fall through to cached window package.
        } finally {
            if (root != null) {
                try {
                    root.recycle();
                } catch (RuntimeException ignored) {
                }
            }
        }
        return lastKnownPackage;
    }

    private void enqueueOnMain(PendingSequence item) {
        if (activeInstance != this || PinOverlayManager.isShowing()) {
            notifyAborted(item);
            refreshBusyFlag();
            return;
        }
        // Deduplicate running or pending identical tags (e.g. repeated scroll or Anti-AFK ticks)
        if (item.tag != null) {
            if (activeSequence != null && item.tag.equals(activeSequence.tag)) {
                notifyAborted(item);
                refreshBusyFlag();
                return;
            }
            for (PendingSequence existing : queue) {
                if (item.tag.equals(existing.tag)) {
                    notifyAborted(item);
                    refreshBusyFlag();
                    return;
                }
            }
        }
        while (queue.size() >= MAX_QUEUE_SEQUENCES) {
            PendingSequence evicted = item.highPriority ? queue.pollLast() : queue.pollFirst();
            notifyAborted(evicted);
        }
        if (item.highPriority) {
            queue.addFirst(item);
        } else {
            queue.addLast(item);
        }
        refreshBusyFlag();
        if (!gestureInFlight) {
            pumpNextOnMain();
        }
    }

    private void pumpNextOnMain() {
        if (activeInstance != this || gestureInFlight) return;
        if (PinOverlayManager.isShowing()) {
            abortAllPending();
            refreshBusyFlag();
            return;
        }
        if (activeSequence == null) {
            activeSequence = queue.pollFirst();
            activeStepIndex = 0;
        }
        if (activeSequence == null || activeStepIndex >= activeSequence.steps.size()) {
            activeSequence = null;
            activeStepIndex = 0;
            refreshBusyFlag();
            return;
        }

        // Hard safety gate right before EVERY physical gesture dispatch:
        // screen must be interactive & unlocked, Roblox in foreground, and landscape orientation.
        if (!isScreenUnlockedAndInteractive() || !AutomationCore.isRobloxPackage(resolveForegroundPackage())) {
            abortAllPending();
            refreshBusyFlag();
            return;
        }
        Point size = readDisplaySize();
        if (size.x <= size.y || size.x <= 0 || size.y <= 0) {
            abortAllPending();
            refreshBusyFlag();
            return;
        }

        final PendingSequence seqObj = activeSequence;
        final AutomationCore.GestureStep step = seqObj.steps.get(activeStepIndex);
        final boolean isLastStep = (activeStepIndex + 1) >= seqObj.steps.size();

        Path path = new Path();
        float px1 = clampPx(step.x1 * size.x, size.x);
        float py1 = clampPx(step.y1 * size.y, size.y);
        path.moveTo(px1, py1);
        if (step.isSwipe) {
            float px2 = clampPx(step.x2 * size.x, size.x);
            float py2 = clampPx(step.y2 * size.y, size.y);
            path.lineTo(px2, py2);
        }

        GestureDescription.StrokeDescription stroke =
            new GestureDescription.StrokeDescription(path, 0L, step.durationMs);
        GestureDescription gesture = new GestureDescription.Builder().addStroke(stroke).build();

        final int seq = ++gestureSeq;
        gestureInFlight = true;
        refreshBusyFlag();

        Runnable watchdog = () -> {
            if (gestureSeq == seq && gestureInFlight) {
                gestureInFlight = false;
                PendingSequence stalled = activeSequence;
                activeSequence = null;
                activeStepIndex = 0;
                notifyAborted(stalled);
                refreshBusyFlag();
                pumpNextOnMain();
            }
        };
        mainHandler.postDelayed(watchdog, step.durationMs + GESTURE_WATCHDOG_MS);

        boolean dispatched = false;
        try {
            dispatched = dispatchGesture(gesture, new GestureResultCallback() {
                @Override
                public void onCompleted(GestureDescription gestureDescription) {
                    mainHandler.removeCallbacks(watchdog);
                    if (gestureSeq != seq) return;
                    long nextDelay;
                    if (isLastStep) {
                        Runnable done = seqObj.onCompleted;
                        activeSequence = null;
                        activeStepIndex = 0;
                        nextDelay = GESTURE_GAP_MS;
                        if (done != null) {
                            try {
                                done.run();
                            } catch (RuntimeException ignored) {
                            }
                        }
                    } else {
                        activeStepIndex++;
                        nextDelay = Math.max(MIN_STEP_GAP_MS, step.pauseAfterMs);
                    }
                    mainHandler.postDelayed(() -> {
                        if (gestureSeq == seq) {
                            gestureInFlight = false;
                            refreshBusyFlag();
                            pumpNextOnMain();
                        }
                    }, nextDelay);
                }

                @Override
                public void onCancelled(GestureDescription gestureDescription) {
                    mainHandler.removeCallbacks(watchdog);
                    if (gestureSeq != seq) return;
                    // User touched the screen or system interrupted -> immediately yield and abort
                    // remaining steps of the active combo instead of fighting the user's touch.
                    PendingSequence cancelled = activeSequence;
                    activeSequence = null;
                    activeStepIndex = 0;
                    notifyAborted(cancelled);
                    mainHandler.postDelayed(() -> {
                        if (gestureSeq == seq) {
                            gestureInFlight = false;
                            refreshBusyFlag();
                            pumpNextOnMain();
                        }
                    }, GESTURE_GAP_MS);
                }
            }, mainHandler);
        } catch (RuntimeException ignored) {
            dispatched = false;
        }

        if (!dispatched) {
            mainHandler.removeCallbacks(watchdog);
            gestureInFlight = false;
            PendingSequence failed = activeSequence;
            activeSequence = null;
            activeStepIndex = 0;
            notifyAborted(failed);
            refreshBusyFlag();
            mainHandler.postDelayed(this::pumpNextOnMain, GESTURE_GAP_MS);
        }
    }

    private void abortAllPending() {
        notifyAborted(activeSequence);
        activeSequence = null;
        activeStepIndex = 0;
        while (!queue.isEmpty()) {
            notifyAborted(queue.pollFirst());
        }
    }

    private void refreshBusyFlag() {
        busyWithGestures = gestureInFlight || activeSequence != null || !queue.isEmpty();
    }

    private static void notifyAborted(PendingSequence seq) {
        if (seq != null && seq.onAborted != null) {
            try {
                seq.onAborted.run();
            } catch (RuntimeException ignored) {
            }
        }
    }

    private static float clampPx(float value, int maxBound) {
        return Math.max(2f, Math.min(maxBound - 2f, value));
    }

    @SuppressWarnings("deprecation")
    private Point readDisplaySize() {
        WindowManager wm = getSystemService(WindowManager.class);
        if (wm == null) return new Point(0, 0);
        if (Build.VERSION.SDK_INT >= 30) {
            Rect bounds = wm.getMaximumWindowMetrics().getBounds();
            return new Point(bounds.width(), bounds.height());
        }
        Point size = new Point();
        wm.getDefaultDisplay().getRealSize(size);
        return size;
    }
}
