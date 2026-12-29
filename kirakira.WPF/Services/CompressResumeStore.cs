using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>压制队列落盘，程序异常退出后下次启动继续压制。</summary>
    public static class CompressResumeStore
    {
        private static readonly ILogger Logger = Log.ForContext(typeof(CompressResumeStore));
        private static readonly object Gate = new object();

        private sealed class Entry
        {
            public string Input { get; set; } = "";
            public string? Subtitle { get; set; }
            public bool StartedManually { get; set; }
        }

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            kirakiraVersion.ProfileName, "compress_pending.json");

        public static IReadOnlyList<(string Input, string? Subtitle)> Load(bool forStartup = false)
        {
            lock (Gate) return LoadLocked(forStartup);
        }

        private static IReadOnlyList<(string Input, string? Subtitle)> LoadLocked(bool forStartup)
        {
            try
            {
                if (!File.Exists(FilePath)) return Array.Empty<(string, string?)>();
                var token = JToken.Parse(File.ReadAllText(FilePath));
                var list = token is JArray array
                    ? array.ToObject<List<Entry>>() ?? new List<Entry>()
                    : token.ToObject<Entry>() is { } single
                        ? new List<Entry> { single }
                        : new List<Entry>();
                foreach (var entry in list)
                    if (!string.IsNullOrEmpty(entry.Input) && !File.Exists(entry.Input))
                        entry.Input = PreferMp4(entry.Input);
                // Preserve missing paths in a separate recovery file; never discard the last copy.
                var unavailable = list.Where(x => !File.Exists(x.Input) || CompressRecoveryService.IsTemporary(x.Input) ||
                    (!string.IsNullOrEmpty(x.Subtitle) && !File.Exists(x.Subtitle))).ToList();
                if (unavailable.Count != 0)
                {
                    var archive = FilePath + ".unavailable-" + Guid.NewGuid().ToString("N") + ".json";
                    File.WriteAllText(archive, JsonConvert.SerializeObject(unavailable, Formatting.Indented));
                    list.RemoveAll(unavailable.Contains);
                    WriteRaw(list);
                }
                // 同一录制可能同时记录了 flv 和转封装后的 mp4，优先保留 mp4，避免重复压制。
                var options = VideoCompressSettings.Current;
                return list.Where(x => File.Exists(x.Input) && (!forStartup || x.StartedManually ||
                    (SongCut.Performance(x.Input,x.Subtitle) ? options.AutoPerformances : options.AutoCompressEnabled)))
                    .Select(x => new Entry
                    {
                        Input = PreferMp4(x.Input),
                        Subtitle = x.Subtitle,
                    })
                    .GroupBy(x => NormalizedKey(x.Input, x.Subtitle), StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.OrderBy(x => x.Input.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                        .First())
                    .Select(x => (x.Input, x.Subtitle)).ToList();
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "[压制] 读取断点任务失败");
                return Array.Empty<(string, string?)>();
            }
        }

        private static string NormalizedKey(string input, string? subtitle)
            => Path.Combine(Path.GetDirectoryName(input) ?? "",
                   Path.GetFileNameWithoutExtension(input)).ToLowerInvariant() +
               "|" + (string.IsNullOrWhiteSpace(subtitle) ? "clean" : SongCut.IsLyricTask(subtitle) ? "lyrics" : "danmaku");

        private static string PreferMp4(string input)
        {
            if (!input.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)) return input;
            var mp4 = Path.ChangeExtension(input, ".mp4");
            if (!File.Exists(input))
            {
                if (CompressRecoveryService.IsTemporary(mp4) || !File.Exists(mp4)) return input;
                var probe = MediaProbe.Probe(mp4);
                return probe != null && probe.DurationSec > .5 && !string.IsNullOrEmpty(probe.VideoCodec) ? mp4 : input;
            }
            return CompressRecoveryService.IsFullVideo(input, mp4) ? mp4 : input;
        }

        // A cancellation is scoped to the current run, including a later FLV -> MP4 remux.
        private static readonly HashSet<string> Cancelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static bool IsCancelled(string input, string? subtitle)
        {
            lock (Gate) return Cancelled.Contains(NormalizedKey(input, subtitle));
        }

        internal static void Remember(string input, string? subtitle, bool cancel)
        {
            lock (Gate)
            {
                var key = NormalizedKey(input, subtitle);
                if (!cancel) { Cancelled.Remove(key); return; }
                Cancelled.Add(key);
                Remove(input, subtitle);
            }
        }

        // Successful uploads can remove both encodes while preserving the recording.
        // Remember the two editions separately, including source and subtitle revisions.
        private static readonly string HistoryPath = Path.Combine(Path.GetDirectoryName(FilePath)!, "compressed_history.json");
        private static Dictionary<string, string>? history;
        private static Dictionary<string, string> History => history ??= File.Exists(HistoryPath)
            ? JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(HistoryPath))
                ?? new Dictionary<string, string>()
            : new Dictionary<string, string>();

        private static string Stamp(string path)
        {
            var f = new FileInfo(path);
            return f.Length + "|" + f.LastWriteTimeUtc.Ticks;
        }

        private static string Revision(string input, string? subtitle) => Stamp(input) +
            (string.IsNullOrWhiteSpace(subtitle) ? "" : "|" + Path.GetFullPath(subtitle).ToLowerInvariant() + "|" + Stamp(subtitle));

        internal static bool Completed(string input, string? subtitle)
        {
            if (SongCut.Performance(input, subtitle)) return false;
            try
            {
                lock (Gate)
                {
                    if (History.TryGetValue(NormalizedKey(input, subtitle), out var revision))
                        return revision == Revision(input, subtitle);
                }
                // Compatibility with retained recordings from versions without compression tags.
                var dir = Path.GetDirectoryName(input);
                var parent = Path.GetFileName(Path.GetDirectoryName(dir));
                return !string.IsNullOrEmpty(parent) && long.TryParse(parent.Split('-')[0], out var id) &&
                    UploadHistoryStore.Contains(id, dir, Path.GetFileNameWithoutExtension(input));
            }
            catch (Exception ex) { Logger.Warning(ex, "[压制] 读取完成记录失败"); return false; }
        }

        internal static void MarkCompleted(string input, string? subtitle)
        {
            if (!MaterialSettings.Enabled || SongCut.Performance(input, subtitle)) return;
            try
            {
                lock (Gate)
                {
                    var key = NormalizedKey(input, subtitle);
                    var revision = Revision(input, subtitle);
                    if (History.TryGetValue(key, out var old) && old == revision) return;
                    var updated = new Dictionary<string, string>(History) { [key] = revision };
                    Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
                    kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(HistoryPath, JsonConvert.SerializeObject(updated));
                    history = updated;
                }
            }
            catch (Exception ex) { Logger.Warning(ex, "[压制] 保存完成记录失败"); }
        }

        internal static void RecordManualBatch(IEnumerable<CompressFileItem> batch)
        {
            lock (Gate)
            {
                var list = ReadRaw();
                foreach (var item in batch)
                {
                    var entry = list.FirstOrDefault(x => string.Equals(x.Input,item.FilePath,StringComparison.OrdinalIgnoreCase)
                        && string.Equals(x.Subtitle,item.SubtitlePath,StringComparison.OrdinalIgnoreCase));
                    if (entry == null)
                    {
                        entry = new Entry { Input=item.FilePath, Subtitle=item.SubtitlePath };
                        list.Add(entry);
                    }
                    entry.StartedManually = true;
                }
                WriteRaw(list);
            }
        }

        public static void Add(string input, string? subtitle)
        {
            lock (Gate)
            {
                var list = ReadRaw();
                if (list.Any(x => string.Equals(x.Input, input, StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(x.Subtitle, subtitle, StringComparison.OrdinalIgnoreCase)))
                    return;
                list.Add(new Entry { Input = input, Subtitle = subtitle });
                WriteRaw(list);
            }
        }

        public static void Remove(string input, string? subtitle)
        {
            lock (Gate)
            {
                var list = ReadRaw();
                if (list.RemoveAll(x => (string.Equals(x.Input, input, StringComparison.OrdinalIgnoreCase) ||
                    (x.Input.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) && string.Equals(Path.ChangeExtension(x.Input,".mp4"),input,StringComparison.OrdinalIgnoreCase))) &&
                    string.Equals(x.Subtitle, subtitle, StringComparison.OrdinalIgnoreCase)) == 0) return;
                WriteRaw(list);
            }
        }

        private static List<Entry> ReadRaw()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<Entry>();
                return JsonConvert.DeserializeObject<List<Entry>>(File.ReadAllText(FilePath))
                       ?? new List<Entry>();
            }
            catch { return new List<Entry>(); }
        }

        private static void WriteRaw(List<Entry> list)
        {
            try
            {
                var dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(FilePath, JsonConvert.SerializeObject(list, Formatting.Indented));
            }
            catch (Exception ex) { Logger.Warning(ex, "[压制] 保存断点任务失败"); }
        }
    }
}
