package id.romulti.clover;

import android.content.Context;
import android.content.SharedPreferences;

final class DetectorSettings {
    static final String WEBHOOK = "webhook";
    static final String PRIVATE_SERVER = "private_server_code";
    static final String DISCORD_USER_ID = "discord_user_id";
    static final String REGION = "region";
    static final String COMMON = "common";
    static final String STATUS = "status";
    static final String LAST_EVENT = "last_event";
    static final String DELIVERY = "delivery";

    // Automation & Anti-AFK settings (v1.6.0+)
    static final String AUTO_OPEN_CHAT = "auto_open_chat";
    static final String AUTO_HOVER_BEFORE_SCROLL = "auto_hover_before_scroll";
    static final String AUTO_SCROLL_CHAT = "auto_scroll_chat";
    static final String SCROLL_INTERVAL_SEC = "scroll_interval_sec";
    static final String AUTO_DISMISS_TELEPORT = "auto_dismiss_teleport";
    static final String ANTI_AFK_ENABLED = "anti_afk_enabled";
    static final String ANTI_AFK_MODE = "anti_afk_mode";
    static final String ANTI_AFK_INTERVAL_MIN = "anti_afk_interval_min";
    static final String AUTO_STATUS = "auto_status";
    static final String SERVICE_CONNECTED = "auto_service_connected";

    // Optional calibrated landscape normalized pins (0.0 .. 1.0)
    static final String HAS_CUSTOM_PINS = "has_custom_pins";
    static final String CHAT_PIN_X = "chat_pin_x";
    static final String CHAT_PIN_Y = "chat_pin_y";
    static final String SCROLL_PIN_X = "scroll_pin_x";
    static final String SCROLL_PIN_Y = "scroll_pin_y";
    static final String OK_PIN_X = "ok_pin_x";
    static final String OK_PIN_Y = "ok_pin_y";
    static final String MOVE_PIN_X = "move_pin_x";
    static final String MOVE_PIN_Y = "move_pin_y";
    // Reuses existing AFK_PIN_X/Y keys for the bottom-right Jump button pin (backward compatible)
    static final String AFK_PIN_X = "afk_pin_x";
    static final String AFK_PIN_Y = "afk_pin_y";

    static SharedPreferences get(Context context) {
        return context.getSharedPreferences("detector", Context.MODE_PRIVATE);
    }

    static AutomationCore.NormPoint getChatPin(SharedPreferences prefs) {
        if (prefs.getBoolean(HAS_CUSTOM_PINS, false)) {
            return new AutomationCore.NormPoint(
                prefs.getFloat(CHAT_PIN_X, AutomationCore.DEFAULT_CHAT_X),
                prefs.getFloat(CHAT_PIN_Y, AutomationCore.DEFAULT_CHAT_Y));
        }
        return new AutomationCore.NormPoint(AutomationCore.DEFAULT_CHAT_X, AutomationCore.DEFAULT_CHAT_Y);
    }

    static AutomationCore.NormPoint getOkPin(SharedPreferences prefs) {
        if (prefs.getBoolean(HAS_CUSTOM_PINS, false)) {
            return new AutomationCore.NormPoint(
                prefs.getFloat(OK_PIN_X, AutomationCore.DEFAULT_OK_X),
                prefs.getFloat(OK_PIN_Y, AutomationCore.DEFAULT_OK_Y));
        }
        return new AutomationCore.NormPoint(AutomationCore.DEFAULT_OK_X, AutomationCore.DEFAULT_OK_Y);
    }

    static AutomationCore.NormPoint getMovePin(SharedPreferences prefs) {
        if (prefs.getBoolean(HAS_CUSTOM_PINS, false)) {
            return new AutomationCore.NormPoint(
                prefs.getFloat(MOVE_PIN_X, AutomationCore.DEFAULT_MOVE_X),
                prefs.getFloat(MOVE_PIN_Y, AutomationCore.DEFAULT_MOVE_Y));
        }
        return new AutomationCore.NormPoint(AutomationCore.DEFAULT_MOVE_X, AutomationCore.DEFAULT_MOVE_Y);
    }

    static AutomationCore.NormPoint getJumpPin(SharedPreferences prefs) {
        if (prefs.getBoolean(HAS_CUSTOM_PINS, false)) {
            return new AutomationCore.NormPoint(
                prefs.getFloat(AFK_PIN_X, AutomationCore.DEFAULT_AFK_X),
                prefs.getFloat(AFK_PIN_Y, AutomationCore.DEFAULT_AFK_Y));
        }
        return new AutomationCore.NormPoint(AutomationCore.DEFAULT_AFK_X, AutomationCore.DEFAULT_AFK_Y);
    }

    private DetectorSettings() {}
}
