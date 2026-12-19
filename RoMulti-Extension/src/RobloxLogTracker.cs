using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RoMulti.Extensions;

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
        private sealed class CachedLogStreamState
        {
            public long LastOffset;
            public RobloxServerInfo Info = new RobloxServerInfo();
        }

        private sealed class BoundLogEntry
        {
            public string Path;
            public double SignedDeltaSec;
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
        private readonly Dictionary<int, BoundLogEntry> _pidToLogPath = new Dictionary<int, BoundLogEntry>();
        private readonly Dictionary<int, string> _lastPlaceByPid = new Dictionary<int, string>();
        private readonly Dictionary<string, CachedLogStreamState> _streamStates = new Dictionary<string, CachedLogStreamState>(StringComparer.OrdinalIgnoreCase);

        public void ReserveLogsForAllInstances(IEnumerable<ExtensionInstanceSnapshot> allInstances)
        {
            if (allInstances == null) return;
            var ordered = allInstances
                .Where(x => x != null && x.ProcessId > 0 && x.StartTimeUtc != DateTime.MinValue)
                .OrderBy(x => x.StartTimeUtc)
                .ThenBy(x => x.ProcessId)
                .ToList();
            if (ordered.Count == 0) return;

            lock (_stateLock)
            {
                foreach (var inst in ordered)
                    ResolveLogPathLocked(inst.ProcessId, inst.StartTimeUtc, null);
            }
        }

        public RobloxServerInfo GetServerInfoForInstance(int pid, DateTime processStartUtc, out string previousPlaceId, bool updateTrackedPlace = true)
        {
            return GetServerInfoForInstance(pid, processStartUtc, out previousPlaceId, updateTrackedPlace, null);
        }

        internal RobloxServerInfo GetServerInfoForInstance(int pid, DateTime processStartUtc, out string previousPlaceId, bool updateTrackedPlace, string logsDirOverride)
        {
            previousPlaceId = null;

            string logPath;
            lock (_stateLock)
                logPath = ResolveLogPathLocked(pid, processStartUtc, logsDirOverride);
            if (string.IsNullOrEmpty(logPath) || !File.Exists(logPath))
                return null;

            var info = ParseLatestServerFromLogIncremental(logPath);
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
                foreach (var entry in _pidToLogPath.Values)
                {
                    if (entry != null && !string.IsNullOrEmpty(entry.Path))
                        livePaths.Add(entry.Path);
                }
                foreach (string stalePath in _streamStates.Keys.Where(k => !livePaths.Contains(k)).ToList())
                    _streamStates.Remove(stalePath);
                foreach (int pid in _lastPlaceByPid.Keys.Where(k => !activePids.Contains(k)).ToList())
                    _lastPlaceByPid.Remove(pid);
            }
        }

        private string ResolveLogPathLocked(int pid, DateTime processStartUtc, string logsDirOverride)
        {
            if (processStartUtc == DateTime.MinValue)
            {
                BoundLogEntry existingNoStart;
                return _pidToLogPath.TryGetValue(pid, out existingNoStart) && File.Exists(existingNoStart.Path)
                    ? existingNoStart.Path
                    : null;
            }

            DateTime startUtc = processStartUtc.Kind == DateTimeKind.Utc
                ? processStartUtc
                : processStartUtc.ToUniversalTime();

            BoundLogEntry cached;
            bool hasCached = _pidToLogPath.TryGetValue(pid, out cached) && cached != null && File.Exists(cached.Path);
            // Allow re-evaluation within the first 15s if we previously bound a pre-start log (signedDelta < 0),
            // in case this process's own log file flushed to disk slightly after launch.
            bool allowUpgrade = hasCached && cached.SignedDeltaSec < 0.0 && (DateTime.UtcNow - startUtc).TotalSeconds <= 15.0;
            if (hasCached && !allowUpgrade)
                return cached.Path;

            string logsDir = !string.IsNullOrEmpty(logsDirOverride)
                ? logsDirOverride
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Roblox",
                    "logs");

            if (!Directory.Exists(logsDir))
                return hasCached ? cached.Path : null;

            var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _pidToLogPath)
            {
                if (kv.Key != pid && kv.Value != null && !string.IsNullOrEmpty(kv.Value.Path))
                    usedPaths.Add(kv.Value.Path);
            }

            string bestNonNegPath = null;
            double bestNonNegDelta = 90.0;
            string bestFallbackPath = null;
            double bestFallbackDelta = 5.0;
            double bestFallbackSigned = -5.0;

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
                    if (signedDelta >= -1.0 && signedDelta < bestNonNegDelta)
                    {
                        bestNonNegDelta = signedDelta;
                        bestNonNegPath = f;
                    }
                    else if (signedDelta >= -5.0 && signedDelta < -1.0)
                    {
                        double absDelta = Math.Abs(signedDelta);
                        if (absDelta < bestFallbackDelta)
                        {
                            bestFallbackDelta = absDelta;
                            bestFallbackSigned = signedDelta;
                            bestFallbackPath = f;
                        }
                    }
                }
            }
            catch
            {
                return hasCached ? cached.Path : null;
            }

            if (!string.IsNullOrEmpty(bestNonNegPath))
            {
                _pidToLogPath[pid] = new BoundLogEntry { Path = bestNonNegPath, SignedDeltaSec = bestNonNegDelta };
                return bestNonNegPath;
            }

            if (hasCached)
                return cached.Path;

            if (!string.IsNullOrEmpty(bestFallbackPath))
            {
                _pidToLogPath[pid] = new BoundLogEntry { Path = bestFallbackPath, SignedDeltaSec = bestFallbackSigned };
                return bestFallbackPath;
            }

            return null;
        }

        internal RobloxServerInfo ParseLatestServerFromLogIncremental(string logPath)
        {
            try
            {
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long liveLen = fs.Length;
                    CachedLogStreamState state;
                    lock (_stateLock)
                    {
                        if (!_streamStates.TryGetValue(logPath, out state))
                            state = null;
                    }

                    if (state != null && liveLen == state.LastOffset)
                    {
                        return CloneInfo(state.Info);
                    }

                    long startOffset = 0;
                    var info = new RobloxServerInfo();
                    if (state != null && liveLen > state.LastOffset)
                    {
                        startOffset = Math.Max(0, state.LastOffset - 512);
                        info = CloneInfo(state.Info);
                    }

                    fs.Seek(startOffset, SeekOrigin.Begin);
                    string chunk;
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true, 8192, leaveOpen: true))
                    {
                        chunk = sr.ReadToEnd();
                    }

                    long newOffset = fs.Position;
                    var joinMatches = JoiningGameRegex.Matches(chunk);
                    if (joinMatches.Count > 0)
                    {
                        Match last = joinMatches[joinMatches.Count - 1];
                        info.JobId = last.Groups[1].Value;
                        info.PlaceId = last.Groups[2].Value;
                        info.IsDisconnected = ConnectionLostRegex.IsMatch(chunk, last.Index + last.Length);
                    }
                    else if (!string.IsNullOrEmpty(info.JobId) && !info.IsDisconnected)
                    {
                        if (ConnectionLostRegex.IsMatch(chunk))
                            info.IsDisconnected = true;
                    }

                    lock (_stateLock)
                    {
                        _streamStates[logPath] = new CachedLogStreamState
                        {
                            LastOffset = newOffset,
                            Info = CloneInfo(info)
                        };
                    }
                    return info;
                }
            }
            catch
            {
                // Never cache null on transient I/O errors
                return null;
            }
        }

        private static RobloxServerInfo CloneInfo(RobloxServerInfo src)
        {
            if (src == null) return new RobloxServerInfo();
            return new RobloxServerInfo
            {
                PlaceId = src.PlaceId,
                JobId = src.JobId,
                IsDisconnected = src.IsDisconnected
            };
        }

        public static RobloxServerInfo ParseLatestServerFromLog(string logPath)
        {
            try
            {
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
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
