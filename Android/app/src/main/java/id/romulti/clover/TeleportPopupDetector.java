package id.romulti.clover;

import java.util.List;
import java.util.Locale;
import java.util.regex.Pattern;

/**
 * Pure-Java detector for Roblox mobile "Failed to Teleport" / maturity restriction modals.
 * Identifies the modal from center-screen OCR lines and extracts exact normalized coordinates
 * of the "OK" dismiss button when readable (never tapping "Leave").
 */
final class TeleportPopupDetector {
    private static final Pattern NON_ALNUM = Pattern.compile("[^a-z0-9]+");

    private static final String[] POPUP_PHRASES = {
        "teleport failed",
        "failed to teleport",
        "unable to teleport",
        "cannot teleport",
        "teleport error",
        "teleport was rejected",
        "teleport restricted",
        "attempting to teleport",
        "attempted to teleport",
        "place that is restricted",
        "content maturity",
        "maturity level",
        "maturity rating",
        "age restricted",
        "age guideline",
        "restricted experience",
        "restricted place",
        "not authorized to join",
        "no permission to join",
        "permission to join",
        "error code 773",
        "error code 772",
        "error code 771",
        "error code 770",
        "error code 769",
        "error code 524"
    };

    static final class PopupMatch {
        final boolean detected;
        final String reason;
        final boolean hasButtonCoordinates;
        final float buttonNormX;
        final float buttonNormY;

        PopupMatch(boolean detected, String reason, boolean hasButtonCoordinates, float buttonNormX, float buttonNormY) {
            this.detected = detected;
            this.reason = reason;
            this.hasButtonCoordinates = hasButtonCoordinates;
            this.buttonNormX = buttonNormX;
            this.buttonNormY = buttonNormY;
        }

        static PopupMatch none() {
            return new PopupMatch(false, "", false, 0f, 0f);
        }
    }

    /**
     * Scans raw OCR lines from a center-screen crop of size (cropW, cropH) located at (originX, originY)
     * inside a full frame of (frameW, frameH). Crop coordinates in RawLine/RawWord are scaled by cropScale.
     */
    static PopupMatch detect(
            List<OcrTextCore.RawLine> rawLines,
            int originX,
            int originY,
            float cropScale,
            int frameW,
            int frameH) {
        if (rawLines == null || rawLines.isEmpty() || frameW <= 0 || frameH <= 0 || cropScale <= 0f) {
            return PopupMatch.none();
        }

        StringBuilder allText = new StringBuilder();
        for (OcrTextCore.RawLine line : rawLines) {
            if (line == null || line.text == null) continue;
            if (allText.length() > 0) allText.append(' ');
            allText.append(line.text);
        }

        String normalized = normalize(allText.toString());
        if (normalized.isEmpty()) return PopupMatch.none();

        String matchedReason = matchTeleportReason(normalized);
        if (matchedReason == null) {
            return PopupMatch.none();
        }

        // Guard against full disconnect modals (e.g. Error 277 / 278 / 279 with Leave + Reconnect)
        // when no explicit teleport failure text is present.
        if (normalized.contains("disconnected") && !normalized.contains("teleport")) {
            return PopupMatch.none();
        }

        // Locate the "OK" / "Close" / "Dismiss" button in the modal (preferring lowest matching Y).
        float bestNormX = 0f;
        float bestNormY = -1f;

        for (OcrTextCore.RawLine line : rawLines) {
            if (line == null) continue;
            if (line.words != null && !line.words.isEmpty()) {
                for (OcrTextCore.RawWord word : line.words) {
                    if (isDismissButtonToken(word.text)) {
                        float cx = (originX + ((word.left + word.right) * 0.5f) / cropScale) / (float) frameW;
                        float cy = (originY + ((word.top + word.bottom) * 0.5f) / cropScale) / (float) frameH;
                        if (isPlausibleModalButton(cx, cy) && cy > bestNormY) {
                            bestNormX = cx;
                            bestNormY = cy;
                        }
                    }
                }
            }
            if (isDismissButtonToken(line.text)) {
                float cx = (originX + ((line.left + line.right) * 0.5f) / cropScale) / (float) frameW;
                float cy = (originY + ((line.top + line.bottom) * 0.5f) / cropScale) / (float) frameH;
                if (isPlausibleModalButton(cx, cy) && cy > bestNormY) {
                    bestNormX = cx;
                    bestNormY = cy;
                }
            }
        }

        if (bestNormY > 0f) {
            return new PopupMatch(true, matchedReason, true,
                AutomationCore.clampNorm(bestNormX), AutomationCore.clampNorm(bestNormY));
        }
        return new PopupMatch(true, matchedReason, false, 0f, 0f);
    }

    private static String matchTeleportReason(String normalized) {
        for (String phrase : POPUP_PHRASES) {
            if (normalized.contains(phrase)) {
                return phrase;
            }
        }
        // Handle OCR splitting "Failed" and "teleport" across lines with minor typos
        if (normalized.contains("teleport") && (normalized.contains("fail") || normalized.contains("error")
                || normalized.contains("unable") || normalized.contains("restrict") || normalized.contains("matur"))) {
            return "failed to teleport";
        }
        if (normalized.contains("maturity") && (normalized.contains("minimal") || normalized.contains("minimum")
                || normalized.contains("restrict") || normalized.contains("experience") || normalized.contains("setting"))) {
            return "maturity restriction";
        }
        return null;
    }

    private static boolean isDismissButtonToken(String text) {
        String norm = normalize(text);
        if (norm.isEmpty()) return false;
        // Explicitly never match Leave / Reconnect buttons
        if (norm.contains("leave") || norm.contains("reconnect") || norm.contains("keluar")) return false;
        return norm.equals("ok") || norm.equals("okay") || norm.equals("oke")
            || norm.equals("0k") || norm.equals("close") || norm.equals("dismiss") || norm.equals("tutup");
    }

    private static boolean isPlausibleModalButton(float normX, float normY) {
        return normX >= 0.22f && normX <= 0.78f && normY >= 0.35f && normY <= 0.85f;
    }

    private static String normalize(String text) {
        if (text == null) return "";
        String collapsed = NON_ALNUM.matcher(text.toLowerCase(Locale.US)).replaceAll(" ").trim();
        return collapsed;
    }

    private TeleportPopupDetector() {}
}
