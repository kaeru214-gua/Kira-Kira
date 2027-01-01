using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Linq;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>
    /// 扫描本地已经压制完成、但还没有成功投稿的录播。
    /// 不要求原始 FLV/MP4 还在，只要求对应的压制产物完整可读。
    /// </summary>
    public static class UploadPendingService
    {
        public sealed class Entry
        {
            public string BasePath { get; set; } = "";
            public string TitleFolder { get; set; } = "";
            public string Title { get; set; } = "";
            public DateTimeOffset StartTime { get; set; }
            public long RoomId { get; set; }
        }

        public static IReadOnlyList<Entry> Find(string workDirectory, TimeSpan maxAge,
            TimeSpan? minAge = null)
        {
            var result = new List<Entry>();
            if (string.IsNullOrWhiteSpace(workDirectory) || !Directory.Exists(workDirectory))
                return result;

            var cutoff = maxAge == TimeSpan.MaxValue ? DateTime.MinValue : DateTime.Now - maxAge;
            var youngest = minAge ?? TimeSpan.FromMinutes(10);
            foreach (var streamerDir in Directory.EnumerateDirectories(workDirectory))
            {
                try
                {
                    if (!RecordingArchive.Room(streamerDir, out _) || Directory.GetLastWriteTime(streamerDir) < cutoff) continue;
                    var folderName = Path.GetFileName(streamerDir);
                    if (!long.TryParse(folderName.Split('-')[0], out var roomId)) continue;

                    foreach (var titleDir in Directory.EnumerateDirectories(streamerDir))
                    {
                        if (!RecordingArchive.Session(titleDir)) continue;
                        if (Directory.GetLastWriteTime(titleDir) < cutoff) continue;
                        var outputs = Directory.EnumerateFiles(titleDir)
                            .Select(path => new
                            {
                                Path = path,
                                Name = Path.GetFileName(path),
                                Clean = Path.GetFileName(path).IndexOf("【纯净版】", StringComparison.Ordinal) >= 0,
                                Danmaku = Path.GetFileName(path).IndexOf("【弹幕版】", StringComparison.Ordinal) >= 0,
                            })
                            .Where(x => (x.Clean || x.Danmaku) &&
                                (Path.GetFileNameWithoutExtension(x.Name).EndsWith("【纯净版】",StringComparison.Ordinal) ||
                                 Path.GetFileNameWithoutExtension(x.Name).EndsWith("【弹幕版】",StringComparison.Ordinal)))
                            .ToList();

                        foreach (var group in outputs.GroupBy(x => BaseName(x.Name), StringComparer.OrdinalIgnoreCase))
                        {
                            var baseName = group.Key;
                            if (string.IsNullOrWhiteSpace(baseName)) continue;

                            var complete = group.Where(x => IsComplete(x.Path)).ToList();
                            if (complete.Count == 0) continue;

                            var hasClean = complete.Any(x => x.Clean);
                            var hasDanmaku = complete.Any(x => x.Danmaku);
                            var basePath = FindBasePath(titleDir, baseName);
                            var assPath = Path.ChangeExtension(basePath, ".ass");
                            var expectsDanmaku = File.Exists(assPath);
                            if (expectsDanmaku && (!hasClean || !hasDanmaku)) continue;
                            if (!expectsDanmaku && !hasClean && !hasDanmaku) continue;

                            // 正在写入或刚写完的产物先不抢。
                            if (complete.Any(x => DateTime.Now - File.GetLastWriteTime(x.Path) < youngest))
                                continue;
                            if (UploadHistoryStore.Contains(roomId, titleDir, baseName)||
                                UploadHistoryStore.Protected(Path.Combine(titleDir,baseName+".mp4"))) continue;
                            if (!BiliUploadSettings.AllowMissingIntro && !BiliUploadOrchestrator.HasFangzhuang(basePath)){
                                UploadHistoryStore.Waiting(basePath,"等待防撞视频 · 补齐或在设置中允许无防撞投稿");
                                continue;
                            }
                            if (IsCompressionActive(baseName, titleDir)) continue;

                            result.Add(new Entry
                            {
                                BasePath = basePath,
                                StartTime = RecordingStart(basePath, complete[0].Path),
                                TitleFolder = titleDir,
                                Title = Path.GetFileName(titleDir),
                                RoomId = roomId,
                            });
                        }
                    }
                }
                catch { }
            }
            return result.OrderBy(x=>x.StartTime).ThenBy(x=>x.BasePath,StringComparer.OrdinalIgnoreCase).ToArray();
        }

        internal static DateTimeOffset RecordingStart(string path, string output)
        {
            var xml=Path.ChangeExtension(path,".xml");
            if(File.Exists(xml)){
                try{
                    using var reader=XmlReader.Create(xml,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=1024*1024});
                    while(reader.Read()){
                        if(reader.NodeType!=XmlNodeType.Element || reader.Depth!=1)continue;
                        if(reader.Name=="d")break;
                        if(reader.Name.EndsWith("RecordInfo",StringComparison.Ordinal) &&
                            DateTimeOffset.TryParse(reader.GetAttribute("start_time"),CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeLocal,out var started))return started;
                    }
                }catch(Exception ex) when(ex is IOException || ex is XmlException || ex is UnauthorizedAccessException){}
            }
            var m=Regex.Match(Path.GetFileNameWithoutExtension(path),@"(?<!\d)(20\d{6})[-_](\d{6})(?:[-_](\d{3}))?(?!\d)");
            if(m.Success && DateTime.TryParseExact(m.Groups[1].Value+m.Groups[2].Value+m.Groups[3].Value.PadRight(3,'0'),
                "yyyyMMddHHmmssfff",CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var dt))
                return new DateTimeOffset(dt);
            return new DateTimeOffset(File.GetCreationTimeUtc(File.Exists(path)?path:output));
        }

        private static string BaseName(string fileName)
        {
            var index = fileName.IndexOf("【纯净版】", StringComparison.Ordinal);
            if (index < 0) index = fileName.IndexOf("【弹幕版】", StringComparison.Ordinal);
            return index <= 0 ? "" : fileName.Substring(0, index);
        }

        private static string FindBasePath(string titleDir, string baseName)
        {
            foreach (var ext in new[] { ".flv", ".mp4", ".mkv", ".ts" })
            {
                var path = Path.Combine(titleDir, baseName + ext);
                if (File.Exists(path)) return path;
            }
            // 原始文件可能已经清理；上传器只需要目录和基础名来查找压制产物。
            return Path.Combine(titleDir, baseName + ".mp4");
        }

        private static bool IsComplete(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length <= 0) return false;
                return (MediaProbe.Probe(path)?.DurationSec ?? 0) > 0.5;
            }
            catch { return false; }
        }

        private static bool IsCompressionActive(string baseName, string titleDir)
        {
            try
            {
                var key = Path.Combine(titleDir, baseName).ToLowerInvariant();
                return CompressSession.Instance.Items.Any(x =>
                    Path.Combine(Path.GetDirectoryName(x.FilePath) ?? "",
                        Path.GetFileNameWithoutExtension(x.FilePath)).ToLowerInvariant() == key
                    && (x.StatusText == "等待" || x.StatusText == "压制中"));
            }
            catch { return false; }
        }
    }
}
