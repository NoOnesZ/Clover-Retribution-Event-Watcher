package id.romulti.clover;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Rect;

import com.google.mlkit.vision.text.Text;

import java.util.ArrayList;
import java.util.List;

/**
 * Android Bitmap + ML Kit bridge for the low-resolution multi-pass chat OCR pipeline.
 */
final class AndroidOcrPipeline {
    static final class BandPasses {
        // Keep the small crop while ML Kit reads one upscaled pass at a time.
        // Both screen regions still come from exactly the same frame.
        private final Bitmap crop;
        private int[] pixels;
        final int rawCropWidth;
        final int originY;
        final String bandTag;
        final int pad = OcrTextCore.PAD_PX;
        int scale;

        BandPasses(Bitmap crop, int originY, String bandTag) {
            this.crop = crop;
            this.rawCropWidth = crop.getWidth();
            this.originY = originY;
            this.bandTag = bandTag;
        }

        Bitmap render(int pass, boolean lowMemory) {
            int w = rawCropWidth, h = crop.getHeight();
            if (pixels == null) {
                pixels = new int[w * h];
                crop.getPixels(pixels, 0, w, 0, 0, w, h);
            }
            scale = OcrTextCore.passScale(OcrTextCore.computeUpscaleFactor(w, h), lowMemory);
            if (pass == 1) return buildCleanUpscaled(crop, pixels, scale, pad);
            if (pass == 2) return buildUpscaledFromPixels(
                OcrTextCore.isolateOutlinedChatPixels(pixels, w, h), w, h, scale, pad, w);
            int[] mask = pass == 3 ? OcrTextCore.isolatePurpleEventPixels(pixels, w, h)
                : OcrTextCore.isolatePriorityAccentPixels(pixels, w, h);
            int width = OcrTextCore.colorWidth(mask, w, h);
            if (width == 0) return null;
            scale = OcrTextCore.passScale(OcrTextCore.colorScale(width, h), lowMemory);
            return buildUpscaledFromPixels(mask, width, h, scale, pad, w);
        }

        void recycle() {
            pixels = null;
            if (!crop.isRecycled()) crop.recycle();
        }
    }

    static final class ModalCrop {
        final Bitmap bitmap;
        final int originX;
        final int originY;
        final float scale;
        final int frameWidth;
        final int frameHeight;

        ModalCrop(Bitmap bitmap, int originX, int originY, float scale, int frameWidth, int frameHeight) {
            this.bitmap = bitmap;
            this.originX = originX;
            this.originY = originY;
            this.scale = scale;
            this.frameWidth = frameWidth;
            this.frameHeight = frameHeight;
        }

        boolean isUsable() {
            return bitmap != null && !bitmap.isRecycled();
        }

        void recycle() {
            if (bitmap != null && !bitmap.isRecycled()) bitmap.recycle();
        }
    }

    static ModalCrop prepareCenterModalCrop(Bitmap frame, int frameWidth, int frameHeight) {
        if (frame == null || frameWidth < 64 || frameHeight < 64) return null;
        int x = Math.max(0, (int) Math.floor(frameWidth * 0.18));
        int y = Math.max(0, (int) Math.floor(frameHeight * 0.16));
        int right = Math.min(frameWidth, (int) Math.ceil(frameWidth * 0.82));
        int bottom = Math.min(frameHeight, (int) Math.ceil(frameHeight * 0.84));
        int w = Math.max(1, right - x);
        int h = Math.max(1, bottom - y);

        Bitmap raw = Bitmap.createBitmap(frame, x, y, w, h);
        try {
            if (w <= 720) {
                return new ModalCrop(raw, x, y, 1.0f, frameWidth, frameHeight);
            }
            float scale = 720.0f / (float) w;
            int dstW = Math.max(2, Math.round(w * scale));
            int dstH = Math.max(2, Math.round(h * scale));
            Bitmap scaled = Bitmap.createScaledBitmap(raw, dstW, dstH, true);
            if (scaled != raw) raw.recycle();
            return new ModalCrop(scaled, x, y, scale, frameWidth, frameHeight);
        } catch (RuntimeException | Error failure) {
            if (!raw.isRecycled()) raw.recycle();
            throw failure;
        }
    }

    static BandPasses prepareBandPasses(Bitmap frame, int frameWidth, int frameHeight, boolean top) {
        int y = top ? 0 : (int) (frameHeight * 0.48);
        int bottom = top ? (int) (frameHeight * 0.52) : frameHeight;
        double widthRatio = frameWidth <= 1400 ? 0.78 : 0.72;
        int cropWidth = Math.max(1, Math.min(frameWidth, (int) Math.round(frameWidth * widthRatio)));
        int cropHeight = Math.max(1, Math.min(frameHeight - y, bottom - y));

        return new BandPasses(Bitmap.createBitmap(frame, 0, y, cropWidth, cropHeight), y, top ? "top" : "bot");
    }

    private static Bitmap buildCleanUpscaled(Bitmap rawCrop, int[] rawPixels, int scale, int pad) {
        int w = rawCrop.getWidth();
        int h = rawCrop.getHeight();
        int dstW = (w * scale) + (pad * 2);
        int dstH = (h * scale) + (pad * 2);

        Bitmap source = rawCrop;
        Bitmap sharpened = null;
        Bitmap canvasBmp = null;
        try {
            if (scale >= 2 && w >= 3 && h >= 3) {
                // Pre-upscale sharpening restores 1px low-res strokes cleanly without ringing
                // and runs on the compact raw crop (up to 16x fewer pixels than post-upscale).
                float amount = scale >= 3 ? 0.22f : 0.14f;
                int[] sharpPixels = OcrTextCore.sharpenPixels(rawPixels, w, h, amount);
                sharpened = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
                sharpened.setPixels(sharpPixels, 0, w, 0, 0, w, h);
                source = sharpened;
            }

            canvasBmp = Bitmap.createBitmap(dstW, dstH, Bitmap.Config.ARGB_8888);
            Canvas canvas = new Canvas(canvasBmp);
            canvas.drawColor(0xFF1C1C22);
            Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
            canvas.drawBitmap(
                source,
                new Rect(0, 0, w, h),
                new Rect(pad, pad, pad + w * scale, pad + h * scale),
                paint);
            return canvasBmp;
        } catch (RuntimeException | Error failure) {
            if (canvasBmp != null && !canvasBmp.isRecycled()) canvasBmp.recycle();
            throw failure;
        } finally {
            if (sharpened != null && !sharpened.isRecycled()) sharpened.recycle();
        }
    }

    private static Bitmap buildUpscaledFromPixels(int[] isoPixels, int w, int h, int scale, int pad, int stride) {
        Bitmap isolated = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        Bitmap upscaled = null;
        try {
            isolated.setPixels(isoPixels, 0, stride, 0, 0, w, h);
            int dstW = (w * scale) + (pad * 2);
            int dstH = (h * scale) + (pad * 2);
            upscaled = Bitmap.createBitmap(dstW, dstH, Bitmap.Config.ARGB_8888);
            Canvas canvas = new Canvas(upscaled);
            canvas.drawColor(0xFFFFFFFF);
            Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG | Paint.DITHER_FLAG);
            canvas.drawBitmap(
                isolated,
                new Rect(0, 0, w, h),
                new Rect(pad, pad, pad + w * scale, pad + h * scale),
                paint);
            return upscaled;
        } catch (RuntimeException | Error failure) {
            if (upscaled != null && !upscaled.isRecycled()) upscaled.recycle();
            throw failure;
        } finally {
            isolated.recycle();
        }
    }

    static List<OcrTextCore.PositionedLine> extractPositionedLines(
            Text text, String passTag, int scale, int pad, int rawCropWidth) {
        return extractPositionedLines(text, passTag, scale, pad, rawCropWidth, 0);
    }

    static List<OcrTextCore.RawLine> extractRawLines(Text text) {
        List<OcrTextCore.RawLine> rawLines = new ArrayList<>();
        if (text != null) {
            for (Text.TextBlock block : text.getTextBlocks()) {
                for (Text.Line line : block.getLines()) {
                    Rect box = line.getBoundingBox();
                    if (box == null) continue;
                    List<OcrTextCore.RawWord> words = new ArrayList<>();
                    for (Text.Element element : line.getElements()) {
                        Rect eBox = element.getBoundingBox();
                        if (eBox == null) continue;
                        words.add(new OcrTextCore.RawWord(
                            eBox.left, eBox.top, eBox.right, eBox.bottom, element.getText()));
                    }
                    rawLines.add(new OcrTextCore.RawLine(
                        box.left, box.top, box.right, box.bottom, line.getText(), words));
                }
            }
        }
        return rawLines;
    }

    static List<OcrTextCore.PositionedLine> extractPositionedLines(
            Text text, String passTag, int scale, int pad, int rawCropWidth, int originY) {
        return OcrTextCore.filterAndNormalizeLines(extractRawLines(text), passTag, scale, pad, rawCropWidth, originY);
    }

    private AndroidOcrPipeline() {}
}
