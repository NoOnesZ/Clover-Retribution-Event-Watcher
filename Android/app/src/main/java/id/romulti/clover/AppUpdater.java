package id.romulti.clover;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.provider.Settings;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.regex.Pattern;

/**
 * Looks for a newer version on GitHub, downloads it and hands it to Android's installer, where the owner confirms it.
 * Android itself only installs it over this app when it is signed with the same key.
 */
public final class AppUpdater extends BroadcastReceiver {
    private static final String REPO = "NoOnesZ/Clover-Retribution-Event-Watcher";
    private static final Pattern APK_NAME = Pattern.compile("Clover-Event-Detector-Android-v?([0-9]+(?:\\.[0-9]+){1,3})\\.apk");
    private static final long CHECK_AGAIN_MS = 60 * 60 * 1000L;

    private enum Step { IDLE, CHECKING, NEWEST, FOUND, LOADING, CONFIRM, FAILED }

    private static final Handler MAIN = new Handler(Looper.getMainLooper());
    // All of this is only touched on the main thread.
    private static Step step = Step.IDLE;
    private static ReleaseFinder.Apk apk;
    private static String problem = "";
    private static int percent;
    private static long checkedAt;
    private static boolean goOnAfterSettings;
    private static Runnable listener;

    public static void setListener(Runnable changed) {
        listener = changed;
    }

    private static void go(Step next) {
        step = next;
        if (listener != null) listener.run();
    }

    private static void fail(String text) {
        problem = text;
        go(Step.FAILED);
    }

    // ---- What the screen shows ----

    /** There is a newer version, so the card with the button is shown. */
    public static boolean hasUpdate() {
        return apk != null;
    }

    public static boolean isBusy() {
        return step == Step.CHECKING || step == Step.LOADING;
    }

    public static String title() {
        return apk == null ? "" : "Version " + apk.version + " is ready";
    }

    public static String detail() {
        if (step == Step.LOADING) return "Downloading… " + percent + "%";
        if (step == Step.CONFIRM) return "Confirm the installation in the Android window. Your settings stay.";
        if (step == Step.FAILED) return problem;
        return "Downloads the new version from GitHub. Your settings stay.";
    }

    public static String button() {
        return step == Step.LOADING ? percent + "%" : step == Step.FAILED ? "Try Again" : "Update";
    }

    /** The small line that also starts a check by hand. */
    public static String checkLine() {
        if (step == Step.CHECKING) return "Checking for updates…";
        if (apk != null) return "";
        if (step == Step.NEWEST) return "This is the newest version  ·  Check again";
        if (step == Step.FAILED) return problem + "  ·  Try again";
        return "Check for updates";
    }

    // ---- Looking for a new version ----

    /** Asks GitHub, on its own at most once an hour. */
    public static void check(Context context, boolean byHand) {
        long now = SystemClock.elapsedRealtime();
        if (isBusy() || step == Step.CONFIRM || !byHand && checkedAt > 0 && now - checkedAt < CHECK_AGAIN_MS) return;
        Context app = context.getApplicationContext();
        String installed = installedVersion(app);
        go(Step.CHECKING);
        new Thread(() -> {
            try {
                ReleaseFinder.Apk newest = ReleaseFinder.newest(read("https://api.github.com/repos/" + REPO + "/releases?per_page=50"), REPO, APK_NAME);
                MAIN.post(() -> {
                    checkedAt = now;
                    apk = newest != null && ReleaseFinder.compare(newest.version, installed) > 0 ? newest : null;
                    go(apk != null ? Step.FOUND : Step.NEWEST);
                });
            } catch (IOException | RuntimeException ex) {
                MAIN.post(() -> {
                    // Without a network an automatic check stays silent.
                    if (byHand && apk == null) fail("GitHub cannot be reached");
                    else go(apk != null ? Step.FOUND : Step.IDLE);
                });
            }
        }, "UpdateCheck").start();
    }

    private static String installedVersion(Context app) {
        try {
            String name = app.getPackageManager().getPackageInfo(app.getPackageName(), 0).versionName;
            return name == null ? "0" : name;
        } catch (PackageManager.NameNotFoundException ex) {
            return "0";
        }
    }

    private static HttpURLConnection open(String address) throws IOException {
        HttpURLConnection http = (HttpURLConnection) new URL(address).openConnection();
        http.setConnectTimeout(15000);
        http.setReadTimeout(30000);
        http.setRequestProperty("User-Agent", "android-app-updater");
        int code = http.getResponseCode();
        if (code != 200) {
            http.disconnect();
            throw new IOException("GitHub answered " + code);
        }
        return http;
    }

    private static String read(String address) throws IOException {
        HttpURLConnection http = open(address);
        try (InputStream in = http.getInputStream()) {
            ByteArrayOutputStream all = new ByteArrayOutputStream();
            byte[] buf = new byte[8192];
            for (int n; (n = in.read(buf)) > 0; ) {
                all.write(buf, 0, n);
                if (all.size() > 4 << 20) throw new IOException("The answer is too long");
            }
            return new String(all.toByteArray(), StandardCharsets.UTF_8);
        } finally {
            http.disconnect();
        }
    }

    // ---- Installing it ----

    /** The owner tapped Update. */
    public static void install(Activity activity) {
        if (apk == null || isBusy()) return;
        if (!activity.getPackageManager().canRequestPackageInstalls()) {
            goOnAfterSettings = true;
            try {
                activity.startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + activity.getPackageName())));
            } catch (RuntimeException ex) {
                goOnAfterSettings = false;
                fail("Allow \"Install unknown apps\" for this app in the Android settings first");
            }
            return;
        }
        goOnAfterSettings = false;
        percent = 0;
        go(Step.LOADING);
        Context app = activity.getApplicationContext();
        ReleaseFinder.Apk wanted = apk;
        new Thread(() -> download(app, wanted), "UpdateDownload").start();
    }

    /** Back in the app: goes on when the owner has just allowed installing. */
    public static void resumed(Activity activity) {
        if (goOnAfterSettings) {
            goOnAfterSettings = false;
            if (activity.getPackageManager().canRequestPackageInstalls()) install(activity);
            else fail("Android needs your permission to install the update");
        }
    }

    private static void download(Context app, ReleaseFinder.Apk wanted) {
        File file = new File(app.getCacheDir(), "update.apk");
        try {
            HttpURLConnection http = open(wanted.url);
            try (InputStream in = http.getInputStream()) {
                ReleaseFinder.save(in, file, wanted, now -> MAIN.post(() -> {
                    percent = now;
                    if (step == Step.LOADING) go(Step.LOADING);
                }));
            } finally {
                http.disconnect();
            }
            PackageManager pm = app.getPackageManager();
            PackageInfo info = pm.getPackageArchiveInfo(file.getPath(), 0);
            if (info == null || !app.getPackageName().equals(info.packageName)) throw new IOException("The file is not this app");
            handOver(app, file);
            MAIN.post(() -> go(Step.CONFIRM));
        } catch (IOException | RuntimeException ex) {
            String why = ex.getMessage() == null ? "no connection" : ex.getMessage();
            MAIN.post(() -> fail("The update did not work: " + why));
        } finally {
            if (file.exists() && !file.delete()) file.deleteOnExit();
        }
    }

    private static void handOver(Context app, File file) throws IOException {
        PackageInstaller installer = app.getPackageManager().getPackageInstaller();
        for (PackageInstaller.SessionInfo old : installer.getMySessions()) {
            try {
                installer.abandonSession(old.getSessionId()); // left over from a try that was not confirmed
            } catch (RuntimeException ignored) {
            }
        }
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(app.getPackageName());
        params.setSize(file.length());
        int id = installer.createSession(params);
        try (PackageInstaller.Session session = installer.openSession(id)) {
            try (InputStream in = new FileInputStream(file); OutputStream out = session.openWrite("update.apk", 0, file.length())) {
                byte[] buf = new byte[1 << 16];
                for (int n; (n = in.read(buf)) > 0; ) out.write(buf, 0, n);
                session.fsync(out);
            }
            // Android writes its answer into this intent, so it must be changeable. It can only reach this class.
            int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
            session.commit(PendingIntent.getBroadcast(app, id, new Intent(app, AppUpdater.class), flags).getIntentSender());
        }
    }

    /** Android's answer: first it wants the owner's confirmation, later it tells how it went. */
    @Override
    @SuppressWarnings("deprecation")
    public void onReceive(Context context, Intent answer) {
        int status = answer.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirm = Build.VERSION.SDK_INT >= 33 ? answer.getParcelableExtra(Intent.EXTRA_INTENT, Intent.class)
                    : (Intent) answer.getParcelableExtra(Intent.EXTRA_INTENT);
            try {
                if (confirm != null) context.startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));
            } catch (RuntimeException ex) {
                fail("Android did not open the installer");
            }
        } else if (status == PackageInstaller.STATUS_SUCCESS) {
            apk = null;
            go(Step.NEWEST);
        } else if (status == PackageInstaller.STATUS_FAILURE_ABORTED) {
            go(apk != null ? Step.FOUND : Step.IDLE);
        } else if (status == PackageInstaller.STATUS_FAILURE_CONFLICT) {
            fail("Android refused it, because this app was signed with another key. Uninstall it and install the new APK by hand");
        } else if (status == PackageInstaller.STATUS_FAILURE_STORAGE) {
            fail("There is not enough free space");
        } else {
            fail("Android did not install the update");
        }
    }
}
