using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace kirakira.Core
{
    /// <summary>
    /// 已跳过的预约场次。格式：主播名|yyyy-MM-dd HH:mm。
    /// 只影响该房间当天的自动录制，不影响监控室观看。
    /// </summary>
    public static class ScheduleSkipPolicy
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<string> Keys = new HashSet<string>(StringComparer.Ordinal);
        private static bool loaded;

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            kirakiraVersion.ProfileName, "schedule_skips.json");

        public static void EnsureLoaded()
        {
            lock (Gate)
            {
                if (loaded) return;
                try
                {
                    foreach (var file in new[] {DefaultPath, Path.ChangeExtension(DefaultPath,"backup.json")})
                    {
                        if (!File.Exists(file)) continue;
                        try
                        {
                            var values=JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(file));
                            if(values==null) continue;
                            Load(values);
                            return;
                        }
                        catch (JsonException) { }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static string[] Snapshot()
        {
            EnsureLoaded();
            lock(Gate) return Keys.ToArray();
        }

        public static DateTime? SessionStart(Newtonsoft.Json.Linq.JObject? data)
        {
            var raw=data?.SelectToken("room_info.live_start_time")?.ToString();
            if(long.TryParse(raw,out var ts) && ts>1000000000 && ts<253402300800)
                return DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
            if(DateTime.TryParse(raw,out var primary) && primary.Year>=2000) return primary;
            raw=data?.SelectToken("room_info.live_time")?.ToString();
            if(long.TryParse(raw,out ts) && ts>1000000000 && ts<253402300800)
                return DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime;
            if(DateTime.TryParse(raw,out var date) && date.Year>=2000) return date;
            return null;
        }

        public static void Load(IEnumerable<string> values)
        {
            lock (Gate)
            {
                loaded = true;
                Keys.Clear();
                foreach (var value in values.Where(x => !string.IsNullOrWhiteSpace(x)))
                    Keys.Add(value);
            }
        }

        public static bool InWindow(DateTime start, DateTime when, bool estimated = false)
        {
            var minutes = (when - start).TotalMinutes;
            return minutes >= -60 && minutes <= (estimated ? 180 : 120);
        }

        public static bool IsSkipped(string roomName, DateTime when, bool estimated = false)
        {
            EnsureLoaded();
            lock (Gate)
            {
                foreach (var key in Keys)
                {
                    var split = key.LastIndexOf('|');
                    if (split <= 0) continue;
                    var keyRoom = key.Substring(0, split);
                    var timeText = key.Substring(split + 1);
                    if (!DateTime.TryParseExact(timeText,"yyyy-MM-dd HH:mm",System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None,out var eventStart)) continue;
                    if (keyRoom.StartsWith("@",StringComparison.Ordinal)) continue;
                    var host = Keys.FirstOrDefault(k => k.StartsWith("@"+key+"=",StringComparison.Ordinal));
                    if (host!=null) keyRoom=host.Substring(key.Length+2);
                    // 只跳过这一场，不再按“同一天 + 同主播”把所有场次一起跳过。
                    // 给提前开播/延迟开播留出窗口，但不会影响当天后面的场次。
                    if (!InWindow(eventStart,when,estimated))
                        continue;
                    if (!RoomMatches(keyRoom, roomName)) continue;
                    return true;
                }
            }
            return false;
        }

        private static bool RoomMatches(string keyRoom, string roomName)
        {
            var actual = roomName ?? "";
            if (string.Equals(keyRoom, actual, StringComparison.OrdinalIgnoreCase)) return true;
            // 日程里存的是「乃琳」，实际房间名可能是「乃琳Queen」。
            if (actual.IndexOf(keyRoom, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (string.Equals(keyRoom, "A-SOUL", StringComparison.OrdinalIgnoreCase))
                return new[] { "贝拉", "嘉然", "乃琳" }
                    .Any(n => actual.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
            if (string.Equals(keyRoom, "闪耀舞台", StringComparison.OrdinalIgnoreCase))
                return new[] { "心宜", "思诺" }
                    .Any(n => actual.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
            return false;
        }

        public static string Key(string roomName, DateTime start) =>
            (roomName ?? "") + "|" + start.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    }
}
