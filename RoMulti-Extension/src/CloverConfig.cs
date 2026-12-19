using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace CloverEventWatcher
{
    public sealed class CloverConfig
    {
        public string WebhookUrl { get; set; }
        public bool UseSharedRoMultiWebhook { get; set; }
        public string PingText { get; set; }
        public string PrivateServerCode { get; set; }
        public int ScanIntervalSeconds { get; set; }
        public bool AttachScreenshot { get; set; }
        public bool AlertOnMapChange { get; set; }
        public bool BackgroundChatHover { get; set; }
        public bool WakeChatOnAntiAfk { get; set; }
        public bool WatchMainToo { get; set; }
        public bool AutoPeekEnabled { get; set; }
        public int AutoPeekIntervalSeconds { get; set; }
        public Dictionary<string, string> EventLevels { get; set; }

        public CloverConfig()
        {
            WebhookUrl = "";
            UseSharedRoMultiWebhook = false;
            PingText = "@everyone";
            PrivateServerCode = "";
            ScanIntervalSeconds = 3;
            AttachScreenshot = true;
            AlertOnMapChange = true;
            BackgroundChatHover = true;
            WakeChatOnAntiAfk = true;
            WatchMainToo = false;
            AutoPeekEnabled = true;
            AutoPeekIntervalSeconds = 45;
            EventLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public CloverConfig Clone()
        {
            var copy = new CloverConfig
            {
                WebhookUrl = WebhookUrl ?? "",
                UseSharedRoMultiWebhook = UseSharedRoMultiWebhook,
                PingText = PingText ?? "@everyone",
                PrivateServerCode = PrivateServerCode ?? "",
                ScanIntervalSeconds = ScanIntervalSeconds,
                AttachScreenshot = AttachScreenshot,
                AlertOnMapChange = AlertOnMapChange,
                BackgroundChatHover = BackgroundChatHover,
                WakeChatOnAntiAfk = WakeChatOnAntiAfk,
                WatchMainToo = WatchMainToo,
                AutoPeekEnabled = AutoPeekEnabled,
                AutoPeekIntervalSeconds = AutoPeekIntervalSeconds,
                EventLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };
            if (EventLevels != null)
            {
                foreach (var kv in EventLevels)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        copy.EventLevels[kv.Key] = kv.Value;
                }
            }
            return copy;
        }

        public static CloverConfig Load(string path)
        {
            var cfg = new CloverConfig();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return cfg;
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var loaded = ser.Deserialize<CloverConfig>(raw);
                if (loaded != null)
                {
                    cfg = loaded;
                    Normalize(cfg);
                }
            }
            catch
            {
                // Corrupt config falls back cleanly to defaults
            }
            return cfg;
        }

        public static CloverConfig ImportFromLegacyFile(string legacyPath)
        {
            if (string.IsNullOrWhiteSpace(legacyPath) || !File.Exists(legacyPath))
                return null;
            string raw = File.ReadAllText(legacyPath, Encoding.UTF8);
            var ser = new JavaScriptSerializer();
            var loaded = ser.Deserialize<CloverConfig>(raw);
            if (loaded == null) return null;
            loaded.UseSharedRoMultiWebhook = false;
            Normalize(loaded);
            return loaded;
        }

        private static void Normalize(CloverConfig cfg)
        {
            // JavaScriptSerializer replaces EventLevels with a case-sensitive dictionary; rebuild case-insensitively.
            var normalizedLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (cfg.EventLevels != null)
            {
                foreach (var kv in cfg.EventLevels)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                        normalizedLevels[kv.Key] = kv.Value;
                }
            }
            cfg.EventLevels = normalizedLevels;

            if (cfg.ScanIntervalSeconds < 2 || cfg.ScanIntervalSeconds > 60)
                cfg.ScanIntervalSeconds = 3;
            if (cfg.AutoPeekIntervalSeconds < 15 || cfg.AutoPeekIntervalSeconds > 300)
                cfg.AutoPeekIntervalSeconds = 45;
            if (string.IsNullOrWhiteSpace(cfg.PingText))
                cfg.PingText = "@everyone";
        }

        public void Save(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string destination = Path.GetFullPath(path);
            string dir = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var ser = new JavaScriptSerializer();
            try
            {
                File.WriteAllText(temporary, ser.Serialize(this), Encoding.UTF8);
                if (File.Exists(destination))
                    File.Replace(temporary, destination, null);
                else
                    File.Move(temporary, destination);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public EventAlertLevel GetEffectiveLevel(EventRule rule)
        {
            string val;
            if (EventLevels != null && EventLevels.TryGetValue(rule.Id, out val))
            {
                EventAlertLevel parsed;
                if (Enum.TryParse<EventAlertLevel>(val, true, out parsed) &&
                    Enum.IsDefined(typeof(EventAlertLevel), parsed))
                    return parsed;
            }
            return rule.DefaultLevel;
        }

        public void SetLevel(string ruleId, EventAlertLevel level)
        {
            if (EventLevels == null)
                EventLevels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            EventLevels[ruleId] = level.ToString();
        }
    }
}
