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
            string workDirectory, TimeSpan maxAge)
        {
            var result = new List<(string, string?)>();
            if (string.IsNullOrWhiteSpace(workDirectory) || !Directory.Exists(workDirectory))
                return result;

            var cutoff = DateTime.Now - maxAge;
            foreach (var streamerDir in Directory.EnumerateDirectories(workDirectory))
            {
                try
                {
                    if (Directory.GetLastWriteTime(streamerDir) < cutoff) continue;
                    foreach (var titleDir in Directory.EnumerateDirectories(streamerDir))
                    {
                        if (Directory.GetLastWriteTime(titleDir) < cutoff) continue;
                        var flvs = Directory.EnumerateFiles(titleDir, "*.flv")
                            .Where(p => Path.GetFileName(p).IndexOf("-merged-", StringComparison.OrdinalIgnoreCase) < 0)
                            .ToList();
                        var merged = Directory.EnumerateFiles(titleDir, "*-merged-*.flv")
                            .OrderByDescending(File.GetLastWriteTime)
                            .FirstOrDefault();
                        if (merged == null && flvs.Count > 1) continue; // 等自动合并先处理

                        var basePath = merged ?? flvs.FirstOrDefault();
                        // 没有 FLV 时也支持已经保留下来的 MP4 源。
                        if (basePath == null)
                            basePath = Directory.EnumerateFiles(titleDir, "*.mp4")
                                .Where(p => !Path.GetFileName(p).Contains("【纯净版】")
                                            && !Path.GetFileName(p).Contains("【弹幕版】"))
                                .OrderByDescending(File.GetLastWriteTime)
                                .FirstOrDefault();
                        if (basePath == null) continue;
                        var mp4Path = Path.ChangeExtension(basePath, ".mp4");
                        if (basePath != mp4Path && IsFullVideo(basePath, mp4Path)) basePath = mp4Path;
                        // 仍在写入的录制文件、损坏的源文件不要抢先压制。
                        if (File.GetLastWriteTime(basePath) > DateTime.Now.AddMinutes(-1)) continue;
                        if (!IsComplete(basePath)) continue;

                        var dir = Path.GetDirectoryName(basePath) ?? titleDir;
                        var baseName = Path.GetFileNameWithoutExtension(basePath);
                        var ass = Path.ChangeExtension(basePath, ".ass");

                        if (!HasVariant(basePath, dir, baseName, "【纯净版】"))
                            result.Add((basePath, null));
                        if (!HasVariant(basePath, dir, baseName, "【弹幕版】") && File.Exists(ass))
                            result.Add((basePath, ass));
                    }
                }
                catch { }
            }
            return result;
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
