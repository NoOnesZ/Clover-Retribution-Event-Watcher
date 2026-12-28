package id.romulti.clover;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.function.IntConsumer;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * Finds the newest APK in GitHub's list of releases, and saves it only when it is exactly the file that GitHub names.
 * The repository also holds releases for Windows, so the version is taken from the name of the APK and not from the tag.
 */
public final class ReleaseFinder {
    /** One APK that can be downloaded. */
    public static final class Apk {
        public final String version, url, sha256;
        public final long size;

        Apk(String version, String url, String sha256, long size) {
            this.version = version;
            this.url = url;
            this.sha256 = sha256;
            this.size = size;
        }
    }

    private static final long LARGEST = 200L << 20;

    private ReleaseFinder() {}

    /** The newest APK whose name fits (group 1 is the version), or null. */
    public static Apk newest(String json, String repo, Pattern name) {
        Object list = new Json(json).value();
        Apk best = null;
        if (!(list instanceof List)) return null;
        for (Object release : (List<?>) list) {
            if (!(release instanceof Map)) continue;
            Map<?, ?> r = (Map<?, ?>) release;
            if (!Boolean.FALSE.equals(r.get("draft")) || !Boolean.FALSE.equals(r.get("prerelease")) || !(r.get("assets") instanceof List)) continue;
            for (Object asset : (List<?>) r.get("assets")) {
                if (!(asset instanceof Map)) continue;
                Map<?, ?> a = (Map<?, ?>) asset;
                Matcher m = name.matcher(String.valueOf(a.get("name")));
                String url = String.valueOf(a.get("browser_download_url")), digest = String.valueOf(a.get("digest")).toLowerCase(Locale.US);
                long size = a.get("size") instanceof Double ? ((Double) a.get("size")).longValue() : 0;
                if (!m.matches() || size <= 0 || size > LARGEST || !digest.matches("sha256:[0-9a-f]{64}")
                        || !url.startsWith("https://github.com/" + repo + "/releases/download/")) continue;
                if (best == null || compare(m.group(1), best.version) > 0) best = new Apk(m.group(1), url, digest.substring(7), size);
            }
        }
        return best;
    }

    /** Compares versions by their numbers, so 1.10.0 is newer than 1.9.0. */
    public static int compare(String a, String b) {
        String[] x = a.split("\\."), y = b.split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int d = Long.compare(i < x.length ? number(x[i]) : 0, i < y.length ? number(y[i]) : 0);
            if (d != 0) return d;
        }
        return 0;
    }

    private static long number(String part) {
        String digits = part.replaceAll("\\D.*", "");
        return digits.isEmpty() || digits.length() > 9 ? 0 : Long.parseLong(digits);
    }

    /** Writes the download into a file. Anything else than the announced file is deleted again. */
    public static void save(InputStream in, File to, Apk apk, IntConsumer percent) throws IOException {
        boolean ok = false;
        try (FileOutputStream out = new FileOutputStream(to)) {
            MessageDigest sha = MessageDigest.getInstance("SHA-256");
            byte[] buf = new byte[1 << 16];
            long got = 0;
            int told = -1;
            for (int n; (n = in.read(buf)) > 0; ) {
                got += n;
                if (got > apk.size) throw new IOException("The file is larger than announced");
                out.write(buf, 0, n);
                sha.update(buf, 0, n);
                int now = (int) (got * 100 / apk.size);
                if (now != told) percent.accept(told = now);
            }
            StringBuilder hex = new StringBuilder();
            for (byte b : sha.digest()) hex.append(String.format(Locale.US, "%02x", b & 0xFF));
            if (got != apk.size) throw new IOException("The download is incomplete");
            if (!hex.toString().equals(apk.sha256)) throw new IOException("The file is damaged");
            ok = true;
        } catch (NoSuchAlgorithmException ex) {
            throw new IOException(ex);
        } finally {
            if (!ok && !to.delete()) to.deleteOnExit();
        }
    }

    // Just enough JSON for GitHub's answer: Map, List, String, Double, Boolean or null. Broken text gives null.
    private static final class Json {
        private final String s;
        private int at, depth;

        Json(String s) {
            this.s = s == null ? "" : s;
        }

        private char next() {
            while (at < s.length() && s.charAt(at) <= ' ') at++;
            return at < s.length() ? s.charAt(at) : 0;
        }

        Object value() {
            char c = next();
            if (c == '"') return string();
            if (c == '{' || c == '[') {
                if (++depth > 40) {
                    at = s.length();
                    return null;
                }
                Object all = c == '{' ? object() : array();
                depth--;
                return all;
            }
            int from = at;
            while (at < s.length() && "+-.0123456789abcdefghijklmnopqrstuvwxyzE".indexOf(s.charAt(at)) >= 0) at++;
            String word = s.substring(from, at);
            if (word.isEmpty()) at = s.length();
            if (word.equals("true")) return Boolean.TRUE;
            if (word.equals("false")) return Boolean.FALSE;
            try {
                return word.isEmpty() || word.equals("null") ? null : (Object) Double.valueOf(word);
            } catch (NumberFormatException ex) {
                at = s.length();
                return null;
            }
        }

        private Map<String, Object> object() {
            Map<String, Object> all = new LinkedHashMap<>();
            at++;
            while (next() == '"') {
                String key = string();
                if (next() != ':') break;
                at++;
                all.put(key, value());
                if (next() != ',') break;
                at++;
            }
            if (next() == '}') at++;
            else at = s.length();
            return all;
        }

        private List<Object> array() {
            List<Object> all = new ArrayList<>();
            at++;
            while (next() != ']' && next() != 0) {
                all.add(value());
                if (next() != ',') break;
                at++;
            }
            if (next() == ']') at++;
            else at = s.length();
            return all;
        }

        private String string() {
            StringBuilder text = new StringBuilder();
            at++;
            while (at < s.length() && s.charAt(at) != '"') {
                char c = s.charAt(at++);
                if (c == '\\' && at < s.length()) {
                    c = s.charAt(at++);
                    if (c == 'u' && at + 4 <= s.length()) {
                        try {
                            c = (char) Integer.parseInt(s.substring(at, at + 4), 16);
                        } catch (NumberFormatException ex) {
                            c = '?';
                        }
                        at += 4;
                    } else c = c == 'n' ? '\n' : c == 't' ? '\t' : c == 'r' ? '\r' : c;
                }
                text.append(c);
            }
            at++;
            return text.toString();
        }
    }
}
