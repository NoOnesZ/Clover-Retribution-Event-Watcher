import id.romulti.clover.ReleaseFinder;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.security.MessageDigest;
import java.util.Random;
import java.util.regex.Pattern;

/** Finding and saving a newer version. */
public final class UpdateChecks {
    private static final String REPO = "NoOnesZ/Clover-Retribution-Event-Watcher";
    private static final Pattern NAME = Pattern.compile("Clover-Event-Detector-Android-v?([0-9]+(?:\\.[0-9]+){1,3})\\.apk");
    private static final String SHA = "ab".repeat(32);

    private static void check(boolean ok, Object what) {
        if (!ok) throw new AssertionError(String.valueOf(what));
    }

    private static String asset(String name, String tag, String more) {
        return "{\"name\":\"" + name + "\",\"size\":105857,\"digest\":\"sha256:" + SHA + "\",\"browser_download_url\":\"https://github.com/" + REPO
                + "/releases/download/" + tag + "/" + name + "\"" + more + "}";
    }

    private static String release(String tag, String more, String... assets) {
        return "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"body\":\"* \\\"quoted\\\" \\u2014 {[text]}\\r\\n\",\"assets\":["
                + String.join(",", assets) + "]" + more + "}";
    }

    private static String version(String... releases) {
        ReleaseFinder.Apk apk = ReleaseFinder.newest("[" + String.join(", ", releases) + "]", REPO, NAME);
        return apk == null ? "none" : apk.version;
    }

    private static boolean refused(byte[] sent, ReleaseFinder.Apk apk, File to) {
        try {
            ReleaseFinder.save(new ByteArrayInputStream(sent), to, apk, p -> {});
            return false;
        } catch (IOException ex) {
            return !to.exists();
        }
    }

    public static void main(String[] args) throws Exception {
        String windows = release("v1.9.0", "", asset("README.txt", "v1.9.0", ""), asset("CloverEventWatcher-Extension-1.9.0.zip", "v1.9.0", ""));
        String old = release("android-v1.0.2", "", asset("Clover-Event-Detector-Android-1.0.2.apk", "android-v1.0.2", ""));
        String nine = release("android-v1.9.0", "", asset("Clover-Event-Detector-Android-1.9.0.apk", "android-v1.9.0", ""));
        String ten = release("android-v1.10.0", ",\"id\":-1.5e3,\"x\":null", asset("Clover-Event-Detector-Android-v1.10.0.apk", "android-v1.10.0", ",\"y\":[[],{}]"));
        check(version(windows, old).equals("1.0.2"), "a Windows release counted: " + version(windows, old));
        check(version(old, ten, nine).equals("1.10.0"), "newest: " + version(old, ten, nine));
        check(version(windows).equals("none") && version().equals("none"), "nothing to find");
        check(version(old, ten.replace("\"prerelease\":false", "\"prerelease\":true")).equals("1.0.2"), "a test version counted");
        check(version(old, ten.replace("\"draft\":false", "\"draft\":true")).equals("1.0.2"), "a draft counted");
        check(version(old, ten.replace("github.com/" + REPO, "github.com/Somebody/Clover")).equals("1.0.2"), "another repository counted");
        check(version(old, ten.replace("https://", "http://")).equals("1.0.2"), "an open connection counted");
        check(version(old, ten.replace("sha256:" + SHA, "")).equals("1.0.2"), "a file without a fingerprint counted");
        check(version(old, ten.replace("105857", "999999999999")).equals("1.0.2"), "a huge file counted");
        for (String broken : new String[]{null, "", "{}", "[", "[{", "[{\"assets\":[{\"name\":", "{\"message\":\"API rate limit exceeded\"}", "[[[[", "[nope]", "[\"a\\u12\"", "[".repeat(100000)})
            check(ReleaseFinder.newest(broken, REPO, NAME) == null, "broken text: " + broken);
        for (int i = 0; i < ten.length(); i++) ReleaseFinder.newest("[" + ten.substring(0, i), REPO, NAME); // a cut answer must not crash

        check(ReleaseFinder.compare("1.2.0", "1.2") == 0 && ReleaseFinder.compare("1.2.1", "1.2") > 0 && ReleaseFinder.compare("1.9", "1.10") < 0
                && ReleaseFinder.compare("2.0", "1.99.99") > 0 && ReleaseFinder.compare("0", "1.0.2") < 0, "comparing versions");

        byte[] file = new byte[200000];
        new Random(1).nextBytes(file);
        StringBuilder hex = new StringBuilder();
        for (byte b : MessageDigest.getInstance("SHA-256").digest(file)) hex.append(String.format("%02x", b & 0xFF));
        ReleaseFinder.Apk apk = ReleaseFinder.newest("[" + ten.replace(SHA, hex).replace("105857", "200000") + "]", REPO, NAME);
        check(apk != null && apk.size == 200000 && apk.sha256.contentEquals(hex) && apk.url.endsWith("/android-v1.10.0/Clover-Event-Detector-Android-v1.10.0.apk"), "what was found");
        File to = Files.createTempFile("update", ".apk").toFile();
        int[] last = {-1};
        ReleaseFinder.save(new ByteArrayInputStream(file), to, apk, p -> {
            check(p > last[0], "progress went back");
            last[0] = p;
        });
        check(last[0] == 100 && java.util.Arrays.equals(Files.readAllBytes(to.toPath()), file), "saved file");
        byte[] changed = file.clone();
        changed[150000] ^= 1;
        check(refused(changed, apk, to), "a changed file was kept");
        check(refused(java.util.Arrays.copyOf(file, 199999), apk, to), "a cut file was kept");
        check(refused(java.util.Arrays.copyOf(file, 200001), apk, to), "a longer file was kept");
        to.delete();
        System.out.println("=== UpdateChecks: passed ===");
    }
}
