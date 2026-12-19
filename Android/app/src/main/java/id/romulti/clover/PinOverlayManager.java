package id.romulti.clover;

import android.annotation.SuppressLint;
import android.content.ComponentCallbacks;
import android.content.Context;
import android.content.SharedPreferences;
import android.content.res.Configuration;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.graphics.Point;
import android.graphics.Rect;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.hardware.display.DisplayManager;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.Gravity;
import android.view.MotionEvent;
import android.view.View;
import android.view.WindowManager;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.util.ArrayList;
import java.util.List;

/**
 * Optional floating calibration overlay so users can drag 5 target pins directly on top
 * of landscape Roblox (Chat icon, Chat hover/scroll box, Failed-to-Teleport OK, Move joystick, Jump)
 * and save exact normalized ratios aligned 1:1 with raw AccessibilityService display pixels.
 */
final class PinOverlayManager {
    @SuppressLint("StaticFieldLeak")
    private static volatile OverlaySession currentSession;
    private static volatile Runnable visibilityListener;

    static boolean isShowing() {
        return currentSession != null;
    }

    static void setVisibilityListener(Runnable listener) {
        visibilityListener = listener;
    }

    static boolean show(Context context) {
        Context app = context.getApplicationContext();
        if (!Settings.canDrawOverlays(app)) {
            return false;
        }
        hide();
        OverlaySession session = new OverlaySession(app);
        if (!session.attach()) {
            session.detach();
            return false;
        }
        currentSession = session;
        notifyVisibilityChanged();
        return true;
    }

    static void hide() {
        OverlaySession session = currentSession;
        currentSession = null;
        if (session != null) {
            session.detach();
            notifyVisibilityChanged();
        }
    }

    private static void notifyVisibilityChanged() {
        Runnable listener = visibilityListener;
        if (listener != null) {
            new Handler(Looper.getMainLooper()).post(listener);
        }
    }

    private static final class PinHandle {
        final View view;
        final WindowManager.LayoutParams params;
        final int diameterPx;
        float normX;
        float normY;

        PinHandle(View view, WindowManager.LayoutParams params, int diameterPx, float normX, float normY) {
            this.view = view;
            this.params = params;
            this.diameterPx = diameterPx;
            this.normX = normX;
            this.normY = normY;
        }
    }

    private static final class OverlaySession {
        private final Context app;
        private final WindowManager windowManager;
        private final DisplayManager displayManager;
        private final Handler mainHandler = new Handler(Looper.getMainLooper());
        private final List<PinHandle> pins = new ArrayList<>();
        private final Runnable delayedReposition = this::repositionAllPins;
        private View controlBar;
        private ComponentCallbacks configListener;
        private DisplayManager.DisplayListener displayListener;
        private boolean detached;

        OverlaySession(Context app) {
            this.app = app;
            this.windowManager = app.getSystemService(WindowManager.class);
            this.displayManager = app.getSystemService(DisplayManager.class);
        }

        boolean attach() {
            if (windowManager == null) return false;
            CloverAutoService.clearPendingGestures();

            SharedPreferences prefs = DetectorSettings.get(app);
            int region = prefs.getInt(DetectorSettings.REGION, 0);
            boolean hasCustom = prefs.getBoolean(DetectorSettings.HAS_CUSTOM_PINS, false);
            float defaultScrollX = region == 2 ? AutomationCore.DEFAULT_SCROLL_BOT_X : AutomationCore.DEFAULT_SCROLL_TOP_X;
            float defaultScrollY = region == 2 ? AutomationCore.DEFAULT_SCROLL_BOT_Y : AutomationCore.DEFAULT_SCROLL_TOP_Y;

            float chatX = hasCustom ? prefs.getFloat(DetectorSettings.CHAT_PIN_X, AutomationCore.DEFAULT_CHAT_X) : AutomationCore.DEFAULT_CHAT_X;
            float chatY = hasCustom ? prefs.getFloat(DetectorSettings.CHAT_PIN_Y, AutomationCore.DEFAULT_CHAT_Y) : AutomationCore.DEFAULT_CHAT_Y;
            float scrollX = hasCustom ? prefs.getFloat(DetectorSettings.SCROLL_PIN_X, defaultScrollX) : defaultScrollX;
            float scrollY = hasCustom ? prefs.getFloat(DetectorSettings.SCROLL_PIN_Y, defaultScrollY) : defaultScrollY;
            float okX = hasCustom ? prefs.getFloat(DetectorSettings.OK_PIN_X, AutomationCore.DEFAULT_OK_X) : AutomationCore.DEFAULT_OK_X;
            float okY = hasCustom ? prefs.getFloat(DetectorSettings.OK_PIN_Y, AutomationCore.DEFAULT_OK_Y) : AutomationCore.DEFAULT_OK_Y;
            float moveX = hasCustom ? prefs.getFloat(DetectorSettings.MOVE_PIN_X, AutomationCore.DEFAULT_MOVE_X) : AutomationCore.DEFAULT_MOVE_X;
            float moveY = hasCustom ? prefs.getFloat(DetectorSettings.MOVE_PIN_Y, AutomationCore.DEFAULT_MOVE_Y) : AutomationCore.DEFAULT_MOVE_Y;
            float jumpX = hasCustom ? prefs.getFloat(DetectorSettings.AFK_PIN_X, AutomationCore.DEFAULT_AFK_X) : AutomationCore.DEFAULT_AFK_X;
            float jumpY = hasCustom ? prefs.getFloat(DetectorSettings.AFK_PIN_Y, AutomationCore.DEFAULT_AFK_Y) : AutomationCore.DEFAULT_AFK_Y;

            try {
                controlBar = buildControlBar();
                WindowManager.LayoutParams barParams = buildToolbarParams();
                windowManager.addView(controlBar, barParams);

                Point screen = displaySize();
                addPin(screen, "CHAT", 0xDD2563EB, chatX, chatY);
                addPin(screen, "SCR↑", 0xDD0D9488, scrollX, scrollY);
                addPin(screen, "OK", 0xDDD97706, okX, okY);
                addPin(screen, "MOVE", 0xDD9333EA, moveX, moveY);
                addPin(screen, "JUMP", 0xDD16A34A, jumpX, jumpY);

                configListener = new ComponentCallbacks() {
                    @Override
                    public void onConfigurationChanged(Configuration newConfig) {
                        scheduleReposition();
                    }

                    @Override
                    public void onLowMemory() {
                    }
                };
                app.registerComponentCallbacks(configListener);

                if (displayManager != null) {
                    displayListener = new DisplayManager.DisplayListener() {
                        @Override
                        public void onDisplayAdded(int displayId) {
                        }

                        @Override
                        public void onDisplayRemoved(int displayId) {
                        }

                        @Override
                        public void onDisplayChanged(int displayId) {
                            scheduleReposition();
                        }
                    };
                    displayManager.registerDisplayListener(displayListener, mainHandler);
                }

                Toast.makeText(app, "Open Roblox (landscape), drag pins onto their targets, then tap Save.", Toast.LENGTH_LONG).show();
                return true;
            } catch (RuntimeException error) {
                return false;
            }
        }

        void detach() {
            if (detached) return;
            detached = true;
            mainHandler.removeCallbacks(delayedReposition);
            if (configListener != null) {
                try {
                    app.unregisterComponentCallbacks(configListener);
                } catch (RuntimeException ignored) {
                }
                configListener = null;
            }
            if (displayManager != null && displayListener != null) {
                try {
                    displayManager.unregisterDisplayListener(displayListener);
                } catch (RuntimeException ignored) {
                }
                displayListener = null;
            }
            if (windowManager != null) {
                for (PinHandle pin : pins) {
                    try {
                        windowManager.removeView(pin.view);
                    } catch (RuntimeException ignored) {
                    }
                }
                if (controlBar != null) {
                    try {
                        windowManager.removeView(controlBar);
                    } catch (RuntimeException ignored) {
                    }
                }
            }
            pins.clear();
            controlBar = null;
        }

        private void scheduleReposition() {
            if (detached) return;
            repositionAllPins();
            mainHandler.removeCallbacks(delayedReposition);
            mainHandler.postDelayed(delayedReposition, 160L);
        }

        private View buildControlBar() {
            LinearLayout bar = new LinearLayout(app);
            bar.setOrientation(LinearLayout.HORIZONTAL);
            bar.setGravity(Gravity.CENTER_VERTICAL);
            bar.setPadding(dp(10), dp(6), dp(10), dp(6));
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(0xEE181C23);
            bg.setCornerRadius(dp(12));
            bg.setStroke(dp(1), 0xFF3A4354);
            bar.setBackground(bg);

            TextView title = new TextView(app);
            title.setText(R.string.pin_overlay_title);
            title.setTextColor(0xFFF1F3F7);
            title.setTextSize(12);
            title.setTypeface(null, Typeface.BOLD);
            LinearLayout.LayoutParams titleLp = new LinearLayout.LayoutParams(-2, -2);
            titleLp.rightMargin = dp(8);
            bar.addView(title, titleLp);

            Button saveBtn = miniButton("Save", 0xFF2563EB);
            saveBtn.setOnClickListener(v -> savePins());
            bar.addView(saveBtn, marginRight(6));

            Button resetBtn = miniButton("Reset", 0xFF4B5563);
            resetBtn.setOnClickListener(v -> resetPins());
            bar.addView(resetBtn, marginRight(6));

            Button cancelBtn = miniButton("Close", 0xFF7F1D1D);
            cancelBtn.setOnClickListener(v -> PinOverlayManager.hide());
            bar.addView(cancelBtn);
            return bar;
        }

        private void savePins() {
            if (detached || pins.size() < 5) {
                PinOverlayManager.hide();
                return;
            }
            Point screen = displaySize();
            if (screen.x <= screen.y) {
                Toast.makeText(app, "Rotate to Roblox in landscape before tapping Save.", Toast.LENGTH_SHORT).show();
                return;
            }
            PinHandle chat = pins.get(0);
            PinHandle scroll = pins.get(1);
            PinHandle ok = pins.get(2);
            PinHandle move = pins.get(3);
            PinHandle jump = pins.get(4);

            DetectorSettings.get(app).edit()
                .putBoolean(DetectorSettings.HAS_CUSTOM_PINS, true)
                .putFloat(DetectorSettings.CHAT_PIN_X, chat.normX)
                .putFloat(DetectorSettings.CHAT_PIN_Y, chat.normY)
                .putFloat(DetectorSettings.SCROLL_PIN_X, scroll.normX)
                .putFloat(DetectorSettings.SCROLL_PIN_Y, scroll.normY)
                .putFloat(DetectorSettings.OK_PIN_X, ok.normX)
                .putFloat(DetectorSettings.OK_PIN_Y, ok.normY)
                .putFloat(DetectorSettings.MOVE_PIN_X, move.normX)
                .putFloat(DetectorSettings.MOVE_PIN_Y, move.normY)
                .putFloat(DetectorSettings.AFK_PIN_X, jump.normX)
                .putFloat(DetectorSettings.AFK_PIN_Y, jump.normY)
                .apply();
            Toast.makeText(app, "Saved 5 pin positions (CHAT, SCR↑, OK, MOVE, JUMP).", Toast.LENGTH_SHORT).show();
            PinOverlayManager.hide();
        }

        private void resetPins() {
            if (detached) return;
            SharedPreferences prefs = DetectorSettings.get(app);
            prefs.edit().putBoolean(DetectorSettings.HAS_CUSTOM_PINS, false).apply();
            int region = prefs.getInt(DetectorSettings.REGION, 0);
            if (pins.size() >= 5) {
                pins.get(0).normX = AutomationCore.DEFAULT_CHAT_X;
                pins.get(0).normY = AutomationCore.DEFAULT_CHAT_Y;
                pins.get(1).normX = region == 2 ? AutomationCore.DEFAULT_SCROLL_BOT_X : AutomationCore.DEFAULT_SCROLL_TOP_X;
                pins.get(1).normY = region == 2 ? AutomationCore.DEFAULT_SCROLL_BOT_Y : AutomationCore.DEFAULT_SCROLL_TOP_Y;
                pins.get(2).normX = AutomationCore.DEFAULT_OK_X;
                pins.get(2).normY = AutomationCore.DEFAULT_OK_Y;
                pins.get(3).normX = AutomationCore.DEFAULT_MOVE_X;
                pins.get(3).normY = AutomationCore.DEFAULT_MOVE_Y;
                pins.get(4).normX = AutomationCore.DEFAULT_AFK_X;
                pins.get(4).normY = AutomationCore.DEFAULT_AFK_Y;
                repositionAllPins();
            }
            Toast.makeText(app, "Pins reset to default positions.", Toast.LENGTH_SHORT).show();
        }

        @SuppressLint("ClickableViewAccessibility")
        private void addPin(Point screen, String label, int color, float normX, float normY) {
            int diameter = dp(48);
            TextView bubble = new TextView(app);
            bubble.setText(label);
            bubble.setTextColor(Color.WHITE);
            bubble.setTextSize(11);
            bubble.setTypeface(null, Typeface.BOLD);
            bubble.setGravity(Gravity.CENTER);

            GradientDrawable circle = new GradientDrawable();
            circle.setShape(GradientDrawable.OVAL);
            circle.setColor(color);
            circle.setStroke(dp(2), Color.WHITE);
            bubble.setBackground(circle);

            WindowManager.LayoutParams lp = buildPinParams(diameter);
            lp.x = Math.round(normX * screen.x) - (diameter / 2);
            lp.y = Math.round(normY * screen.y) - (diameter / 2);

            PinHandle handle = new PinHandle(bubble, lp, diameter, normX, normY);
            bubble.setOnTouchListener(new View.OnTouchListener() {
                private float downRawX;
                private float downRawY;
                private int startX;
                private int startY;

                @Override
                public boolean onTouch(View v, MotionEvent event) {
                    if (detached || windowManager == null) return false;
                    switch (event.getActionMasked()) {
                        case MotionEvent.ACTION_DOWN:
                            downRawX = event.getRawX();
                            downRawY = event.getRawY();
                            startX = handle.params.x;
                            startY = handle.params.y;
                            return true;
                        case MotionEvent.ACTION_MOVE:
                            Point cur = displaySize();
                            int half = handle.diameterPx / 2;
                            int nextX = Math.round(startX + (event.getRawX() - downRawX));
                            int nextY = Math.round(startY + (event.getRawY() - downRawY));
                            nextX = Math.max(-half + 12, Math.min(cur.x - half - 12, nextX));
                            nextY = Math.max(-half + 12, Math.min(cur.y - half - 12, nextY));
                            handle.params.x = nextX;
                            handle.params.y = nextY;
                            if (cur.x > 0 && cur.y > 0) {
                                handle.normX = AutomationCore.clampNorm((nextX + half) / (float) cur.x);
                                handle.normY = AutomationCore.clampNorm((nextY + half) / (float) cur.y);
                            }
                            try {
                                windowManager.updateViewLayout(handle.view, handle.params);
                            } catch (RuntimeException ignored) {
                            }
                            return true;
                        case MotionEvent.ACTION_UP:
                            v.performClick();
                            return true;
                        default:
                            return false;
                    }
                }
            });

            windowManager.addView(bubble, lp);
            pins.add(handle);
        }

        private void repositionAllPins() {
            if (detached || windowManager == null) return;
            Point cur = displaySize();
            if (cur.x <= 0 || cur.y <= 0) return;
            for (PinHandle handle : pins) {
                int half = handle.diameterPx / 2;
                handle.params.x = Math.round(handle.normX * cur.x) - half;
                handle.params.y = Math.round(handle.normY * cur.y) - half;
                try {
                    windowManager.updateViewLayout(handle.view, handle.params);
                } catch (RuntimeException ignored) {
                }
            }
        }

        private WindowManager.LayoutParams buildToolbarParams() {
            WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.WRAP_CONTENT,
                WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN,
                PixelFormat.TRANSLUCENT);
            lp.gravity = Gravity.TOP | Gravity.CENTER_HORIZONTAL;
            lp.y = dp(8);
            if (Build.VERSION.SDK_INT >= 28) {
                lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            }
            return lp;
        }

        @SuppressLint("RtlHardcoded")
        private WindowManager.LayoutParams buildPinParams(int diameter) {
            // FLAG_LAYOUT_NO_LIMITS + fitInsetsTypes(0) + Gravity.LEFT ensure pin (x, y) uses exact
            // raw screen pixels from (0, 0), matching AccessibilityService.dispatchGesture() on all locales.
            WindowManager.LayoutParams lp = new WindowManager.LayoutParams(
                diameter,
                diameter,
                WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE
                    | WindowManager.LayoutParams.FLAG_LAYOUT_IN_SCREEN
                    | WindowManager.LayoutParams.FLAG_LAYOUT_NO_LIMITS,
                PixelFormat.TRANSLUCENT);
            lp.gravity = Gravity.TOP | Gravity.LEFT;
            if (Build.VERSION.SDK_INT >= 30) {
                lp.setFitInsetsTypes(0);
                lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS;
            } else if (Build.VERSION.SDK_INT >= 28) {
                lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            }
            return lp;
        }

        private Button miniButton(String text, int color) {
            Button btn = new Button(app);
            btn.setAllCaps(false);
            btn.setText(text);
            btn.setTextSize(12);
            btn.setTextColor(Color.WHITE);
            btn.setMinWidth(0);
            btn.setMinimumWidth(0);
            btn.setMinHeight(dp(34));
            btn.setMinimumHeight(dp(34));
            btn.setPadding(dp(10), dp(4), dp(10), dp(4));
            GradientDrawable bg = new GradientDrawable();
            bg.setColor(color);
            bg.setCornerRadius(dp(8));
            btn.setBackground(bg);
            return btn;
        }

        private LinearLayout.LayoutParams marginRight(int dpRight) {
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-2, -2);
            lp.rightMargin = dp(dpRight);
            return lp;
        }

        private int dp(int value) {
            return Math.round(value * app.getResources().getDisplayMetrics().density);
        }

        @SuppressWarnings("deprecation")
        private Point displaySize() {
            if (windowManager == null) return new Point(0, 0);
            if (Build.VERSION.SDK_INT >= 30) {
                Rect bounds = windowManager.getMaximumWindowMetrics().getBounds();
                return new Point(bounds.width(), bounds.height());
            }
            Point size = new Point();
            windowManager.getDefaultDisplay().getRealSize(size);
            return size;
        }
    }

    private PinOverlayManager() {}
}
