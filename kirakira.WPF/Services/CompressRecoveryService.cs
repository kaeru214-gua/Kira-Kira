using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>扫描录制目录，找出缺少纯净版/弹幕版产物的待压制任务。</summary>
    public static class CompressRecoveryService
    {
        public static IReadOnlyList<(string Input, string? Subtitle)> FindUnfinished(
            string workDirectory, TimeSpan maxAge, ISet<string>? ready = null)
        {
            var result = new List<(string, string?)>();
            if (string.IsNullOrWhiteSpace(workDirectory) || !Directory.Exists(workDirectory))
                return result;

            var cutoff = maxAge == TimeSpan.MaxValue ? DateTime.MinValue : DateTime.Now - maxAge;
            foreach (var streamerDir in Directory.EnumerateDirectories(workDirectory))
            {
                try
                {
                    if (!RecordingArchive.Room(streamerDir, out var roomId)) continue;
                    foreach (var titleDir in Directory.EnumerateDirectories(streamerDir))
                    {
                        if (!RecordingArchive.Session(titleDir)) continue;
                        var files = Directory.EnumerateFiles(titleDir).Where(IsRecording).ToArray();
                        var mp4s = files.Where(p => p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)).ToList();
                        var flvs = files.Except(mp4s).ToList();
                        var merged = flvs.Where(IsMerged).ToList();
                        // Unmerged FLV fragments must first pass through the recorder's merge queue.
                        var candidates = new HashSet<string>(mp4s, StringComparer.OrdinalIgnoreCase);
                        foreach (var flv in flvs)
                        {
                            var mp4 = Path.ChangeExtension(flv, ".mp4");
                            if (candidates.Contains(mp4) && IsFullVideo(flv, mp4)) continue;
                            candidates.Remove(mp4);
                            if (IsMerged(flv) || (merged.Count == 0 && flvs.Count == 1 && !mp4s.Any(IsMerged)))
                                candidates.Add(flv);
                        }
                        foreach (var source in candidates)
                        {
                            try
                            {
                                var written = File.GetLastWriteTime(source);
                                if (written < cutoff || (written > DateTime.Now.AddMinutes(-1) && ready?.Contains(source) != true)
                                    || !IsComplete(source)) continue;
                                var name = Path.GetFileNameWithoutExtension(source);
                                if (UploadHistoryStore.Contains(roomId, titleDir, name)) continue;
                                var ass = Path.ChangeExtension(source, ".ass");
                                void CheckEdition(string? sub, string suffix)
                                {
                                    if (!HasVariant(source, titleDir, name, suffix))
                                        result.Add((source, sub));
                                }
                                CheckEdition(null, "【纯净版】");
                                if (File.Exists(ass)) CheckEdition(ass, "【弹幕版】");
                            }
                            catch (IOException) { }
                            catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                catch { }
            }
            return result;
        }

        private static bool IsMerged(string path) =>
            Path.GetFileName(path).IndexOf("-merged-", StringComparison.OrdinalIgnoreCase) >= 0;

        internal static bool IsTemporary(string path)
        {
            var name = Path.GetFileName(path);
            return name.StartsWith("~", StringComparison.Ordinal) ||
                new[] { ".partial.", ".part.", ".tmp.", ".temp.", ".incomplete-" }
                    .Any(marker => name.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static bool IsRecording(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var name = Path.GetFileNameWithoutExtension(path);
            return (ext == ".mp4" || ext == ".flv") && !IsTemporary(path) &&
                !name.Contains("-clip-") && !name.EndsWith(".kiracaption",StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".kiradance", StringComparison.OrdinalIgnoreCase) && !name.Equals("防撞", StringComparison.OrdinalIgnoreCase) &&
                !new[] { "【纯净版】", "【弹幕版】", "【歌词版】", "【翻跳版】" }.Any(name.Contains);
        }

        internal static bool HasVariant(string source, string dir, string baseName, string suffix)
        {
            try
            {
                return new[] { ".mp4", ".mkv", ".flv", ".ts" }.Select(ext => Path.Combine(dir, baseName + suffix + ext))
                    .Any(path => IsFullVideo(source, path));
            }
            catch
            {
                return false;
            }
        }

        internal static bool IsFullVideo(string source, string output)
        {
            if (!File.Exists(source) || !File.Exists(output)) return false;
            var input = MediaProbe.Probe(source);
            var result = MediaProbe.Probe(output);
            if (input == null || result == null || input.DurationSec <= .5 ||
                string.IsNullOrEmpty(result.VideoCodec)) return false;
            // Allow container timestamps and audio padding, but never accept a short fragment.
            double tolerance = Math.Min(2, Math.Max(.15, input.DurationSec * .002));
            return Math.Abs(input.DurationSec - result.DurationSec) <= tolerance;
        }

        private static bool IsComplete(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length <= 0) return false;
                return (MediaProbe.Probe(path)?.DurationSec ?? 0) > 0;
            }
            catch { return false; }
        }
    }
}
