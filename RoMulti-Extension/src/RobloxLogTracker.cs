using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CloverEventWatcher
{
    public sealed class RobloxServerInfo
    {
        internal const string CloverLibraryPlaceId = "14891672511";

        public string PlaceId { get; set; }
        public string JobId { get; set; }
        public bool IsDisconnected { get; set; }

        public bool HasServer
        {
            get { return !IsDisconnected && !string.IsNullOrEmpty(PlaceId) && !string.IsNullOrEmpty(JobId); }
        }

        public string DirectJoinUri
        {
            get
            {
                if (!HasServer) return string.Empty;
                return string.Format("roblox://experiences/start?placeId={0}&gameInstanceId={1}", PlaceId, JobId);
            }
        }
    }

    public sealed class RobloxLogTracker
    {
        private sealed class CachedLogParse
        {
            public long Length;
            public DateTime LastWriteUtc;
            public RobloxServerInfo Info;
        }

        private static readonly Regex LogTimestampRegex = new Regex(
            @"_(\d{8}T\d{6}Z)_Player_",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex JoiningGameRegex = new Regex(
            @"! Joining game '([0-9a-fA-F\-]+)' place (\d+)",
            RegexOptions.Compiled);

        private static readonly Regex ConnectionLostRegex = new Regex(
            @"\[FLog::Network\] Connection lost[^\S\r\n]*\r?$",
            RegexOptions.Compiled | RegexOptions.Multiline);

        private readonly object _stateLock = new object();
        private readonly Dictionary<int, string> _pidToLogPath = new Dictionary<int, string>();
        private readonly Dictionary<int, string> _lastPlaceByPid = new Dictionary<int, string>();
        private readonly Dictionary<string, CachedLogParse> _parseCache = new Dictionary<string, CachedLogParse>(StringComparer.OrdinalIgnoreCase);

        public RobloxServerInfo GetServerInfoForInstance(int pid, DateTime processStartUtc, out string previousPlaceId, bool updateTrackedPlace = true)
        {
            previousPlaceId = null;

            string logPath;
            lock (_stateLock)
                logPath = ResolveLogPath(pid, processStartUtc);
            if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath))
                return null;

            var info = ParseLatestServerFromLogCached(logPath);
            if (info == null || string.IsNullOrEmpty(info.PlaceId))
                return info;

            lock (_stateLock)
            {
                string prev;
                if (_lastPlaceByPid.TryGetValue(pid, out prev) && !string.Equals(prev, info.PlaceId, StringComparison.Ordinal))
                    previousPlaceId = prev;
                if (updateTrackedPlace && _pidToLogPath.ContainsKey(pid))
                    _lastPlaceByPid[pid] = info.PlaceId;
            }
            return info;
        }

        public void CommitTrackedPlace(int pid, string placeId)
        {
            if (pid <= 0 || string.IsNullOrEmpty(placeId)) return;
            lock (_stateLock)
                _lastPlaceByPid[pid] = placeId;
        }

        public void ResetTrackedPlaces()
        {
            lock (_stateLock)
                _lastPlaceByPid.Clear();
        }

        public void PruneExitedPids(HashSet<int> activePids)
        {
            lock (_stateLock)
            {
                var livePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (int pid in _pidToLogPath.Keys.Where(k => !activePids.Contains(k)).ToList())
                    _pidToLogPath.Remove(pid);
                foreach (string p in _pidToLogPath.Values)
                    livePaths.Add(p);
                foreach (string stalePath in _parseCache.Keys.Where(k => !livePaths.Contains(k)).ToList())
                    _parseCache.Remove(stalePath);
                foreach (int pid in _lastPlaceByPid.Keys.Where(k => !activePids.Contains(k)).ToList())
                    _lastPlaceByPid.Remove(pid);
            }
        }

        private string ResolveLogPath(int pid, DateTime processStartUtc)
        {
            string cached;
            if (_pidToLogPath.TryGetValue(pid, out cached) && File.Exists(cached))
                return cached;

            if (processStartUtc == DateTime.MinValue)
                return null;

            string logsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Roblox",
                "logs");

            if (!Directory.Exists(logsDir))
                return null;

            DateTime startUtc = processStartUtc.Kind == DateTimeKind.Utc
                ? processStartUtc
                : processStartUtc.ToUniversalTime();

            var usedPaths = new HashSet<string>(_pidToLogPath.Values, StringComparer.OrdinalIgnoreCase);

            string bestPath = null;
            double bestDeltaSec = 90.0;

            try
            {
                var files = Directory.GetFiles(logsDir, "*_Player_*.log");
                foreach (string f in files)
                {
                    if (usedPaths.Contains(f)) continue;
                    string name = Path.GetFileName(f);
                    if (name.IndexOf("CrashHandler", StringComparison.OrdinalIgnoreCase) >= 0)
                        continue;

                    var m = LogTimestampRegex.Match(name);
                    if (!m.Success) continue;

                    DateTime logUtc;
                    if (!DateTime.TryParseExact(
                        m.Groups[1].Value,
                        "yyyyMMdd'T'HHmmss'Z'",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out logUtc))
                    {
                        continue;
                    }

                    double signedDelta = (logUtc - startUtc).TotalSeconds;
                    // Reject logs created more than 5s before the process started
                    if (signedDelta < -5.0) continue;
                    double delta = Math.Abs(signedDelta);
                    if (delta < bestDeltaSec)
                    {
                        bestDeltaSec = delta;
                        bestPath = f;
                    }
                }
            }
            catch
            {
                return null;
            }

            if (!string.IsNullOrEmpty(bestPath))
                _pidToLogPath[pid] = bestPath;

            return bestPath;
        }

        private RobloxServerInfo ParseLatestServerFromLogCached(string logPath)
        {
            try
            {
                var fi = new FileInfo(logPath);
                if (!fi.Exists) return null;
                long len = fi.Length;
                DateTime mtime = fi.LastWriteTimeUtc;

                lock (_stateLock)
                {
                    CachedLogParse cached;
                    if (_parseCache.TryGetValue(logPath, out cached) &&
                        cached.Length == len && cached.LastWriteUtc == mtime)
                    {
                        return cached.Info;
                    }
                }

                var parsed = ParseLatestServerFromLog(logPath);
                lock (_stateLock)
                {
                    _parseCache[logPath] = new CachedLogParse
                    {
                        Length = len,
                        LastWriteUtc = mtime,
                        Info = parsed
                    };
                }
                return parsed;
            }
            catch
            {
                return null;
            }
        }

        public static RobloxServerInfo ParseLatestServerFromLog(string logPath)
        {
            try
            {
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Read last 512 KB for speed on huge multi-hour logs
                    long maxTail = 512 * 1024;
                    if (fs.Length > maxTail)
                        fs.Seek(-maxTail, SeekOrigin.End);

                    string tailText;
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true, 8192, leaveOpen: true))
                    {
                        tailText = sr.ReadToEnd();
                    }

                    var matches = JoiningGameRegex.Matches(tailText);
                    if (matches.Count == 0 && fs.Length > maxTail)
                    {
                        // Fallback: read from beginning if player hasn't teleported in hours (cached by file size/mtime)
                        fs.Seek(0, SeekOrigin.Begin);
                        using (var sr = new StreamReader(fs, Encoding.UTF8, true, 8192, leaveOpen: true))
                        {
                            tailText = sr.ReadToEnd();
                        }
                        matches = JoiningGameRegex.Matches(tailText);
                    }

                    if (matches.Count == 0)
                    {
                        return new RobloxServerInfo();
                    }

                    Match last = matches[matches.Count - 1];
                    return new RobloxServerInfo
                    {
                        JobId = last.Groups[1].Value,
                        PlaceId = last.Groups[2].Value,
                        IsDisconnected = ConnectionLostRegex.IsMatch(tailText, last.Index + last.Length)
                    };
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
