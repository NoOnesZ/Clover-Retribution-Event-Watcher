# Clover Event Detector for Android

The standalone Android detector uses the screen-sharing permission to scan landscape Clover Retribution chat about every three seconds, paired with an optional zero-root **Accessibility Service** (`CloverAutoService`) that replaces external Auto Clicker apps strictly while Roblox is in the foreground (landscape):

- **Hover-First Auto-Scroll & 2-Stage Chat Wake:** Taps inside the upper chat area first to un-fade Roblox's auto-hiding chat, pauses ~280ms, then swipes down to the latest event (`6s / 10s / 15s / 20s / 30s`) and triggers an immediate OCR scan while chat is brightly visible. Only taps the top-left Chat icon if hover+scroll still finds chat closed (preventing accidental chat close).
- **Smart Failed-to-Teleport Dismiss (OCR):** Scans the center dialog for Roblox *"Teleport Failed / Error Code: 773 / Maturity / Restricted"* popups and taps the exact OCR-detected **Ok** button (with calibrated pin fallback, never tapping *Leave*).
- **Movement-Combo Anti-AFK (Clover Retribution Mobile):** Executes balanced, non-drifting multi-step movement combos (virtual thumbstick walk out + jump + symmetric walk back + reversible camera pan, cycling 4 patterns across 3 selectable modes every `3m / 5m / 8m / 12m / 15m`) and immediately yields if the user touches the screen.
- **Optional Floating Calibration Overlay:** Drag 5 pins (`CHAT`, `SCR↑`, `OK`, `MOVE`, `JUMP`) right on top of landscape Roblox to match any phone or cloud-phone resolution.

1. Install the APK on Android 8.0 or newer.
2. Open **Clover Event Detector**, optionally add and test your Discord webhook.
3. Under **Automation & Anti-AFK**, tap **Enable Touch Service (Accessibility)** (on Android 13+, first enable *Allow restricted settings* in App Info `⋮` menu if locked) and optionally tap **Adjust Screen Pins (Overlay)** to calibrate pin positions over landscape Roblox.
4. Tap **Start monitoring** and approve Android's screen-capture prompt. Open Clover in landscape.

To rotate your server code, open **Private server**, enter the new code and tap **Save code**. The next alert uses the saved code even if capture is already running. Save an empty field to leave the code out of future alerts.

## Updates

From version 1.6.5 on, the app looks for a new version on GitHub when it opens. Tap **Update** to download it, then confirm it in the Android window. The first time, Android asks you to allow "Install unknown apps" for this app. Your settings stay.

## Build and verification

Use JDK 17 or newer, Gradle 8.11.1, and the Android 35 SDK. Set ANDROID_HOME to that SDK and run:

    gradle :app:assembleDebug :app:lintDebug

The APK is at app/build/outputs/apk/debug/app-debug.apk. Run the :app:assembleDebugAndroidTest task to build the device-side OCR smoke test.
