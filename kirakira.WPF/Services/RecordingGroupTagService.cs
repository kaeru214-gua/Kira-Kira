using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>
    /// 录播的双播/团播标记。
    /// 标记在录制结束、压制之前写入录播目录，避免周末录播到周一上传时
    /// 日程缓存已经换成新一周，导致无法识别团播/双播。
    /// </summary>
    public static class RecordingGroupTagService
    {
        private static readonly ILogger logger = Log.ForContext(typeof(RecordingGroupTagService));
        private const string TagFileName = "group_tag.json";
        private static readonly string[] AsoulMembers = { "贝拉", "嘉然", "乃琳" };
        private static readonly string[] StageMembers = { "心宜", "思诺" };
        private static readonly string[] AllMembers = { "贝拉", "嘉然", "乃琳", "心宜", "思诺" };

        public sealed class GroupTag
        {
            public string Kind { get; set; } = "";
            public string Label { get; set; } = "";
            public List<string> Members { get; set; } = new List<string>();
            public string RoomName { get; set; } = "";
            public string Title { get; set; } = "";
            public DateTimeOffset Start { get; set; }
            public DateTimeOffset End { get; set; }
            public string? ScheduleTitle { get; set; }
            public DateTimeOffset? ScheduleStart { get; set; }
        }

        public static string GetTagPath(string folder) => Path.Combine(folder, TagFileName);

        public static GroupTag? Load(string folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return null;
                var path = GetTagPath(folder);
                if (!File.Exists(path)) return null;
                var tag = JsonConvert.DeserializeObject<GroupTag>(File.ReadAllText(path));
                if (tag == null || string.IsNullOrWhiteSpace(tag.Label) ||
                    string.IsNullOrWhiteSpace(tag.Kind) || tag.Members.Count == 0)
                    return null;
                return tag;
            }
            catch { return null; }
        }

        public static bool Save(string folder, GroupTag tag)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
                File.WriteAllText(GetTagPath(folder), JsonConvert.SerializeObject(tag, Formatting.Indented));
                return true;
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[标签] 保存双播/团播标签失败 {Folder}", folder);
                return false;
            }
        }

        /// <summary>
        /// 录制结束时立即打标；已有标签不覆盖。
        /// </summary>
        public static bool EnsureTag(string videoPath, string? roomName, string? title,
            DateTimeOffset start, DateTimeOffset? end = null)
        {
            try
            {
                var folder = Path.GetDirectoryName(videoPath) ?? "";
                if (!Directory.Exists(folder) || Load(folder) != null) return false;

                if (string.IsNullOrWhiteSpace(roomName))
                    roomName = Path.GetFileName(Path.GetDirectoryName(folder) ?? "");
                var dash = (roomName ?? "").IndexOf('-');
                if (dash > 0) roomName = roomName!.Substring(dash + 1);
                if (string.IsNullOrWhiteSpace(title))
                    title = Path.GetFileName(folder);

                var tag = Detect(roomName ?? "", title ?? "", start);
                if (tag == null) return false;
                tag.End = end ?? File.GetLastWriteTime(videoPath);
                tag.RoomName = roomName ?? "";
                tag.Title = title ?? "";
                tag.Start = start;
                return Save(folder, tag);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[标签] 打标失败 {Video}", videoPath);
                return false;
            }
        }

        /// <summary>
        /// 扫描本地旧录播，给缺标签的双播/团播补标签。
        /// </summary>
        public static int ScanUntagged(string workDirectory, TimeSpan maxAge)
        {
            if (string.IsNullOrWhiteSpace(workDirectory) || !Directory.Exists(workDirectory))
                return 0;
            var count = 0;
            var cutoff = DateTime.Now - maxAge;
            foreach (var streamerDir in Directory.EnumerateDirectories(workDirectory))
            {
                try
                {
                    if (Directory.GetLastWriteTime(streamerDir) < cutoff) continue;
                    var folderName = Path.GetFileName(streamerDir);
                    var dash = folderName.IndexOf('-');
                    var roomName = dash > 0 ? folderName.Substring(dash + 1) : folderName;
                    foreach (var titleDir in Directory.EnumerateDirectories(streamerDir))
                    {
                        try
                        {
                            if (Directory.GetLastWriteTime(titleDir) < cutoff) continue;
                            if (Load(titleDir) != null) continue;

                            var candidates = Directory.EnumerateFiles(titleDir, "*.flv")
                                .Concat(Directory.EnumerateFiles(titleDir, "*.mp4"))
                                .Where(IsSourceVideo)
                                .Where(p => DateTime.Now - File.GetLastWriteTime(p) > TimeSpan.FromMinutes(1))
                                .ToList();
                            var merged = candidates.FirstOrDefault(p =>
                                Path.GetFileName(p).IndexOf("-merged-", StringComparison.OrdinalIgnoreCase) >= 0);
                            var flv = candidates
                                .Where(p => p.EndsWith(".flv", StringComparison.OrdinalIgnoreCase))
                                .OrderByDescending(File.GetLastWriteTime)
                                .FirstOrDefault();
                            var mp4 = candidates
                                .Where(p => p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                                .OrderByDescending(File.GetLastWriteTime)
                                .FirstOrDefault();
                            var video = merged ?? flv ?? mp4;
                            if (video == null) continue;

                            var end = File.GetLastWriteTime(video);
                            var start = TryGetStartFromFileName(video)
                                        ?? new DateTimeOffset(end - TimeSpan.FromSeconds(
                                            Math.Max(0, MediaProbe.Probe(video)?.DurationSec ?? 0)));
                            if (EnsureTag(video, roomName, Path.GetFileName(titleDir), start,
                                    new DateTimeOffset(end)))
                                count++;
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return count;
        }

        private static DateTimeOffset? TryGetStartFromFileName(string path)
        {
            try
            {
                var name = Path.GetFileNameWithoutExtension(path);
                var match = System.Text.RegularExpressions.Regex.Match(name,
                    @"(20\d{6})-(\d{6})");
                if (match.Success &&
                    DateTime.TryParseExact(match.Groups[1].Value + match.Groups[2].Value,
                        "yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out var local))
                    return new DateTimeOffset(local);
            }
            catch { }
            return null;
        }

        private static bool IsSourceVideo(string path)
        {
            var name = Path.GetFileName(path);
            return name.IndexOf("【纯净版】", StringComparison.Ordinal) < 0
                   && name.IndexOf("【弹幕版】", StringComparison.Ordinal) < 0;
        }

        public static GroupTag? Detect(string roomName, string title, DateTimeOffset start)
        {
            var current = (roomName ?? "").Trim();
            var text = (title ?? "") + " " + current;

            // 明确的团播标记。
            var asoul = System.Text.RegularExpressions.Regex.Match(
                title ?? "", @"A-SOUL\s*([^\s:：,，】\]]*)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (asoul.Success)
            {
                return new GroupTag
                {
                    Kind = "团播",
                    Label = "A-SOUL" + asoul.Groups[1].Value.Trim(),
                    Members = AsoulMembers.ToList(),
                };
            }

            var stage = System.Text.RegularExpressions.Regex.Match(
                title ?? "", @"(心宜思诺|闪耀舞台|有点宜思)\s*([^\s:：,，】\]]*)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (stage.Success)
            {
                return new GroupTag
                {
                    Kind = "团播",
                    Label = stage.Groups[1].Value + stage.Groups[2].Value.Trim(),
                    Members = StageMembers.ToList(),
                };
            }

            // 日程兜底：周末的日程缓存可能已经被下一周覆盖，所以只在标题本身
            // 没有足够信息时使用。
            if (UploadMetadataService.TryResolveScheduledGroup(current, start, title ?? "",
                    out var scheduledLabel, out var scheduledMembers))
            {
                return new GroupTag
                {
                    Kind = scheduledMembers.Count >= 3 ? "团播" : "双播",
                    Label = scheduledLabel,
                    Members = scheduledMembers,
                };
            }

            var found = AllMembers
                .Where(n => text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (found.Count >= 3)
            {
                var label = found.Count == AsoulMembers.Length && found.All(AsoulMembers.Contains)
                    ? "A-SOUL"
                    : found.Count == StageMembers.Length + 1 && found.Contains("心宜") && found.Contains("思诺")
                        ? "团播"
                        : "团播";
                return new GroupTag { Kind = "团播", Label = label, Members = found };
            }
            if (found.Count == 2)
            {
                return new GroupTag
                {
                    Kind = "双播",
                    Label = found[0] + "&" + found[1],
                    Members = found,
                };
            }
            return null;
        }
    }
}
