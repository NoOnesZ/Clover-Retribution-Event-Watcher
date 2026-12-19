using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

using RoMulti.Extensions;

namespace CloverEventWatcher
{
    public sealed class DiscordSendResult
    {
        public bool Sent { get; set; }
        public bool SkippedAsDuplicate { get; set; }
        public bool IsPermanentFailure { get; set; }
        public string Message { get; set; }
    }

    public sealed class DiscordNotifier
    {
        private sealed class TimelineAnchor
        {
            public string PrevSig = "";
            public string NextSig = "";
            public DateTime RecordedAtUtc;
        }

        private sealed class KeyTrackState
        {
            public int VisibleCount;
            public int LowerStreak;
            public int PendingCount;
            public DateTime PendingAtUtc;
            public DateTime LastSeenUtc;
            public string Body = "";
            public List<TimelineAnchor> Anchors = new List<TimelineAnchor>();

            public bool SeenRecently(DateTime now)
            {
                return LastSeenUtc != DateTime.MinValue && now - LastSeenUtc < ScrollReplayWindow;
            }

            public bool SeenWithinMemory(DateTime now)
            {
                return LastSeenUtc != DateTime.MinValue && now - LastSeenUtc < ForgetInvisibleAfter;
            }

            public void RecordAnchor(string prevSig, string nextSig, DateTime now)
            {
                Anchors.RemoveAll(a => now - a.RecordedAtUtc >= ForgetInvisibleAfter);
                for (int i = 0; i < Anchors.Count; i++)
                {
                    if (SameNeighbor(Anchors[i].PrevSig, prevSig) && SameNeighbor(Anchors[i].NextSig, nextSig))
                    {
                        Anchors[i].RecordedAtUtc = now;
                        return;
                    }
                }
                Anchors.Add(new TimelineAnchor { PrevSig = prevSig, NextSig = nextSig, RecordedAtUtc = now });
                if (Anchors.Count > 12) Anchors.RemoveAt(0);
            }
        }

        private sealed class PidWatcherState
        {
            public bool BaselineInitialized;
            public bool HasCompletedAutoPeek;
            public DateTime FirstSeenUtc;
            public string LastJobId;
            public Dictionary<string, KeyTrackState> Keys = new Dictionary<string, KeyTrackState>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, DateTime> SeenEventLines = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> LastScanLineSigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class ServerSentEntry
        {
            public int SourcePid;
            public DateTime SentAtUtc;
        }

        private static readonly HttpClient Http = CreateHttpClient();
        private readonly object _dedupeLock = new object();
        private readonly Dictionary<string, DateTime> _sentRecently = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ServerSentEntry> _serverSentRecently = new Dictionary<string, ServerSentEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, PidWatcherState> _pidStates = new Dictionary<int, PidWatcherState>();
        private static readonly TimeSpan DedupeCooldown = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan CrossPidServerDedupeWindow = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan ScrollReplayWindow = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan ForgetInvisibleAfter = TimeSpan.FromMinutes(30);
        private const int MaxWebhookAttempts = 3;
        private const string UnknownPrefix = "unknown:";
        private static readonly Regex PrivateServerPattern = new Regex(@"\A[A-Za-z0-9_-]{0,128}\z");
        private static readonly Regex UserMentionPattern = new Regex(@"<@!?([1-9][0-9]{14,21})>");
        private static readonly Regex RoleMentionPattern = new Regex(@"<@&([1-9][0-9]{14,21})>");
        private const int LowerStreakThreshold = 5;

        public void ResetBaselines()
        {
            lock (_dedupeLock)
            {
                _pidStates.Clear();
                _serverSentRecently.Clear();
                _sentRecently.Clear();
            }
        }

        public void PruneExitedPids(HashSet<int> activePids)
        {
            if (activePids == null) return;
            lock (_dedupeLock)
            {
                var dead = new List<int>();
                foreach (int pid in _pidStates.Keys)
                {
                    if (!activePids.Contains(pid))
                        dead.Add(pid);
                }
                foreach (int pid in dead)
                    _pidStates.Remove(pid);
            }
        }

        public List<MatchedEvent> FilterNewOccurrencesForPid(
            int pid,
            string jobId,
            List<string> stitchedTimeline,
            List<MatchedEvent> visibleOccurrences,
            bool waitForAutoPeekBaseline,
            out bool initializedBaseline,
            out int baselineEventCount,
            DateTime? nowOverrideUtc = null,
            bool autoPeekAttempted = false,
            int autoPeekIntervalSeconds = 45)
        {
            initializedBaseline = false;
            baselineEventCount = 0;

            var toEmit = new List<MatchedEvent>();
            DateTime now = nowOverrideUtc.HasValue ? nowOverrideUtc.Value : DateTime.UtcNow;

            // Strictly verify ACTUAL chat messages are visible (not merely Jungle's persistent
            // "Here | Global | Friends" / "To chat click here or press / key" UI chrome!).
            bool hasReadableChat = HasReadableChatMessages(stitchedTimeline, visibleOccurrences);

            lock (_dedupeLock)
            {
                PidWatcherState pidState;
                if (!_pidStates.TryGetValue(pid, out pidState))
                {
                    pidState = new PidWatcherState
                    {
                        BaselineInitialized = false,
                        FirstSeenUtc = now,
                        LastJobId = jobId
                    };
                    _pidStates[pid] = pidState;
                }
                else if (!string.IsNullOrEmpty(jobId))
                {
                    if (!string.IsNullOrEmpty(pidState.LastJobId) &&
                        !string.Equals(pidState.LastJobId, jobId, StringComparison.OrdinalIgnoreCase))
                    {
                        // Server hopped / teleported to a brand-new Roblox server:
                        // Re-arm baseline safely (BaselineInitialized = false) because Roblox writes
                        // "! Joining game 'J2'" 2-8s BEFORE Server A's old chat UI finishes unmounting.
                        pidState.Keys.Clear();
                        pidState.SeenEventLines.Clear();
                        pidState.LastScanLineSigs.Clear();
                        pidState.BaselineInitialized = false;
                        pidState.HasCompletedAutoPeek = false;
                        pidState.FirstSeenUtc = now;
                        pidState.LastJobId = jobId;
                    }
                    else if (string.IsNullOrEmpty(pidState.LastJobId))
                    {
                        pidState.LastJobId = jobId;
                    }
                }

                if (autoPeekAttempted)
                    pidState.HasCompletedAutoPeek = true;

                // Group visible occurrences by canonical key (fuzzy-grouping unknown:* Catch-All variants)
                var grouped = GroupOccurrencesByCanonicalKey(visibleOccurrences, pidState.Keys, now);

                var timelineSigs = BuildTimelineSignatures(stitchedTimeline);

                if (!pidState.BaselineInitialized)
                {
                    if (hasReadableChat)
                    {
                        pidState.BaselineInitialized = true;
                        foreach (var kv in grouped)
                        {
                            var state = new KeyTrackState
                            {
                                VisibleCount = kv.Value.Count,
                                LastSeenUtc = now,
                                Body = EventCatalog.BroadcastBodyKey(kv.Value[kv.Value.Count - 1].RawLine)
                            };
                            foreach (var occ in kv.Value)
                            {
                                string prevSig, nextSig;
                                GetNeighborSignatures(timelineSigs, occ.TimelineIndex, out prevSig, out nextSig);
                                state.RecordAnchor(prevSig, nextSig, now);
                            }
                            pidState.Keys[kv.Key] = state;
                        }
                        RecordTimelineMemory(pidState, timelineSigs, now);
                        initializedBaseline = true;
                        baselineEventCount = visibleOccurrences != null ? visibleOccurrences.Count : 0;
                        return toEmit;
                    }

                    // Chat is currently faded out / empty on startup.
                    // When Auto-Peek is enabled, wait until at least one Auto-Peek wake succeeds before arming
                    // an empty baseline so long active Main sessions never fire pre-existing old chat on first peek.
                    if (!waitForAutoPeekBaseline)
                    {
                        if ((now - pidState.FirstSeenUtc).TotalSeconds >= 15.0)
                        {
                            pidState.BaselineInitialized = true;
                            initializedBaseline = true;
                            baselineEventCount = 0;
                        }
                    }
                    else if (pidState.HasCompletedAutoPeek && (now - pidState.FirstSeenUtc).TotalSeconds >= 15.0)
                    {
                        pidState.BaselineInitialized = true;
                        initializedBaseline = true;
                        baselineEventCount = 0;
                    }
                    return toEmit;
                }

                // Once baseline is armed, a temporarily faded chat box (0 message lines, even if chrome remains!)
                // MUST freeze all VisibleCount values so unfading the same old chat history NEVER re-alerts!
                if (!hasReadableChat)
                {
                    foreach (var tracked in pidState.Keys.Values) tracked.PendingCount = 0;
                    return toEmit;
                }

                // Process keys currently visible in chat
                foreach (var kv in grouped)
                {
                    string key = kv.Key;
                    var list = kv.Value;
                    int curCount = list.Count;
                    var newest = list[list.Count - 1];

                    KeyTrackState tracked;
                    if (!pidState.Keys.TryGetValue(key, out tracked))
                    {
                        tracked = new KeyTrackState();
                        pidState.Keys.Add(key, tracked);
                    }
                    string body = EventCatalog.BroadcastBodyKey(newest.RawLine);
                    string newestPrevSig, newestNextSig;
                    GetNeighborSignatures(timelineSigs, newest.TimelineIndex, out newestPrevSig, out newestNextSig);
                    if (curCount > tracked.VisibleCount)
                    {
                        if (newest.Rule.IsCatchAll)
                        {
                            TimeSpan timePending = now - tracked.PendingAtUtc;
                            if (tracked.PendingCount != curCount || timePending > ScrollReplayWindow)
                            {
                                tracked.PendingCount = curCount;
                                tracked.PendingAtUtc = now;
                                continue;
                            }
                            if (timePending.TotalSeconds < 1) continue;
                        }
                        bool recentReappearance = tracked.VisibleCount == 0 && tracked.SeenRecently(now);
                        bool alreadyReportedUnderOtherName = !newest.Rule.IsCatchAll && tracked.VisibleCount == 0 &&
                            ResemblesRecent(body, pidState.Keys, now, unknown: true);
                        bool oldTimelineReplay = tracked.SeenWithinMemory(now) &&
                            IsOldTimelineReplay(tracked, pidState, timelineSigs, newest.TimelineIndex, newestPrevSig, newestNextSig, now);
                        if (!recentReappearance && !alreadyReportedUnderOtherName && !oldTimelineReplay) toEmit.Add(newest);
                        tracked.VisibleCount = curCount;
                        tracked.LowerStreak = 0;
                    }
                    else if (curCount == tracked.VisibleCount)
                    {
                        // Exact same count still visible on screen -> reset lower streak and NEVER re-alert!
                        tracked.LowerStreak = 0;
                    }
                    else
                    {
                        // curCount < tracked.VisibleCount: require 5 consecutive message-bearing scans (~15s)
                        // before lowering so OCR blips or fade transitions NEVER cause false re-alerts!
                        tracked.LowerStreak++;
                        if (tracked.LowerStreak >= LowerStreakThreshold)
                        {
                            tracked.VisibleCount = curCount;
                            tracked.LowerStreak = 0;
                        }
                    }
                    tracked.PendingCount = 0;
                    tracked.LastSeenUtc = now;
                    tracked.Body = body;
                    foreach (var occ in list)
                    {
                        string pSig, nSig;
                        GetNeighborSignatures(timelineSigs, occ.TimelineIndex, out pSig, out nSig);
                        tracked.RecordAnchor(pSig, nSig, now);
                    }
                }

                // Handle tracked keys that are no longer visible on screen (curCount == 0)
                var forgotten = new List<string>();
                foreach (var kv in pidState.Keys)
                {
                    if (grouped.ContainsKey(kv.Key)) continue;
                    var tracked = kv.Value;
                    tracked.PendingCount = 0;
                    if (tracked.LastSeenUtc == DateTime.MinValue || now - tracked.LastSeenUtc >= ForgetInvisibleAfter)
                    {
                        forgotten.Add(kv.Key);
                        continue;
                    }
                    if (tracked.VisibleCount > 0)
                    {
                        tracked.LowerStreak++;
                        if (tracked.LowerStreak >= LowerStreakThreshold)
                        {
                            tracked.VisibleCount = 0;
                            tracked.LowerStreak = 0;
                        }
                    }
                }
                foreach (string key in forgotten) pidState.Keys.Remove(key);
                RecordTimelineMemory(pidState, timelineSigs, now);
            }

            toEmit.Sort((a, b) => a.TimelineIndex.CompareTo(b.TimelineIndex));
            return toEmit;
        }

        private static bool HasReadableChatMessages(List<string> rawTimeline, List<MatchedEvent> visibleOccurrences)
        {
            if (visibleOccurrences != null && visibleOccurrences.Count > 0)
                return true;
            if (rawTimeline == null || rawTimeline.Count == 0)
                return false;

            foreach (string raw in rawTimeline)
            {
                if (EventCatalog.IsReadableChatMessageLine(raw))
                    return true;
            }
            return false;
        }

        private static Dictionary<string, List<MatchedEvent>> GroupOccurrencesByCanonicalKey(
            List<MatchedEvent> visibleOccurrences,
            Dictionary<string, KeyTrackState> existingKeys,
            DateTime now)
        {
            var grouped = new Dictionary<string, List<MatchedEvent>>(StringComparer.OrdinalIgnoreCase);
            if (visibleOccurrences == null) return grouped;

            var namedBodies = visibleOccurrences.Where(ev => ev != null && !ev.Rule.IsCatchAll)
                .Select(ev => EventCatalog.BroadcastBodyKey(ev.RawLine)).ToList();
            foreach (var ev in visibleOccurrences)
            {
                if (ev == null || string.IsNullOrEmpty(ev.DedupeKey)) continue;
                string canonical = ev.DedupeKey;

                if (canonical.StartsWith(UnknownPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string body = canonical.Substring(UnknownPrefix.Length);
                    if (namedBodies.Any(named => EventCatalog.SameBroadcastText(body, named)) ||
                        ResemblesRecent(body, existingKeys, now, unknown: false))
                        continue;
                    if (!existingKeys.ContainsKey(canonical) && !grouped.ContainsKey(canonical))
                        canonical = existingKeys.Keys.Concat(grouped.Keys).FirstOrDefault(key =>
                            key.StartsWith(UnknownPrefix, StringComparison.OrdinalIgnoreCase) &&
                            EventCatalog.SameUnknownBroadcast(key.Substring(UnknownPrefix.Length), body)) ?? canonical;
                }

                List<MatchedEvent> list;
                if (!grouped.TryGetValue(canonical, out list))
                {
                    list = new List<MatchedEvent>();
                    grouped[canonical] = list;
                }
                list.Add(ev);
            }

            foreach (var kv in grouped)
                kv.Value.Sort((a, b) => a.TimelineIndex.CompareTo(b.TimelineIndex));

            return grouped;
        }

        private static List<string> BuildTimelineSignatures(List<string> timeline)
        {
            var sigs = new List<string>();
            if (timeline == null) return sigs;
            for (int i = 0; i < timeline.Count; i++)
            {
                string norm = EventCatalog.NormalizeForMatch(timeline[i]);
                if (norm.Length > 120) norm = norm.Substring(0, 120).Trim();
                sigs.Add(norm);
            }
            return sigs;
        }

        private static bool IsGenericTipOrSystemSig(string sig)
        {
            if (string.IsNullOrEmpty(sig)) return true;
            return EventCatalog.IsTipFragment(sig) || sig == "tips" || sig == "tip" || sig == "system" || sig == "clover system" ||
                sig.StartsWith("server ") || sig.StartsWith("global ") ||
                sig.StartsWith("tips ", StringComparison.OrdinalIgnoreCase) ||
                sig.StartsWith("tip ", StringComparison.OrdinalIgnoreCase) ||
                sig.StartsWith("system ", StringComparison.OrdinalIgnoreCase) ||
                sig.StartsWith("clover system ", StringComparison.OrdinalIgnoreCase) ||
                sig.Contains("to chat click") ||
                sig.Contains("unlock chat") ||
                sig.Contains("here global");
        }

        private static void GetNeighborSignatures(List<string> sigs, int index, out string prevSig, out string nextSig)
        {
            prevSig = (sigs != null && index > 0 && index - 1 < sigs.Count) ? sigs[index - 1] : "";
            nextSig = (sigs != null && index >= 0 && index + 1 < sigs.Count) ? sigs[index + 1] : "";
        }

        private static bool SameNeighbor(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
                return string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase) || EventCatalog.SameBroadcastText(a, b);
        }

        private static bool IsLineInMemory(string sig, Dictionary<string, DateTime> memory, DateTime now)
        {
            if (string.IsNullOrEmpty(sig) || sig.Length < 12) return false;
            DateTime seenAt;
            if (memory.TryGetValue(sig, out seenAt) && now - seenAt < ForgetInvisibleAfter)
                return true;
            foreach (var kv in memory)
            {
                if (now - kv.Value >= ForgetInvisibleAfter) continue;
                if (EventCatalog.SameBroadcastText(sig, kv.Key))
                    return true;
            }
            return false;
        }

        private static bool IsLineInSet(string sig, HashSet<string> set)
        {
            if (string.IsNullOrEmpty(sig) || sig.Length < 12 || set == null || set.Count == 0) return false;
            if (set.Contains(sig)) return true;
            foreach (string existing in set)
            {
                if (EventCatalog.SameBroadcastText(sig, existing))
                    return true;
            }
            return false;
        }

        private static bool IsOldTimelineReplay(
            KeyTrackState tracked,
            PidWatcherState pidState,
            List<string> timelineSigs,
            int timelineIndex,
            string prevSig,
            string nextSig,
            DateTime now)
        {
            if (timelineSigs == null || timelineIndex < 0 || timelineIndex >= timelineSigs.Count)
                return false;

            // Rule M1: An already-seen event that reappears ABOVE a previously seen chat message
            // (a non-tip event/leak line from an earlier scan, OR any line already visible on the
            // immediately preceding scan) is physically an OLD message in chat history, never a new spawn!
            for (int below = timelineIndex + 1; below < timelineSigs.Count; below++)
            {
                string belowSig = timelineSigs[below];
                if (string.IsNullOrEmpty(belowSig) || belowSig.Length < 12 || IsGenericTipOrSystemSig(belowSig)) continue;
                if (IsLineInMemory(belowSig, pidState.SeenEventLines, now))
                    return true;
                if (IsLineInSet(belowSig, pidState.LastScanLineSigs))
                    return true;
            }

            // Rule M2: Same physical chat slot remembered in Anchors within 30 minutes
            // (either both Prev & Next neighbors match, or a non-generic Prev event/chat neighbor matches).
            for (int i = 0; i < tracked.Anchors.Count; i++)
            {
                var anchor = tracked.Anchors[i];
                if (now - anchor.RecordedAtUtc >= ForgetInvisibleAfter) continue;
                bool prevMatch = !string.IsNullOrEmpty(prevSig) && !string.IsNullOrEmpty(anchor.PrevSig) &&
                    SameNeighbor(anchor.PrevSig, prevSig);
                bool nextMatch = !string.IsNullOrEmpty(nextSig) && !string.IsNullOrEmpty(anchor.NextSig) &&
                    SameNeighbor(anchor.NextSig, nextSig);
                if (prevMatch && nextMatch && (!IsGenericTipOrSystemSig(prevSig) || !IsGenericTipOrSystemSig(nextSig)))
                    return true;
                if (prevMatch && !IsGenericTipOrSystemSig(prevSig) && (string.IsNullOrEmpty(anchor.NextSig) || nextMatch))
                    return true;
            }

            return false;
        }

        private static void RecordTimelineMemory(PidWatcherState pidState, List<string> sigs, DateTime now)
        {
            var expired = new List<string>();
            foreach (var kv in pidState.SeenEventLines)
            {
                if (now - kv.Value >= ForgetInvisibleAfter)
                    expired.Add(kv.Key);
            }
            foreach (string k in expired) pidState.SeenEventLines.Remove(k);

            pidState.LastScanLineSigs.Clear();
            if (sigs == null) return;
            for (int i = 0; i < sigs.Count; i++)
            {
                string sig = sigs[i];
                if (string.IsNullOrEmpty(sig) || sig.Length < 12 || IsGenericTipOrSystemSig(sig)) continue;
                pidState.LastScanLineSigs.Add(sig);
                pidState.SeenEventLines[sig] = now;
            }
        }

        private static bool ResemblesRecent(string body, Dictionary<string, KeyTrackState> existing, DateTime now, bool unknown)
        {
            return existing.Any(entry => entry.Key.StartsWith(UnknownPrefix, StringComparison.OrdinalIgnoreCase) == unknown &&
                entry.Value.SeenRecently(now) && EventCatalog.SameBroadcastText(body, entry.Value.Body));
        }

        private static HttpClient CreateHttpClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch { }

            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(12);
            return client;
        }

        public bool IsDuplicateAndRecord(int pid, string dedupeKey, bool recordIfNew)
        {
            string fullKey = pid + "|" + dedupeKey;
            DateTime now = DateTime.UtcNow;

            lock (_dedupeLock)
            {
                var expired = new List<string>();
                foreach (var kv in _sentRecently)
                {
                    if ((now - kv.Value) > DedupeCooldown)
                        expired.Add(kv.Key);
                }
                foreach (string k in expired)
                    _sentRecently.Remove(k);

                DateTime lastSent;
                if (_sentRecently.TryGetValue(fullKey, out lastSent) && (now - lastSent) <= DedupeCooldown)
                {
                    if (recordIfNew)
                        _sentRecently[fullKey] = now;
                    return true;
                }

                const string unknownPrefix = "unknown:";
                if (dedupeKey != null && dedupeKey.StartsWith(unknownPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string pidPrefix = pid + "|" + unknownPrefix;
                    string newBody = dedupeKey.Substring(unknownPrefix.Length).Trim();
                    string matchedKey = null;
                    foreach (var kv in _sentRecently)
                    {
                        if (!kv.Key.StartsWith(pidPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((now - kv.Value) > DedupeCooldown) continue;

                        string oldBody = kv.Key.Substring(pidPrefix.Length).Trim();
                        if (AreSimilarUnknownTexts(oldBody, newBody) || EventCatalog.SameUnknownBroadcast(oldBody, newBody))
                        {
                            matchedKey = kv.Key;
                            break;
                        }
                    }
                    if (matchedKey != null)
                    {
                        if (recordIfNew)
                            _sentRecently[matchedKey] = now;
                        return true;
                    }
                }

                if (recordIfNew)
                {
                    _sentRecently[fullKey] = now;
                }
                return false;
            }
        }

        /// <summary>
        /// Cross-PID same-server dedupe (90s window, active ONLY when jobId is non-empty and sourcePid differs).
        /// Suppresses a second Roblox instance in the exact same JobId from double-posting the same event,
        /// while leaving different servers (e.g. 1st Kingdom vs Jungle) AND genuine 2nd spawns on the same PID untouched.
        /// </summary>
        public bool IsDuplicateOnSameServerAndRecord(
            string jobId,
            string dedupeKey,
            int sourcePid,
            bool recordIfNew,
            DateTime? nowOverrideUtc = null)
        {
            if (string.IsNullOrWhiteSpace(jobId) || string.IsNullOrWhiteSpace(dedupeKey))
                return false;

            string cleanJob = jobId.Trim();
            string cleanKey = dedupeKey.Trim();
            string serverKey = cleanJob + "|" + cleanKey;
            DateTime now = nowOverrideUtc.HasValue ? nowOverrideUtc.Value : DateTime.UtcNow;

            lock (_dedupeLock)
            {
                var expired = new List<string>();
                foreach (var kv in _serverSentRecently)
                {
                    if ((now - kv.Value.SentAtUtc) > CrossPidServerDedupeWindow)
                        expired.Add(kv.Key);
                }
                foreach (string k in expired)
                    _serverSentRecently.Remove(k);

                ServerSentEntry existing;
                if (_serverSentRecently.TryGetValue(serverKey, out existing) &&
                    (now - existing.SentAtUtc) <= CrossPidServerDedupeWindow)
                {
                    if (existing.SourcePid != sourcePid)
                        return true;

                    if (recordIfNew)
                        existing.SentAtUtc = now;
                    return false;
                }

                if (cleanKey.StartsWith(UnknownPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    string jobUnkPrefix = cleanJob + "|" + UnknownPrefix;
                    string newBody = cleanKey.Substring(UnknownPrefix.Length).Trim();
                    foreach (var kv in _serverSentRecently)
                    {
                        if (!kv.Key.StartsWith(jobUnkPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        if ((now - kv.Value.SentAtUtc) > CrossPidServerDedupeWindow) continue;
                        if (kv.Value.SourcePid == sourcePid) continue;
                        string oldBody = kv.Key.Substring(jobUnkPrefix.Length).Trim();
                        if (EventCatalog.SameUnknownBroadcast(oldBody, newBody))
                            return true;
                    }
                }

                if (recordIfNew)
                {
                    _serverSentRecently[serverKey] = new ServerSentEntry
                    {
                        SourcePid = sourcePid,
                        SentAtUtc = now
                    };
                }
                return false;
            }
        }

        private static bool AreSimilarUnknownTexts(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
                return true;

            // Same leading >= 10 characters (handles trailing OCR clipping/noise)
            int minLen = Math.Min(a.Length, b.Length);
            if (minLen >= 10)
            {
                int commonPrefix = 0;
                while (commonPrefix < minLen && char.ToLowerInvariant(a[commonPrefix]) == char.ToLowerInvariant(b[commonPrefix]))
                    commonPrefix++;
                if (commonPrefix >= 10)
                    return true;
            }

            // Word overlap >= 60% of the shorter message
            var wordsA = new HashSet<string>(a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            var wordsB = new HashSet<string>(b.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
            int minWords = Math.Min(wordsA.Count, wordsB.Count);
            if (minWords == 0) return false;
            int overlap = 0;
            foreach (string w in wordsA)
            {
                if (wordsB.Contains(w)) overlap++;
            }
            return ((double)overlap / minWords) >= 0.6;
        }

        public static string NormalizePingText(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "@everyone";
            string s = raw.Trim();
            if (s.Equals("@everyone", StringComparison.OrdinalIgnoreCase) || s.Equals("@here", StringComparison.OrdinalIgnoreCase))
                return s.ToLowerInvariant();
            if (s.StartsWith("<@") && s.EndsWith(">"))
                return s;
            string digits = s.StartsWith("@") ? s.Substring(1) : s;
            bool allDigits = digits.Length >= 15 && digits.Length <= 22;
            for (int i = 0; allDigits && i < digits.Length; i++)
            {
                if (digits[i] < '0' || digits[i] > '9') allDigits = false;
            }
            if (allDigits)
                return "<@" + digits + ">";
            return s;
        }

        private static bool TryNormalizePrivateServerCode(string raw, out string code)
        {
            code = (raw ?? "").Trim();
            return PrivateServerPattern.IsMatch(code);
        }

        private static void SetPayloadMention(Dictionary<string, object> payload, string mention)
        {
            var allowed = new Dictionary<string, object> { { "parse", new string[0] } };
            payload["allowed_mentions"] = allowed;
            if (string.IsNullOrWhiteSpace(mention)) return;
            payload["content"] = mention;

            if (mention.IndexOf("@everyone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                mention.IndexOf("@here", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                allowed["parse"] = new[] { "everyone" };
            }

            var users = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in UserMentionPattern.Matches(mention))
                users.Add(m.Groups[1].Value);
            if (users.Count > 0) allowed["users"] = users.ToArray();

            var roles = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in RoleMentionPattern.Matches(mention))
                roles.Add(m.Groups[1].Value);
            if (roles.Count > 0) allowed["roles"] = roles.ToArray();
        }

        private static Dictionary<string, object> EmbedField(string name, string value, bool inline)
        {
            return new Dictionary<string, object>
            {
                { "name", name }, { "value", value }, { "inline", inline }
            };
        }

        private static void AddPrivateServerField(List<Dictionary<string, object>> fields, string privateServerCode)
        {
            string code;
            if (TryNormalizePrivateServerCode(privateServerCode, out code) && code.Length > 0)
                fields.Add(EmbedField("Private server", code, true));
        }

        public async Task<DiscordSendResult> SendEventAlertAsync(
            string webhookUrl,
            string pingText,
            MatchedEvent ev,
            ExtensionInstanceSnapshot inst,
            RobloxServerInfo server,
            byte[] chatScreenshotPng,
            bool skipTimeDedupe = false,
            string privateServerCode = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var res = new DiscordSendResult();

            if (string.IsNullOrWhiteSpace(webhookUrl))
            {
                res.Message = "Discord Webhook URL is empty.";
                return res;
            }

            if (!skipTimeDedupe && IsDuplicateAndRecord(inst.ProcessId, ev.DedupeKey, recordIfNew: false))
            {
                res.SkippedAsDuplicate = true;
                res.Message = "Duplicate event suppressed (within 5 min cooldown).";
                return res;
            }

            var payload = BuildEventPayload(pingText, ev, inst, server,
                chatScreenshotPng != null && chatScreenshotPng.Length > 0, privateServerCode);
            var sendRes = await PostPayloadAsync(webhookUrl, payload, chatScreenshotPng, cancellationToken).ConfigureAwait(false);
            if (sendRes.Sent && !skipTimeDedupe)
                IsDuplicateAndRecord(inst.ProcessId, ev.DedupeKey, recordIfNew: true);
            return sendRes;
        }

        internal static Dictionary<string, object> BuildEventPayload(string pingText, MatchedEvent ev,
            ExtensionInstanceSnapshot inst, RobloxServerInfo server, bool attachImage, string privateServerCode)
        {
            bool isPing = ev.EffectiveLevel == EventAlertLevel.Ping;
            var fields = new List<Dictionary<string, object>>();
            AddPrivateServerField(fields, privateServerCode);

            if (server != null && server.HasServer)
            {
                fields.Add(EmbedField("Server", string.Format("Place ID: `{0}` · Job ID: `{1}`\nJoin URI: `{2}`",
                    server.PlaceId, server.JobId, server.DirectJoinUri), false));
            }

            var embed = new Dictionary<string, object>
            {
                { "title", (isPing ? "[PRIORITY] " : "") + ev.Rule.DisplayName },
                { "color", ev.Rule.EmbedColor },
                { "timestamp", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") },
                { "footer", new Dictionary<string, object> { { "text", string.Format(
                    "{0} · PID {1} · {2} · Clover Event Watcher", Truncate(inst.Label, 100), inst.ProcessId,
                    isPing ? "Priority" : "Normal") } } }
            };

            if (ev.Rule.IsCatchAll && !string.IsNullOrWhiteSpace(ev.RawLine))
            {
                embed["description"] = Truncate(ev.RawLine, 300);
            }

            if (fields.Count > 0) embed["fields"] = fields;
            if (attachImage)
            {
                embed["image"] = new Dictionary<string, object> { { "url", "attachment://chat.png" } };
            }

            var payload = new Dictionary<string, object>
            {
                { "username", "Clover Event Watcher" },
                { "embeds", new[] { embed } }
            };
            SetPayloadMention(payload, isPing ? NormalizePingText(pingText) : null);
            return payload;
        }

        public async Task<DiscordSendResult> SendMapChangeAlertAsync(
            string webhookUrl,
            string pingText,
            ExtensionInstanceSnapshot inst,
            string oldPlaceId,
            RobloxServerInfo newServer,
            string privateServerCode = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var res = new DiscordSendResult();
            if (string.IsNullOrWhiteSpace(webhookUrl))
            {
                res.Message = "Discord Webhook URL is empty.";
                return res;
            }

            string newPlace = newServer != null ? newServer.PlaceId : "unknown";
            string key = "mapchange:" + oldPlaceId + "->" + newPlace;
            if (IsDuplicateAndRecord(inst.ProcessId, key, recordIfNew: false))
            {
                res.SkippedAsDuplicate = true;
                return res;
            }

            bool isCloverLibrary = (newPlace == RobloxServerInfo.CloverLibraryPlaceId);
            var embed = new Dictionary<string, object>
            {
                { "title", isCloverLibrary ? "AFK Scout Sent to Clover Library!" : "AFK Scout Teleported / Map Changed" },
                { "description", string.Format("**{0}** (PID `{1}`) moved from Place `{2}` to `{3}`{4}.",
                    inst.Label, inst.ProcessId, oldPlaceId, newPlace,
                    isCloverLibrary ? " (**Clover Library / AFK World**)" : "") },
                { "color", isCloverLibrary ? 0xEF4444 : 0xF59E0B },
                { "timestamp", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") },
                { "footer", new Dictionary<string, object> { { "text", "Clover Event Watcher" } } }
            };

            var fields = new List<Dictionary<string, object>>();
            AddPrivateServerField(fields, privateServerCode);
            if (fields.Count > 0) embed["fields"] = fields;
            var payload = new Dictionary<string, object>
            {
                { "username", "Clover Event Watcher" },
                { "embeds", new[] { embed } }
            };
            SetPayloadMention(payload, isCloverLibrary ? NormalizePingText(pingText) : null);

            var sendRes = await PostPayloadAsync(webhookUrl, payload, null, cancellationToken).ConfigureAwait(false);
            if (sendRes.Sent)
            {
                IsDuplicateAndRecord(inst.ProcessId, key, recordIfNew: true);
            }
            return sendRes;
        }

        public async Task<DiscordSendResult> SendTestWebhookAsync(string webhookUrl, string pingText, string privateServerCode = null, CancellationToken cancellationToken = default(CancellationToken))
        {
            if (string.IsNullOrWhiteSpace(webhookUrl))
            {
                return new DiscordSendResult { Sent = false, Message = "Enter a Discord Webhook URL first." };
            }

            var embed = new Dictionary<string, object>
            {
                { "title", "Clover Event Watcher — Test Connected" },
                { "description", "Webhook connected successfully! Priority targets armed:\n- **Devil Rift** (`Something feels off...`) — PING\n- **Spirit Rift** (`strange energy feel toward kingdom`) — PING" },
                { "color", 0x22C55E },
                { "timestamp", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") },
                { "footer", new Dictionary<string, object> { { "text", "Clover Event Watcher · RoMulti Extension" } } }
            };

            var fields = new List<Dictionary<string, object>>();
            AddPrivateServerField(fields, privateServerCode);
            if (fields.Count > 0) embed["fields"] = fields;
            var payload = new Dictionary<string, object>
            {
                { "username", "Clover Event Watcher" },
                { "embeds", new[] { embed } }
            };
            SetPayloadMention(payload, NormalizePingText(pingText));

            return await PostPayloadAsync(webhookUrl, payload, null, cancellationToken).ConfigureAwait(false);
        }

        private static bool ShouldRetryHttpStatus(int statusCode)
        {
            return statusCode == 429 || (statusCode >= 500 && statusCode <= 599);
        }

        internal static int ComputeRetryDelayMs(int attempt, TimeSpan? retryAfter)
        {
            if (retryAfter.HasValue)
            {
                double rawMs = retryAfter.Value.TotalMilliseconds;
                if (!double.IsNaN(rawMs) && !double.IsInfinity(rawMs))
                {
                    if (rawMs < 500.0) return 500;
                    if (rawMs > 15000.0) return 15000;
                    return (int)Math.Round(rawMs);
                }
            }
            return attempt <= 1 ? 1000 : 2500;
        }

        private static TimeSpan? ExtractRetryAfter(HttpResponseMessage response)
        {
            if (response == null || response.Headers == null) return null;
            if (response.Headers.RetryAfter != null)
            {
                if (response.Headers.RetryAfter.Delta.HasValue)
                    return response.Headers.RetryAfter.Delta.Value;
                if (response.Headers.RetryAfter.Date.HasValue)
                    return response.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
            }
            IEnumerable<string> rawValues;
            if (response.Headers.TryGetValues("Retry-After", out rawValues))
            {
                foreach (string val in rawValues)
                {
                    double seconds;
                    if (!string.IsNullOrWhiteSpace(val) &&
                        double.TryParse(val.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) &&
                        !double.IsNaN(seconds) && !double.IsInfinity(seconds))
                    {
                        if (seconds < 0.0) seconds = 0.0;
                        if (seconds > 86400.0) seconds = 86400.0;
                        return TimeSpan.FromSeconds(seconds);
                    }
                }
            }
            return null;
        }

        private static async Task<DiscordSendResult> PostPayloadAsync(string webhookUrl, Dictionary<string, object> payload, byte[] pngAttachment, CancellationToken cancellationToken)
        {
            var res = new DiscordSendResult();
            string json;
            try
            {
                var ser = new JavaScriptSerializer();
                json = ser.Serialize(payload);
            }
            catch (Exception ex)
            {
                res.Sent = false;
                res.IsPermanentFailure = true;
                res.Message = "Webhook payload serialization error: " + ex.Message;
                return res;
            }

            string targetUrl = webhookUrl.Trim();
            for (int attempt = 1; attempt <= MaxWebhookAttempts; attempt++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    res.Sent = false;
                    res.Message = "Webhook request cancelled.";
                    return res;
                }

                int retryDelayMs = -1;
                try
                {
                    HttpResponseMessage response;
                    if (pngAttachment != null && pngAttachment.Length > 0)
                    {
                        using (var form = new MultipartFormDataContent())
                        {
                            var jsonContent = new StringContent(json, Encoding.UTF8, "application/json");
                            form.Add(jsonContent, "payload_json");

                            var fileContent = new ByteArrayContent(pngAttachment);
                            fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                            form.Add(fileContent, "files[0]", "chat.png");

                            response = await Http.PostAsync(targetUrl, form, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        using (var body = new StringContent(json, Encoding.UTF8, "application/json"))
                        {
                            response = await Http.PostAsync(targetUrl, body, cancellationToken).ConfigureAwait(false);
                        }
                    }

                    using (response)
                    {
                        if (response.IsSuccessStatusCode)
                        {
                            res.Sent = true;
                            res.Message = attempt > 1
                                ? string.Format("Delivered to Discord ({0}, attempt {1}).", (int)response.StatusCode, attempt)
                                : "Delivered to Discord (" + (int)response.StatusCode + ").";
                            return res;
                        }

                        int statusCode = (int)response.StatusCode;
                        string respBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (attempt < MaxWebhookAttempts && ShouldRetryHttpStatus(statusCode))
                        {
                            retryDelayMs = ComputeRetryDelayMs(attempt, ExtractRetryAfter(response));
                        }
                        else
                        {
                            res.Sent = false;
                            res.IsPermanentFailure = statusCode >= 400 && statusCode < 500 && statusCode != 429;
                            res.Message = string.Format("Discord HTTP {0}: {1}", statusCode, Truncate(respBody, 160));
                            return res;
                        }
                    }
                }
                catch (HttpRequestException ex)
                {
                    if (attempt < MaxWebhookAttempts && !cancellationToken.IsCancellationRequested)
                    {
                        retryDelayMs = ComputeRetryDelayMs(attempt, null);
                    }
                    else
                    {
                        res.Sent = false;
                        res.Message = "Webhook request error: " + ex.Message;
                        return res;
                    }
                }
                catch (TaskCanceledException ex)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        res.Sent = false;
                        res.Message = "Webhook request cancelled.";
                        return res;
                    }
                    if (attempt < MaxWebhookAttempts)
                    {
                        retryDelayMs = ComputeRetryDelayMs(attempt, null);
                    }
                    else
                    {
                        res.Sent = false;
                        res.Message = "Webhook request timeout: " + ex.Message;
                        return res;
                    }
                }
                catch (Exception ex)
                {
                    res.Sent = false;
                    res.Message = "Webhook request error: " + ex.Message;
                    return res;
                }

                if (retryDelayMs >= 0)
                {
                    try { await Task.Delay(retryDelayMs, cancellationToken).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        res.Sent = false;
                        res.Message = "Webhook request cancelled.";
                        return res;
                    }
                }
            }

            return res;
        }

        private static string Truncate(string s, int maxLen)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= maxLen ? s : s.Substring(0, maxLen) + "...";
        }
    }
}

