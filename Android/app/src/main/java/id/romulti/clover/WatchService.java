package id.romulti.clover;

import android.app.Activity;
import android.app.ActivityManager;
import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.ServiceInfo;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.graphics.Point;
import android.graphics.Rect;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.IBinder;
import android.os.SystemClock;
import android.text.format.DateFormat;
import android.view.WindowManager;

import com.google.mlkit.vision.common.InputImage;
import com.google.mlkit.vision.text.TextRecognition;
import com.google.mlkit.vision.text.TextRecognizer;
import com.google.mlkit.vision.text.latin.TextRecognizerOptions;

import java.net.URI;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Random;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

public final class WatchService extends Service {
    static final String EXTRA_RESULT = "capture_result";
    static final String EXTRA_PERMISSION = "capture_permission";
    private static final String STOP = "id.romulti.clover.STOP";
    private static final String CHANNEL = "clover_capture";
    private static final int NOTICE_ID = 21;
    private static final int SCAN_MS = 3000;
    private static final int AUTO_TICK_MS = 2000;
    private static final int MAX_EDGE = 2160;
    private static volatile boolean running;

    private static final class FrameCrops {
        final List<AndroidOcrPipeline.BandPasses> bands;
        final AndroidOcrPipeline.ModalCrop modalCrop;

        FrameCrops(List<AndroidOcrPipeline.BandPasses> bands, AndroidOcrPipeline.ModalCrop modalCrop) {
            this.bands = bands;
            this.modalCrop = modalCrop;
        }
    }

    private HandlerThread thread;
    private Handler worker;
    private SharedPreferences settings;
    private MediaProjection projection;
    private VirtualDisplay display;
    private ImageReader reader;
    private TextRecognizer recognizer;
    private URI webhook;
    private int region;
    private boolean includeCommon;
    private boolean inFlight;
    private boolean isVisible = true;
    private int generation;
    private long nextScan;
    private long lastFrame;
    private long lastProgress;
    private long lastRecovery;
    private volatile long trimUntil;
    private static final String SESSION_OPEN = "capture_session_open";
    private static final int INTERRUPTED_ID = 22;
    private int scanCounter;
    private boolean lastScanUnreadable;
    private Boolean lastReadableTopBand;
    private boolean alternateTopScroll = true;
    private long nextScrollAtMs;
    private long nextAntiAfkAtMs;
    private long lastTeleportDismissAtMs;
    private boolean wasInRobloxLandscape;
    private long robloxReadyAtMs;
    private int antiAfkCycleCounter;
    private int cachedScrollIntervalSec = -1;
    private int cachedAntiAfkIntervalMin = -1;
    private final Random random = new Random();
    private final AutomationCore.ChatWakeTracker chatWakeTracker = new AutomationCore.ChatWakeTracker();
    private final EventHistory history = new EventHistory();
    private final OcrTextCore.RowMemory rowMemory = new OcrTextCore.RowMemory();
    private volatile boolean active;
    private volatile String stopMessage = "Monitoring stopped.";
    private final ThreadPoolExecutor delivery = new ThreadPoolExecutor(
        1, 1, 0L, TimeUnit.MILLISECONDS, new ArrayBlockingQueue<>(12));

    private final MediaProjection.Callback projectionCallback = new MediaProjection.Callback() {
        @Override
        public void onStop() {
            if (active) end("Screen capture permission ended. Tap Start to resume.");
        }

        @Override
        public void onCapturedContentResize(int width, int height) {
            resizeCapture(width, height);
        }

        @Override
        public void onCapturedContentVisibilityChanged(boolean visible) {
            isVisible = visible;
            if (!visible) rowMemory.clear();
            if (active && !visible) setStatus("Active · open Roblox to resume scanning.");
        }
    };

    private final Runnable watchdog = new Runnable() {
        @Override
        public void run() {
            if (!active) return;
            long now = SystemClock.elapsedRealtime();
            if (isVisible && OcrTextCore.needsRecovery(now, lastFrame, inFlight, lastProgress, lastRecovery)) {
                lastRecovery = now;
                if (inFlight) {
                    // Invalidate only the stalled OCR job. Its late callback owns its bitmap.
                    try {
                        TextRecognizer replacement = TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS);
                        TextRecognizer old = recognizer;
                        recognizer = replacement;
                        invalidateFrame();
                        old.close();
                        setStatus("Active · restarted stalled OCR.");
                    } catch (RuntimeException failure) {
                        setStatus("Active · retrying OCR recovery.");
                    }
                } else if (display != null && reader != null) {
                    // Reattach to the same projection. No fresh consent token is created.
                    try {
                        display.setSurface(null);
                        display.setSurface(reader.getSurface());
                        nextScan = 0;
                        setStatus("Active · waiting for the next screen frame.");
                    } catch (RuntimeException failure) {
                        setStatus("Active · retrying the capture surface.");
                    }
                }
            }
            worker.postDelayed(this, 6000);
        }
    };

    private final Runnable autoTicker = new Runnable() {
        @Override
        public void run() {
            if (!active) return;
            runAutomationTick(SystemClock.elapsedRealtime());
            worker.postDelayed(this, AUTO_TICK_MS);
        }
    };

    static boolean isRunning() {
        return running;
    }

    @Override
    public void onCreate() {
        super.onCreate();
        settings = DetectorSettings.get(this);
        thread = new HandlerThread("CloverScreenCapture");
        thread.start();
        worker = new Handler(thread.getLooper());
    }

    @Override
    @SuppressWarnings("deprecation")
    public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null || STOP.equals(intent.getAction())) {
            stopSelf();
            return START_NOT_STICKY;
        }
        if (active) return START_NOT_STICKY;

        int result = intent.getIntExtra(EXTRA_RESULT, Activity.RESULT_CANCELED);
        Intent permission = Build.VERSION.SDK_INT >= 33
            ? intent.getParcelableExtra(EXTRA_PERMISSION, Intent.class)
            : intent.getParcelableExtra(EXTRA_PERMISSION);
        if (result != Activity.RESULT_OK || permission == null) {
            end("Screen capture permission unavailable.");
            return START_NOT_STICKY;
        }

        try {
            Notification notice = createNotification();
            if (Build.VERSION.SDK_INT >= 29)
                startForeground(NOTICE_ID, notice, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
            else
                startForeground(NOTICE_ID, notice);
            webhook = DiscordWebhook.parse(settings.getString(DetectorSettings.WEBHOOK, ""));
            region = settings.getInt(DetectorSettings.REGION, 0);
            includeCommon = settings.getBoolean(DetectorSettings.COMMON, false);
            active = true;
            running = true;
            settings.edit().putBoolean(SESSION_OPEN, true).apply();
            getSystemService(NotificationManager.class).cancel(INTERRUPTED_ID);
            setStatus("Active · waiting for Roblox frame.");
            worker.post(() -> startProjection(result, permission));
        } catch (RuntimeException failure) {
            end("Failed to start capture. Reopen the app and grant screen capture permission.");
        }
        return START_NOT_STICKY;
    }

    @Override
    public void onTrimMemory(int level) {
        super.onTrimMemory(level);
        if (level >= TRIM_MEMORY_RUNNING_LOW && level != TRIM_MEMORY_UI_HIDDEN)
            trimUntil = SystemClock.elapsedRealtime() + 30000;
    }

    // Android may rebind the touch service after killing the shared process.
    // The previous screen-sharing token cannot be used by the new process.
    static void reportInterruptedCapture(android.content.Context context) {
        SharedPreferences prefs = DetectorSettings.get(context);
        if (running || !prefs.getBoolean(SESSION_OPEN, false)) return;
        String message = "Monitoring interrupted. Tap Start to share the screen again.";
        prefs.edit().remove(SESSION_OPEN).putString(DetectorSettings.STATUS, message).apply();
        NotificationManager manager = context.getSystemService(NotificationManager.class);
        if (manager == null || !manager.areNotificationsEnabled()) return;
        PendingIntent open = PendingIntent.getActivity(context, 1, new Intent(context, MainActivity.class),
            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        manager.createNotificationChannel(new NotificationChannel(
            CHANNEL, "Clover screen capture", NotificationManager.IMPORTANCE_LOW));
        manager.notify(INTERRUPTED_ID, new Notification.Builder(context, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_media_pause)
            .setContentTitle("Clover monitoring stopped")
            .setContentText(message).setContentIntent(open).setAutoCancel(true).build());
    }

    private Notification createNotification() {
        NotificationManager manager = getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(
            CHANNEL, "Clover screen capture", NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 1, new Intent(this, MainActivity.class),
            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        PendingIntent stop = PendingIntent.getService(this, 2, new Intent(this, WatchService.class).setAction(STOP),
            PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT);
        Notification.Action stopAction = new Notification.Action.Builder(
            android.graphics.drawable.Icon.createWithResource(this, android.R.drawable.ic_media_pause),
            "Stop", stop).build();
        return new Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_menu_camera)
            .setContentTitle("Clover Event Detector")
            .setContentText("Monitoring chat from your shared screen.")
            .setContentIntent(open)
            .addAction(stopAction)
            .setOngoing(true)
            .build();
    }

    private void startProjection(int result, Intent permission) {
        if (!active) return;
        try {
            MediaProjectionManager manager = getSystemService(MediaProjectionManager.class);
            projection = manager.getMediaProjection(result, permission);
            if (projection == null) throw new IllegalStateException("Capture permission expired");
            projection.registerCallback(projectionCallback, worker);
            recognizer = TextRecognition.getClient(TextRecognizerOptions.DEFAULT_OPTIONS);
            Point size = displaySize();
            resizeCapture(size.x, size.y);
            lastFrame = SystemClock.elapsedRealtime();
            resetAutomationSchedule(lastFrame);
            worker.postDelayed(watchdog, 6000);
            worker.postDelayed(autoTicker, AUTO_TICK_MS);
        } catch (RuntimeException failure) {
            end("Screen capture failed. Try starting again from the app.");
        }
    }

    @SuppressWarnings("deprecation")
    private Point displaySize() {
        WindowManager manager = getSystemService(WindowManager.class);
        if (manager == null) return new Point(0, 0);
        if (Build.VERSION.SDK_INT >= 30) {
            Rect bounds = manager.getMaximumWindowMetrics().getBounds();
            return new Point(bounds.width(), bounds.height());
        }
        Point size = new Point();
        manager.getDefaultDisplay().getRealSize(size);
        return size;
    }

    @Override
    public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        if (Build.VERSION.SDK_INT >= 34 || !active) return;
        Point size = displaySize();
        worker.post(() -> resizeCapture(size.x, size.y));
    }

    private void resizeCapture(int contentWidth, int contentHeight) {
        if (!active || projection == null || contentWidth <= 0 || contentHeight <= 0) return;
        double scale = Math.min(1.0, (double) MAX_EDGE / Math.max(contentWidth, contentHeight));
        int width = Math.max(2, (int) Math.round(contentWidth * scale));
        int height = Math.max(2, (int) Math.round(contentHeight * scale));
        if (reader != null && reader.getWidth() == width && reader.getHeight() == height) return;

        ImageReader replacement = null;
        try {
            int density = getResources().getDisplayMetrics().densityDpi;
            replacement = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2);
            replacement.setOnImageAvailableListener(this::onFrame, worker);
            if (display == null) {
                display = projection.createVirtualDisplay("Clover chat", width, height, density,
                    DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, replacement.getSurface(), null, worker);
                if (display == null) throw new IllegalStateException("Virtual display unavailable");
            } else {
                display.setSurface(null);
                display.resize(width, height, density);
                display.setSurface(replacement.getSurface());
            }
            if (reader != null) reader.close();
            reader = replacement;
            invalidateFrame();
        } catch (RuntimeException failure) {
            if (replacement != null) replacement.close();
            end("Capture failed to resize display. Restart monitoring.");
        }
    }

    private void invalidateFrame() {
        generation++;
        inFlight = false;
        nextScan = 0;
        rowMemory.clear();
    }

    private void onFrame(ImageReader source) {
        if (source != reader || !active) return;
        try (Image image = source.acquireLatestImage()) {
            if (image == null) return;
            long now = SystemClock.elapsedRealtime();
            lastFrame = now;
            if (!isVisible || inFlight || now < nextScan) return;
            nextScan = now + SCAN_MS;
            if (image.getWidth() < image.getHeight()) {
                rowMemory.clear();
                setStatus("Active · waiting for Roblox in landscape.");
                return;
            }
            if (now >= trimUntil) {
                ActivityManager.MemoryInfo info = new ActivityManager.MemoryInfo();
                getSystemService(ActivityManager.class).getMemoryInfo(info);
                if (info.lowMemory) trimUntil = now + 30000;
            }
            boolean wantModal = shouldScanTeleportPopup(now);
            scanCounter++;
            FrameCrops crops = cropChat(image, wantModal);
            lastProgress = now;
            inFlight = true;
            recognizeBand(crops.bands, crops.modalCrop, 0, new ArrayList<>(), generation, now);
        } catch (RuntimeException | OutOfMemoryError failure) {
            if (failure instanceof OutOfMemoryError) trimUntil = SystemClock.elapsedRealtime() + 30000;
            if (!inFlight) nextScan = SystemClock.elapsedRealtime() + SCAN_MS;
            setStatus("Active · failed to read frame. Retrying scan.");
        }
    }

    private boolean shouldScanTeleportPopup(long now) {
        if (!settings.getBoolean(DetectorSettings.AUTO_DISMISS_TELEPORT, true)) return false;
        if (!CloverAutoService.isServiceConnected() || !CloverAutoService.isRobloxInForeground()) return false;
        if (PinOverlayManager.isShowing()) return false;
        if (now - lastTeleportDismissAtMs < AutomationCore.TELEPORT_DISMISS_COOLDOWN_MS) return false;
        return lastScanUnreadable || (scanCounter % 2 == 0);
    }

    private FrameCrops cropChat(Image image, boolean includeModalCrop) {
        Image.Plane plane = image.getPlanes()[0];
        int paddedWidth = plane.getRowStride() / plane.getPixelStride();
        Bitmap frame = Bitmap.createBitmap(paddedWidth, image.getHeight(), Bitmap.Config.ARGB_8888);
        List<AndroidOcrPipeline.BandPasses> bands = new ArrayList<>(2);
        AndroidOcrPipeline.ModalCrop modalCrop = null;
        try {
            frame.copyPixelsFromBuffer(plane.getBuffer());
            if (region != 2) bands.add(AndroidOcrPipeline.prepareBandPasses(frame, image.getWidth(), image.getHeight(), true));
            if (region != 1) bands.add(AndroidOcrPipeline.prepareBandPasses(frame, image.getWidth(), image.getHeight(), false));
            if (includeModalCrop) {
                modalCrop = AndroidOcrPipeline.prepareCenterModalCrop(frame, image.getWidth(), image.getHeight());
            }
            return new FrameCrops(bands, modalCrop);
        } catch (RuntimeException | Error problem) {
            recycleBands(bands, 0);
            if (modalCrop != null) modalCrop.recycle();
            throw problem;
        } finally {
            frame.recycle();
        }
    }

    private static void recycleBands(List<AndroidOcrPipeline.BandPasses> bands, int startIndex) {
        for (int i = startIndex; i < bands.size(); i++) {
            bands.get(i).recycle();
        }
    }

    private void recognizeBand(
            List<AndroidOcrPipeline.BandPasses> bands,
            AndroidOcrPipeline.ModalCrop modalCrop,
            int index,
            List<OcrTextCore.PositionedLine> allPositioned,
            int frameGeneration,
            long frameCapturedAtMs) {
        if (!active || frameGeneration != generation || !isVisible) {
            discardFrame(bands, modalCrop, index, frameGeneration);
            return;
        }
        if (index == bands.size()) {
            boolean chatReadable;
            try {
                chatReadable = onRecognized(rowMemory.recover(allPositioned, frameCapturedAtMs));
            } catch (RuntimeException invalidFrame) {
                discardFrame(bands, modalCrop, index, frameGeneration);
                setStatus("Active · retrying chat scan.");
                return;
            }
            if (modalCrop != null && modalCrop.isUsable()) {
                recognizeTeleportModal(modalCrop, chatReadable, frameGeneration, frameCapturedAtMs);
            } else {
                if (modalCrop != null) modalCrop.recycle();
                inFlight = false;
                maybeWakeChat(chatReadable, false, false, frameCapturedAtMs, SystemClock.elapsedRealtime());
            }
            return;
        }

        recognizePass(bands, modalCrop, index, allPositioned, new ArrayList<>(), 1,
            frameGeneration, frameCapturedAtMs);
    }

    private void recognizePass(List<AndroidOcrPipeline.BandPasses> bands,
            AndroidOcrPipeline.ModalCrop modalCrop, int index,
            List<OcrTextCore.PositionedLine> all, List<OcrTextCore.PositionedLine> merged,
            int pass, int epoch, long capturedAt) {
        if (pass > 4) {
            appendBandAndContinue(bands, modalCrop, index, all, merged, epoch, capturedAt);
            return;
        }
        AndroidOcrPipeline.BandPasses band = bands.get(index);
        Bitmap bitmap;
        try {
            bitmap = band.render(pass, SystemClock.elapsedRealtime() < trimUntil);
        } catch (RuntimeException | OutOfMemoryError failed) {
            trimUntil = SystemClock.elapsedRealtime() + 30000;
            discardFrame(bands, modalCrop, index, epoch);
            if (active) setStatus("Active · retrying after frame allocation failed.");
            return;
        }
        if (bitmap != null) {
            try {
                lastProgress = SystemClock.elapsedRealtime();
                recognizer.process(InputImage.fromBitmap(bitmap, 0)).addOnCompleteListener(command -> {
                    if (!worker.post(command)) command.run();
                }, task -> {
                    bitmap.recycle();
                    if (!active || epoch != generation || !isVisible) {
                        discardFrame(bands, modalCrop, index, epoch);
                        return;
                    }
                    List<OcrTextCore.PositionedLine> next = merged;
                    if (task.isSuccessful()) {
                        try {
                            next = OcrTextCore.mergePasses(merged, AndroidOcrPipeline.extractPositionedLines(
                                task.getResult(), band.bandTag + ":p" + pass, band.scale, band.pad,
                                band.rawCropWidth, band.originY));
                        } catch (RuntimeException badRead) {
                            // Continue with the other passes, even if this OCR result was malformed.
                        }
                    }
                    recognizePass(bands, modalCrop, index, all, next, pass + 1, epoch, capturedAt);
                });
                return;
            } catch (RuntimeException rejected) {
                bitmap.recycle();
            }
        }
        recognizePass(bands, modalCrop, index, all, merged, pass + 1, epoch, capturedAt);
    }

    private void discardFrame(List<AndroidOcrPipeline.BandPasses> bands,
            AndroidOcrPipeline.ModalCrop modalCrop, int index, int epoch) {
        recycleBands(bands, index);
        if (modalCrop != null) modalCrop.recycle();
        if (generation == epoch) inFlight = false;
    }

    private void appendBandAndContinue(
            List<AndroidOcrPipeline.BandPasses> bands,
            AndroidOcrPipeline.ModalCrop modalCrop,
            int index,
            List<OcrTextCore.PositionedLine> allPositioned,
            List<OcrTextCore.PositionedLine> bandMerged,
            int frameGeneration,
            long frameCapturedAtMs) {
        bands.get(index).recycle();
        List<OcrTextCore.PositionedLine> nextAll = allPositioned.isEmpty()
            ? bandMerged
            : OcrTextCore.mergePasses(allPositioned, bandMerged);
        recognizeBand(bands, modalCrop, index + 1, nextAll, frameGeneration, frameCapturedAtMs);
    }

    private void recognizeTeleportModal(
            AndroidOcrPipeline.ModalCrop modalCrop,
            boolean chatReadable,
            int frameGeneration,
            long frameCapturedAtMs) {
        try {
            lastProgress = SystemClock.elapsedRealtime();
            recognizer.process(InputImage.fromBitmap(modalCrop.bitmap, 0)).addOnCompleteListener(command -> {
                if (!worker.post(command)) command.run();
            }, task -> {
                modalCrop.recycle();
                if (frameGeneration != generation) return;
                inFlight = false;
                if (!active || !isVisible) return;
                long now = SystemClock.elapsedRealtime();
                boolean teleportDetected = false;

                if (task.isSuccessful()
                        && settings.getBoolean(DetectorSettings.AUTO_DISMISS_TELEPORT, true)
                        && CloverAutoService.isServiceConnected()
                        && CloverAutoService.isRobloxInForeground()
                        && !PinOverlayManager.isShowing()) {
                    List<OcrTextCore.RawLine> rawLines = AndroidOcrPipeline.extractRawLines(task.getResult());
                    TeleportPopupDetector.PopupMatch match = TeleportPopupDetector.detect(
                        rawLines,
                        modalCrop.originX,
                        modalCrop.originY,
                        modalCrop.scale,
                        modalCrop.frameWidth,
                        modalCrop.frameHeight);
                    if (match.detected) {
                        teleportDetected = true;
                        // Defer chat scroll and Anti-AFK briefly so autoTicker never interferes while OK is tapped.
                        nextScrollAtMs = Math.max(nextScrollAtMs, now + 2500L);
                        nextAntiAfkAtMs = Math.max(nextAntiAfkAtMs, now + 6000L);
                        if (now - lastTeleportDismissAtMs >= AutomationCore.TELEPORT_DISMISS_COOLDOWN_MS) {
                            lastTeleportDismissAtMs = now;
                            float tapX;
                            float tapY;
                            String sourceTag;
                            if (match.hasButtonCoordinates) {
                                tapX = match.buttonNormX;
                                tapY = match.buttonNormY;
                                sourceTag = "OCR";
                            } else {
                                AutomationCore.NormPoint fallbackOk = DetectorSettings.getOkPin(settings);
                                tapX = fallbackOk.x;
                                tapY = fallbackOk.y;
                                sourceTag = "Pin";
                            }
                            String time = DateFormat.getTimeFormat(this).format(new Date());
                            CloverAutoService.enqueueTap(tapX, tapY, AutomationCore.TAP_DURATION_MS, "dismiss_tp", () ->
                                setAutoStatus("Dismissed Failed to Teleport popup (" + sourceTag + ") · " + time));
                        }
                    }
                }

                maybeWakeChat(chatReadable, task.isSuccessful(), teleportDetected, frameCapturedAtMs, now);
            });
        } catch (RuntimeException failure) {
            modalCrop.recycle();
            inFlight = false;
        }
    }

    private boolean onRecognized(List<OcrTextCore.PositionedLine> allPositioned) {
        List<String> lines = OcrTextCore.toLineTextsWithGapBreaks(allPositioned);
        EventMatcher.Frame frame = EventMatcher.scan(lines, includeCommon);
        long now = SystemClock.elapsedRealtime();
        List<EventMatcher.Detection> events = history.observe(frame, now);
        lastScanUnreadable = !frame.readable;

        if (frame.readable) {
            lastReadableTopBand = OcrTextCore.preferredBand(allPositioned, lastReadableTopBand);
        }

        String time = DateFormat.getTimeFormat(this).format(new Date());
        setStatus(frame.readable ? "Active · chat readable at " + time
            : "Active · chat not readable yet at " + time);
        String privateServerCode = settings.getString(DetectorSettings.PRIVATE_SERVER, "");
        String discordUserId = settings.getString(DetectorSettings.DISCORD_USER_ID, "");
        for (EventMatcher.Detection event : events) {
            settings.edit().putString(DetectorSettings.LAST_EVENT, event.rule.title + " · " + time).apply();
            if (webhook == null) continue;
            try {
                delivery.execute(() -> sendAlert(event, privateServerCode, discordUserId));
            } catch (RejectedExecutionException e) {
                publishDelivery("Discord queue full. " + event.rule.title + " detected locally.");
            }
        }
        return frame.readable;
    }

    private void maybeWakeChat(
            boolean chatReadable,
            boolean modalChecked,
            boolean teleportDetected,
            long frameCapturedAtMs,
            long now) {
        boolean allowOpenIcon = settings.getBoolean(DetectorSettings.AUTO_OPEN_CHAT, true);
        boolean allowScroll = settings.getBoolean(DetectorSettings.AUTO_SCROLL_CHAT, true);
        boolean hoverFirst = settings.getBoolean(DetectorSettings.AUTO_HOVER_BEFORE_SCROLL, true);
        if (!allowOpenIcon && !(allowScroll && hoverFirst)) return;
        if (!wasInRobloxLandscape || now < robloxReadyAtMs) return;
        if (!CloverAutoService.isServiceConnected() || !CloverAutoService.isRobloxInForeground()) return;
        if (PinOverlayManager.isShowing()) return;

        // Never wake or toggle chat while a Failed-to-Teleport modal is visible, right after
        // dismissing one, or before a modal check has ruled it out on an unreadable scan.
        if (teleportDetected) return;
        if (!chatReadable) {
            boolean dismissEnabled = settings.getBoolean(DetectorSettings.AUTO_DISMISS_TELEPORT, true);
            if (dismissEnabled && (!modalChecked || (now - lastTeleportDismissAtMs) < AutomationCore.TELEPORT_DISMISS_COOLDOWN_MS)) {
                return;
            }
            // Wait if Anti-AFK or another gesture sequence is currently active/queued so Stage 2 never
            // escalates before Stage 1 hover has actually touched the screen.
            if (CloverAutoService.hasPendingOrActiveGesture()) {
                return;
            }
        }

        boolean hasCustom = settings.getBoolean(DetectorSettings.HAS_CUSTOM_PINS, false);
        boolean autoDualBand = (region == 0 && !hasCustom);
        // If auto-region stayed unreadable after a completed hover on one band, clear sticky band
        // so the 2nd hover probes the opposite band (Jungle top <-> First Kingdom bottom) before tapping Chat icon.
        if (!chatReadable && autoDualBand && chatWakeTracker.getCompletedHoverAttempts() > 0 && lastReadableTopBand != null) {
            alternateTopScroll = !lastReadableTopBand;
            lastReadableTopBand = null;
        }
        int requiredHoverAttempts = autoDualBand ? 2 : 1;

        AutomationCore.ChatWakeAction action = chatWakeTracker.nextAction(
            chatReadable, hoverFirst, allowOpenIcon, requiredHoverAttempts, frameCapturedAtMs, now);
        if (action == AutomationCore.ChatWakeAction.HOVER_AND_SCROLL) {
            int scrollSec = AutomationCore.normalizeScrollIntervalSec(
                settings.getInt(DetectorSettings.SCROLL_INTERVAL_SEC, AutomationCore.DEFAULT_SCROLL_INTERVAL_SEC));
            nextScrollAtMs = Math.max(nextScrollAtMs, now + (scrollSec * 1000L));
            dispatchChatHoverAndScroll(true, allowScroll, true, "Hovered chat to reveal events");
        } else if (action == AutomationCore.ChatWakeAction.TAP_CHAT_ICON) {
            AutomationCore.NormPoint chatPin = DetectorSettings.getChatPin(settings);
            String time = DateFormat.getTimeFormat(this).format(new Date());
            CloverAutoService.enqueueTap(chatPin.x, chatPin.y, AutomationCore.TAP_DURATION_MS, "open_chat", () -> {
                setAutoStatus("Auto-tapped chat icon · " + time);
                scheduleFreshScanAfterChatWake();
            });
            if (allowScroll) {
                // Wait ~950ms after opening chat so the chat box finishes animating open before hover+scroll.
                nextScrollAtMs = now + 950L;
            }
        }
    }

    private void dispatchChatHoverAndScroll(boolean hoverFirst, boolean doScroll, boolean isWakeAttempt, String statusPrefix) {
        boolean hasCustom = settings.getBoolean(DetectorSettings.HAS_CUSTOM_PINS, false);
        float customX = settings.getFloat(DetectorSettings.SCROLL_PIN_X, AutomationCore.DEFAULT_SCROLL_TOP_X);
        float customY = settings.getFloat(DetectorSettings.SCROLL_PIN_Y, AutomationCore.DEFAULT_SCROLL_TOP_Y);
        AutomationCore.NormSwipe swipe = AutomationCore.buildChatScrollSwipe(
            region, lastReadableTopBand, alternateTopScroll, hasCustom, customX, customY);
        alternateTopScroll = !alternateTopScroll;
        String time = DateFormat.getTimeFormat(this).format(new Date());

        Runnable onDone = () -> {
            setAutoStatus(statusPrefix + " · " + time);
            long completedAt = SystemClock.elapsedRealtime();
            worker.post(() -> {
                if (!active) return;
                if (hoverFirst) {
                    chatWakeTracker.markHoverCompleted(completedAt, isWakeAttempt);
                }
                nextScan = Math.min(nextScan, completedAt + 450L);
            });
        };
        Runnable onAborted = isWakeAttempt ? () -> worker.post(() -> {
            if (active) chatWakeTracker.clearHoverPending();
        }) : null;

        if (!doScroll) {
            AutomationCore.NormPoint hover = AutomationCore.buildChatHoverPoint(swipe);
            if (!CloverAutoService.enqueueTap(hover.x, hover.y, AutomationCore.TAP_DURATION_MS, "chat_scroll", onDone, onAborted)) {
                if (isWakeAttempt) chatWakeTracker.clearHoverPending();
            }
            return;
        }

        List<AutomationCore.GestureStep> seq = AutomationCore.buildChatScrollSequence(swipe, hoverFirst);
        if (!CloverAutoService.enqueueSequence(seq, "chat_scroll", onDone, onAborted)) {
            if (isWakeAttempt) chatWakeTracker.clearHoverPending();
        }
    }

    private void scheduleFreshScanAfterChatWake() {
        worker.post(() -> {
            if (!active) return;
            nextScan = Math.min(nextScan, SystemClock.elapsedRealtime() + 450L);
        });
    }

    private void resetAutomationSchedule(long now) {
        chatWakeTracker.reset();
        lastScanUnreadable = false;
        lastReadableTopBand = null;
        wasInRobloxLandscape = false;
        antiAfkCycleCounter = 0;
        lastTeleportDismissAtMs = now - AutomationCore.TELEPORT_DISMISS_COOLDOWN_MS;
        cachedScrollIntervalSec = AutomationCore.normalizeScrollIntervalSec(
            settings.getInt(DetectorSettings.SCROLL_INTERVAL_SEC, AutomationCore.DEFAULT_SCROLL_INTERVAL_SEC));
        cachedAntiAfkIntervalMin = AutomationCore.normalizeAntiAfkIntervalMin(
            settings.getInt(DetectorSettings.ANTI_AFK_INTERVAL_MIN, AutomationCore.DEFAULT_ANTI_AFK_INTERVAL_MIN));
        nextScrollAtMs = now + 4000L;
        nextAntiAfkAtMs = now + AutomationCore.computeNextAntiAfkDelayMs(
            cachedAntiAfkIntervalMin, (random.nextDouble() * 2.0) - 1.0);
    }

    private void onLeftRobloxLandscape() {
        if (wasInRobloxLandscape) {
            rowMemory.clear();
            wasInRobloxLandscape = false;
            chatWakeTracker.reset();
        }
    }

    private void runAutomationTick(long now) {
        if (!active || !isVisible || PinOverlayManager.isShowing()) {
            onLeftRobloxLandscape();
            return;
        }
        if (!CloverAutoService.isServiceConnected() || !CloverAutoService.isRobloxInForeground()) {
            onLeftRobloxLandscape();
            return;
        }

        Point screen = displaySize();
        if (screen.x <= screen.y) {
            onLeftRobloxLandscape();
            return;
        }

        int scrollSec = AutomationCore.normalizeScrollIntervalSec(
            settings.getInt(DetectorSettings.SCROLL_INTERVAL_SEC, AutomationCore.DEFAULT_SCROLL_INTERVAL_SEC));
        if (scrollSec != cachedScrollIntervalSec) {
            cachedScrollIntervalSec = scrollSec;
            nextScrollAtMs = Math.min(nextScrollAtMs, now + (scrollSec * 1000L));
        }

        int afkMin = AutomationCore.normalizeAntiAfkIntervalMin(
            settings.getInt(DetectorSettings.ANTI_AFK_INTERVAL_MIN, AutomationCore.DEFAULT_ANTI_AFK_INTERVAL_MIN));
        if (afkMin != cachedAntiAfkIntervalMin) {
            cachedAntiAfkIntervalMin = afkMin;
            nextAntiAfkAtMs = now + AutomationCore.computeNextAntiAfkDelayMs(
                afkMin, (random.nextDouble() * 2.0) - 1.0);
        }

        // Smooth grace period when returning to Roblox so gestures never fire mid-app-transition.
        if (!wasInRobloxLandscape) {
            wasInRobloxLandscape = true;
            robloxReadyAtMs = now + 3500L;
            chatWakeTracker.reset();
            nextScrollAtMs = Math.max(nextScrollAtMs, robloxReadyAtMs);
            if (now >= nextAntiAfkAtMs) {
                nextAntiAfkAtMs = now + AutomationCore.computeNextAntiAfkDelayMs(
                    afkMin, (random.nextDouble() * 2.0) - 1.0);
            } else {
                nextAntiAfkAtMs = Math.max(nextAntiAfkAtMs, now + 5000L);
            }
            return;
        }

        boolean antiAfkRanThisTick = false;
        if (settings.getBoolean(DetectorSettings.ANTI_AFK_ENABLED, true) && now >= nextAntiAfkAtMs) {
            if (now - lastTeleportDismissAtMs < 6000L) {
                nextAntiAfkAtMs = now + 4000L;
            } else {
                nextAntiAfkAtMs = now + AutomationCore.computeNextAntiAfkDelayMs(
                    afkMin, (random.nextDouble() * 2.0) - 1.0);
                int afkMode = AutomationCore.normalizeAntiAfkMode(
                    settings.getInt(DetectorSettings.ANTI_AFK_MODE, AutomationCore.AFK_MODE_FULL_COMBO));
                AutomationCore.NormPoint movePin = DetectorSettings.getMovePin(settings);
                AutomationCore.NormPoint jumpPin = DetectorSettings.getJumpPin(settings);
                List<AutomationCore.GestureStep> combo = AutomationCore.buildAntiAfkCombo(
                    afkMode, antiAfkCycleCounter++, movePin, jumpPin);
                String modeLabel;
                if (afkMode == AutomationCore.AFK_MODE_WALK_AND_JUMP) {
                    modeLabel = "Anti-AFK walk + jump";
                } else if (afkMode == AutomationCore.AFK_MODE_JUMP_AND_CAMERA) {
                    modeLabel = "Anti-AFK jump + camera";
                } else {
                    modeLabel = "Anti-AFK walk + jump + camera";
                }
                String time = DateFormat.getTimeFormat(this).format(new Date());
                CloverAutoService.enqueueSequence(combo, "anti_afk_combo", () ->
                    setAutoStatus(modeLabel + " · " + time));
                // Give the ~2.5s movement combo clean breathing room before next chat scroll
                nextScrollAtMs = Math.max(nextScrollAtMs, now + 4500L);
                antiAfkRanThisTick = true;
            }
        }

        if (!antiAfkRanThisTick && settings.getBoolean(DetectorSettings.AUTO_SCROLL_CHAT, true) && now >= nextScrollAtMs) {
            nextScrollAtMs = now + (scrollSec * 1000L);
            boolean hoverFirst = settings.getBoolean(DetectorSettings.AUTO_HOVER_BEFORE_SCROLL, true);
            if (hoverFirst) {
                chatWakeTracker.noteExternalHoverDispatched(now);
            }
            String label = hoverFirst
                ? "Hover + scrolled chat to latest event"
                : "Scrolled chat to latest event";
            dispatchChatHoverAndScroll(hoverFirst, true, false, label);
        }
    }

    private void setAutoStatus(String message) {
        if (active) settings.edit().putString(DetectorSettings.AUTO_STATUS, message).apply();
    }

    private void sendAlert(EventMatcher.Detection event, String privateServerCode, String discordUserId) {
        try {
            DiscordWebhook.sendEvent(webhook, event, privateServerCode, discordUserId);
            publishDelivery("Discord sent · " + event.rule.title);
        } catch (Exception e) {
            if (e instanceof InterruptedException) Thread.currentThread().interrupt();
            publishDelivery(event.rule.title + " · " + DiscordWebhook.explainFailure(e));
        }
    }

    private void publishDelivery(String message) {
        if (active) settings.edit().putString(DetectorSettings.DELIVERY, message).apply();
    }

    private void setStatus(String message) {
        settings.edit().putString(DetectorSettings.STATUS, message).apply();
    }

    private void end(String message) {
        stopMessage = message;
        active = false;
        stopSelf();
    }

    @Override
    public void onDestroy() {
        active = false;
        running = false;
        settings.edit().remove(SESSION_OPEN).apply();
        CloverAutoService.clearPendingGestures();
        delivery.shutdownNow();
        stopForeground(STOP_FOREGROUND_REMOVE);
        setStatus(stopMessage);
        worker.post(() -> {
            worker.removeCallbacks(watchdog);
            worker.removeCallbacks(autoTicker);
            if (display != null) display.release();
            if (reader != null) reader.close();
            if (projection != null) {
                projection.unregisterCallback(projectionCallback);
                projection.stop();
            }
            if (recognizer != null) recognizer.close();
            thread.quitSafely();
        });
        super.onDestroy();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
