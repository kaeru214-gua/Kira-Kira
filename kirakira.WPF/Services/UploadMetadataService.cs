using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using kirakira.Core;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Services
{
    public sealed class UploadMetadata
    {
        public string BracketLabel { get; set; } = "";
        public string Description { get; set; } = "";
        public string Tags { get; set; } = "";
    }

    /// <summary>
    /// 处理 A-SOUL / 双播 / 心宜思诺 的上传标题、简介和标签。
    /// 当前直播间的防撞文件由调用方单独检查。
    /// </summary>
    public static class UploadMetadataService
    {
        private static readonly string[] AsoulMembers = { "贝拉", "嘉然", "乃琳" };
        private static readonly string[] StageMembers = { "心宜", "思诺" };

        public static UploadMetadata? Resolve(IRoom? room, string liveTitle, string streamerFolder,
            DateTimeOffset? openTime = null, string? recordingFolder = null)
        {
            var title = liveTitle ?? "";
            var current = (room?.Name ?? "").Trim();
            var root = Path.GetDirectoryName(streamerFolder) ?? streamerFolder;

            List<string> members;
            string label;

            // 优先读取录制时保存的团播/双播标签。这样周末录播周一上传时，
            // 不依赖已经换周的日程缓存和当前房间标题。
            var groupTag = RecordingGroupTagService.Load(recordingFolder ?? "");
            if (groupTag != null)
            {
                members = groupTag.Members.ToList();
                label = groupTag.Label;
            }
            else
            {
                if (room == null) return null;

                var asoul = Regex.Match(title, @"A-SOUL([^\s:：,，】\]]*)", RegexOptions.IgnoreCase);
                var stage = Regex.Match(title,
                    @"(心宜思诺|闪耀舞台|有点宜思)([^\s:：,，】\]]*)", RegexOptions.IgnoreCase);
                var duo = AsoulMembers.Where(n => title.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                if (asoul.Success)
                {
                    members = AsoulMembers.ToList();
                    label = "A-SOUL" + asoul.Groups[1].Value.Trim();
                }
                else if (stage.Success)
                {
                    members = StageMembers.ToList();
                    label = stage.Groups[1].Value + stage.Groups[2].Value.Trim();
                }
                else if (TryResolveScheduledGroup(current, openTime, title, out var scheduledLabel,
                             out var scheduledMembers))
                {
                    // 团播经常从某一位成员的直播间开播，标题里没有 A-SOUL。
                    // 用同一时间段、且标题吻合的团播日程兜底，避免把 A-SOUL 夜谈标成乃琳单人。
                    members = scheduledMembers;
                    label = scheduledLabel;
                }
                else if (duo.Count == 2 && AsoulMembers.Any(n =>
                             current.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    var owner = AsoulMembers.First(n =>
                        current.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
                    var other = duo.First(n => !string.Equals(n, owner, StringComparison.OrdinalIgnoreCase));
                    members = new List<string> { owner, other };
                    label = owner + "&" + other;
                }
                else
                {
                    return null;
                }
            }

            var descriptions = new List<string>();
            var tags = new List<string>();
            foreach (var member in members)
            {
                var folder = FindStreamerFolder(root, member) ?? streamerFolder;
                var desc = ReadFile(folder, "简介.txt");
                if (!string.IsNullOrWhiteSpace(desc)) descriptions.Add(desc.Trim());
                var tag = ReadFile(folder, "tag.txt");
                if (!string.IsNullOrWhiteSpace(tag))
                {
                    foreach (var part in tag.Split(new[] { ',', '，', ';', '；', '\r', '\n' },
                                 StringSplitOptions.RemoveEmptyEntries))
                    {
                        var value = part.Trim();
                        if (value.Length > 0 && !tags.Any(t =>
                                string.Equals(t, value, StringComparison.OrdinalIgnoreCase)))
                            tags.Add(value);
                    }
                }
            }

            return new UploadMetadata
            {
                BracketLabel = label,
                Description = string.Join("\n\n", descriptions.Distinct()),
                Tags = string.Join(", ", tags),
            };
        }

        internal static bool TryResolveScheduledGroup(string current, DateTimeOffset? openTime,
            string liveTitle, out string label, out List<string> members)
        {
            label = "";
            members = new List<string>();
            if (!openTime.HasValue || string.IsNullOrWhiteSpace(current) ||
                string.IsNullOrWhiteSpace(liveTitle))
                return false;

            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), kirakiraVersion.ProfileName);
                var weekPath = Path.Combine(dir, "schedule_week_cache.json");
                var snapshotPath = Path.Combine(dir, "schedule_snapshot.json");

                JArray? entries = null;
                if (File.Exists(weekPath))
                {
                    var cache = JObject.Parse(File.ReadAllText(weekPath));
                    entries = cache["Entries"] as JArray;
                }
                if ((entries == null || entries.Count == 0) && File.Exists(snapshotPath))
                    entries = JArray.Parse(File.ReadAllText(snapshotPath));
                if (entries == null) return false;

                var target = openTime.Value.LocalDateTime;
                JObject? best = null;
                var bestDiff = double.MaxValue;
                var bestScore = 0;
                foreach (var token in entries.OfType<JObject>())
                {
                    var roomName = token.Value<string>("RoomName") ?? "";
                    var scheduleTitle = token.Value<string>("Title") ?? "";
                    defaultGroupLabel(roomName, scheduleTitle, out var groupMembers,
                        out var groupLabel);
                    if (groupMembers.Count == 0) continue;
                    if (!groupMembers.Any(n => current.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                        continue;

                    var score = TitleMatchScore(liveTitle, scheduleTitle);
                    // 团播日程标题常常只写“A-SOUL团综: 谁是卧底”，
                    // 直播标题却只有“谁是卧底”；有时甚至只有时段没有相同的标题。
                    // 日程已经标明 A-SOUL/闪耀舞台 时，按时段兜底优先于标题相似度。
                    var explicitGroup = roomName.IndexOf("A-SOUL", StringComparison.OrdinalIgnoreCase) >= 0
                                        || roomName.IndexOf("闪耀舞台", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (score < (explicitGroup ? 0 : 5)) continue;

                    var startText = token.Value<string>("Start");
                    if (!DateTime.TryParse(startText, out var start)) continue;
                    var diff = Math.Abs((target - start).TotalHours);
                    if (diff > 6) continue;
                    // 同一时间段有多个团播时，选标题吻合度最高的那一个；
                    // 不能只选第一个，否则“综艺”会被“聊天室”抢先匹配。
                    if (score < bestScore || (score == bestScore && diff >= bestDiff)) continue;

                    // 日程标题里只出现两位成员时按双播处理，否则按团播。
                    var named = groupMembers
                        .Where(n => scheduleTitle.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                        .ToList();
                    if (named.Count == 2)
                    {
                        if (!named.Any(n => current.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                            continue;
                        groupMembers = named;
                        // 心宜思诺的“世界/综艺”仍然是双人节目名，不改成“心宜&思诺”。
                        if (groupLabel.StartsWith("A-SOUL", StringComparison.OrdinalIgnoreCase) ||
                            !groupLabel.StartsWith("心宜思诺", StringComparison.OrdinalIgnoreCase))
                            groupLabel = named[0] + "&" + named[1];
                    }

                    bestDiff = diff;
                    bestScore = score;
                    best = token;
                    label = groupLabel;
                    members = groupMembers;
                }
                return best != null;
            }
            catch
            {
                label = "";
                members = new List<string>();
                return false;
            }
        }

        private static void defaultGroupLabel(string roomName, string scheduleTitle,
            out List<string> members, out string label)
        {
            members = new List<string>();
            label = "";
            if (roomName.IndexOf("A-SOUL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                members = AsoulMembers.ToList();
                label = "A-SOUL" + TitleSuffix(scheduleTitle, "A-SOUL");
            }
            else if (roomName.IndexOf("闪耀舞台", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                members = StageMembers.ToList();
                if (scheduleTitle.IndexOf("心宜思诺", StringComparison.OrdinalIgnoreCase) >= 0)
                    label = "心宜思诺" + TitleSuffix(scheduleTitle, "心宜思诺");
                else if (scheduleTitle.IndexOf("闪耀舞台", StringComparison.OrdinalIgnoreCase) >= 0)
                    label = "闪耀舞台" + TitleSuffix(scheduleTitle, "闪耀舞台");
                else
                {
                    // 只有“有点宜思”节目使用节目名；其他未识别的心宜思诺场次
                    // 继续使用“闪耀舞台”，不要误用了别的节目名。
                    var program = Regex.Replace(scheduleTitle ?? "",
                        @"^\s*【[^】]*】\s*", "").Trim();
                    label = program.StartsWith("有点宜思", StringComparison.OrdinalIgnoreCase)
                        ? program
                        : "闪耀舞台";
                }
            }
        }

        /// <summary>
        /// 从日程标题提取 A-SOUL夜谈 / A-SOUL小剧场 这种场次类型。
        /// </summary>
        private static string TitleSuffix(string title, string prefix)
        {
            var match = Regex.Match(title ?? "", Regex.Escape(prefix) + @"\s*([^\s:：,，】\]]*)",
                RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.Trim() : "";
        }

        private static int TitleMatchScore(string liveTitle, string scheduleTitle)
        {
            var a = NormalizeTitle(liveTitle);
            var b = NormalizeTitle(scheduleTitle);
            if (a.Length < 2 || b.Length < 2) return 0;
            if (a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0 ||
                b.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0)
                return Math.Min(a.Length, b.Length);
            return LongestCommonSubstringLength(a, b);
        }

        private static string NormalizeTitle(string value)
        {
            value = Regex.Replace(value ?? "", @"【[^】]*】|\[[^\]]*\]", " ");
            return Regex.Replace(value, @"[\s\p{P}\p{S}]", "");
        }

        private static int LongestCommonSubstringLength(string a, string b)
        {
            var previous = new int[b.Length + 1];
            var best = 0;
            for (var i = 1; i <= a.Length; i++)
            {
                var current = new int[b.Length + 1];
                for (var j = 1; j <= b.Length; j++)
                {
                    if (char.ToUpperInvariant(a[i - 1]) == char.ToUpperInvariant(b[j - 1]))
                    {
                        current[j] = previous[j - 1] + 1;
                        if (current[j] > best) best = current[j];
                    }
                }
                previous = current;
            }
            return best;
        }

        private static string? FindStreamerFolder(string root, string member)
        {
            try
            {
                if (!Directory.Exists(root)) return null;
                return Directory.EnumerateDirectories(root, "*" + member + "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        private static string ReadFile(string folder, string name)
        {
            try
            {
                var path = Path.Combine(folder, name);
                return File.Exists(path) ? File.ReadAllText(path) : "";
            }
            catch { return ""; }
        }
    }
}
