using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>视频压制参数（完整对齐 ShanaEncoder 6.0 快速设置；默认按横/竖屏自动选 4K 或 1080p 竖版）。</summary>
    public sealed class VideoCompressOptions
    {
        // ===== 容器 =====
        public string Container { get; set; } = "mp4";

        // ===== 视频编码 =====
        public string VideoCodec { get; set; } = "h264_nvenc";
        public string Profile { get; set; } = "baseline";        // none|baseline|main|high|high444p
        public string Level { get; set; } = "auto";              // auto|1.0 ... 6.2
        public string VideoPreset { get; set; } = "p4";          // default..p7
        public string VideoTune { get; set; } = "hq";            // hq|ll|ull|lossless

        // ===== 码率 =====
        public string RateMode { get; set; } = "bitrate";        // quality|quantizer|bitrate
        public bool DefaultRates {get;set;}=true;
        public int BulletKbps {get;set;}=20000;
        public int HorizontalPreset {get;set;}=2160;
        public int VerticalPreset {get;set;}=1080;
        public int RadioWidth {get;set;}=1080;
        public int RadioHeight {get;set;}=1920;
        public bool CustomRadio {get;set;}
        internal VideoCompressOptions ForInput(MediaInfo? info,bool bullets)
        {
            var copy=(VideoCompressOptions)MemberwiseClone();
            bool radio=info!=null && info.Width>0 && info.Height>info.Width;
            if(radio){copy.Fps=60;copy.FpsMode="cfr";}
            if(DefaultRates){
                double kb=info?.VideoKbps??0;
                if(kb<=0 && info!=null && info.DurationSec>0){
                    int.TryParse(info.AudioBitrate?.Replace("Kbps",""),out int audio);
                    kb=info.SizeBytes*.008/info.DurationSec-audio;
                }
                int clean=radio?1000:1000*(int)Math.Max(1,Math.Min(100000,Math.Ceiling(kb/1000d)));
                copy.VideoBitrateKbps=clean*(bullets?2:1);
            }else if(bullets)copy.VideoBitrateKbps=BulletKbps;
            return copy;
        }
        public int VideoBitrateKbps { get; set; } = 10000;
        public int Quality { get; set; } = 23;                   // 质量模式（NVENC: -cq / x264: -crf）
        public int Quantizer { get; set; } = 23;                 // 量化器模式（-qp）
        public string RateControl { get; set; } = "const";       // const|variable（-shanarcmode）

        // ===== 帧 =====
        public int Fps { get; set; } = 60;
        public string FpsMode { get; set; } = "cfr";             // cfr|vfr
        public int KeyframeInterval { get; set; } = 10;          // 关键帧（秒）

        // ===== 画面 =====
        /// <summary>
        /// 输出分辨率模式：
        /// auto = 按源文件方向自动（横屏 3840×2160，竖屏 1080×1920）；
        /// manual = 使用 OutputWidth/OutputHeight；source = 保持源文件分辨率。
        /// </summary>
        public string ResolutionMode { get; set; } = "auto";
        public int OutputWidth { get; set; } = 1920;
        public int OutputHeight { get; set; } = 1080;
        public string ScaleFilter { get; set; } = "bicubic";
        public bool HdrToSdr { get; set; } = true;

        /// <summary>自动模式的横屏规格（4K）。</summary>
        public const int LandscapeWidth = 3840;
        public const int LandscapeHeight = 2160;

        /// <summary>自动模式的竖屏规格（1080p 竖版）。</summary>
        public const int PortraitWidth = 1080;
        public const int PortraitHeight = 1920;

        /// <summary>按当前模式 + 源尺寸算出输出尺寸；返回 null 表示沿用源尺寸。</summary>
        public (int W, int H)? ResolveOutputSize(int sourceWidth, int sourceHeight)
        {
            if(sourceHeight>sourceWidth && sourceWidth>0){
                if(CustomRadio)return (Even(RadioWidth,1080),Even(RadioHeight,1920));
                return VerticalPreset switch{480=>(480,854),720=>(720,1280),_=>(1080,1920)};
            }
            switch ((this.ResolutionMode ?? "auto").Trim().ToLowerInvariant())
            {
                case "source":
                    return null;
                case "manual":
                    return (Even(this.OutputWidth, 1920), Even(this.OutputHeight, 1080));
                default:
                    // 探测不到源尺寸时保持源分辨率，避免把竖屏误判成横屏拉成 4K
                    if (sourceWidth <= 0 || sourceHeight <= 0) return null;
                    return HorizontalPreset switch{480=>(854,480),720=>(1280,720),1080=>(1920,1080),1440=>(2560,1440),_=>(3840,2160)};
            }
        }

        private static int Even(int v, int fallback)
        {
            if (v <= 1) v = fallback;
            return v % 2 == 0 ? v : v + 1;
        }

        // ===== 音频 =====
        public string AudioCodec { get; set; } = "libfdk_aac";
        public string AacProfile { get; set; } = "aac_low";      // aac_low|aac_he|aac_he_v2
        public int AudioBitrateKbps { get; set; } = 512;
        public int AudioChannels { get; set; } = 2;              // 0=原版
        public int SampleRate { get; set; } = 48000;

        // ===== 自动化 =====
        public bool AutoPerformances { get; set; }
        public bool ScanSavedPerformances { get; set; }
        public bool PerformancesOnline { get; set; }
        public bool PublishPerformances { get; set; }
        public bool AutoCompressEnabled { get; set; } = false;

        private static string Quote(string s) => "\"" + s.Replace("\"", "\\\"") + "\"";
        private static string Num(int v) => v.ToString(CultureInfo.InvariantCulture);
        private static string Esc(string s) => s.Replace('\\', '/').Replace(":", "\\:").Replace("'", "\\'");

        private void AddVideoEncoder(List<string> a)
        {
            a.Add("-c:v");
            a.Add(VideoCodec);
            if (!string.IsNullOrWhiteSpace(Profile) && Profile != "none") { a.Add("-profile:v"); a.Add(Profile); }
            if (!string.IsNullOrWhiteSpace(Level) && !string.Equals(Level, "auto", StringComparison.OrdinalIgnoreCase)) { a.Add("-level:v"); a.Add(Level); }
            // The quick settings dialog also offers NVENC-only presets and tuning.
            var software = VideoCodec == "libx264" || VideoCodec == "libx265";
            if (software && (VideoPreset == "default" || System.Text.RegularExpressions.Regex.IsMatch(VideoPreset ?? "", "^p[1-7]$")))
            { a.Add("-preset:v"); a.Add("medium"); }
            else if (!string.IsNullOrWhiteSpace(VideoPreset)) { a.Add("-preset:v"); a.Add(VideoPreset); }
            if (!string.IsNullOrWhiteSpace(VideoTune) && !(software && (VideoTune == "hq" || VideoTune == "ll" || VideoTune == "ull" || VideoTune == "lossless"))) { a.Add("-tune:v"); a.Add(VideoTune); }

            // 码率模式：质量 / 量化器 / 比特率
            switch ((RateMode ?? "bitrate").ToLowerInvariant())
            {
                case "quality":
                    // 质量模式：NVENC 用 CQ（-rc vbr -cq），x264/x265 用 CRF
                    if (VideoCodec.IndexOf("nvenc", StringComparison.OrdinalIgnoreCase) >= 0)
                    { a.Add("-rc:v"); a.Add("vbr"); a.Add("-cq:v"); a.Add(Num(Quality)); }
                    else
                    { a.Add("-crf:v"); a.Add(Num(Quality)); }
                    break;
                case "quantizer":
                    // 量化器模式：恒定 QP
                    if (VideoCodec.IndexOf("nvenc", StringComparison.OrdinalIgnoreCase) >= 0)
                    { a.Add("-rc:v"); a.Add("constqp"); a.Add("-qp:v"); a.Add(Num(Quantizer)); }
                    else
                    { a.Add("-qp:v"); a.Add(Num(Quantizer)); }
                    break;
                default:
                    a.Add("-b:v"); a.Add(Num(VideoBitrateKbps) + "k");
                    // 比特率模式：CBR / VBR（NVENC 用 -rc）
                    if (VideoCodec.IndexOf("nvenc", StringComparison.OrdinalIgnoreCase) >= 0
                        && !string.IsNullOrWhiteSpace(RateControl))
                    {
                        a.Add("-rc:v");
                        a.Add(string.Equals(RateControl, "const", StringComparison.OrdinalIgnoreCase) ? "cbr" : "vbr");
                    }
                    break;
            }
        }

        // The join filter already sets size, frame rate and timestamps. Reuse
        // compression's encoder, but preserve the highest source bitrate, without adding another scale or fps filter.
        internal VideoCompressOptions ForJoin(int highestKbps, bool hardware)
        {
            if (highestKbps <= 0) throw new ArgumentOutOfRangeException(nameof(highestKbps));
            var o = (VideoCompressOptions)MemberwiseClone();
            o.VideoBitrateKbps = highestKbps;
            o.RateMode = "bitrate";
            o.VideoCodec = hardware ? "h264_nvenc" : "libx264";
            if (o.Profile != "baseline" && o.Profile != "main" && o.Profile != "high")
                o.Profile = "high";
            if (!hardware || !System.Text.RegularExpressions.Regex.IsMatch(o.VideoPreset ?? "", "^p[1-7]$"))
                o.VideoPreset = hardware ? "p4" : "veryfast";
            if (o.VideoTune != "ll" && o.VideoTune != "ull") o.VideoTune = "hq";
            if (!hardware) o.VideoTune = "";
            o.Level = "auto";
            return o;
        }

        internal string JoinEncoderArguments(double fps)
        {
            var args = new List<string>();
            AddVideoEncoder(args);
            // Do not carry a B-frame reordering delay across splice points.
            args.Add("-bf:v"); args.Add("0");
            if (KeyframeInterval > 0)
            {
                args.Add("-g:v");
                args.Add(Num(Math.Max(1, (int)Math.Round(KeyframeInterval * fps))));
            }
            return string.Join(" ", args);
        }

        private List<string> BuildTokens(string input, string output, string? subtitlePath,
            int sourceWidth, int sourceHeight, int segmentStart)
        {
            var vf = new List<string>();

            // 分辨率：auto = 按横/竖屏选规格；manual = 固定尺寸；source = 保持源尺寸
            // 宽高规整为偶数（H.264 要求）
            if (this.ResolveOutputSize(sourceWidth, sourceHeight) is { } size)
            {
                // 等比缩放后补边到目标尺寸：16:9 / 9:16 源正好铺满，其它比例不会被拉变形
                vf.Add("scale=" + Num(size.W) + ":" + Num(size.H) + ":flags=" + ScaleFilter
                       + ":force_original_aspect_ratio=decrease");
                vf.Add("pad=" + Num(size.W) + ":" + Num(size.H) + ":(ow-iw)/2:(oh-ih)/2:color=black");
            }
            else
            {
                vf.Add("scale=trunc(iw/2)*2:trunc(ih/2)*2:flags=" + ScaleFilter);
            }

            // 注：标准 FFmpeg 无 shanatonemap 滤镜；B 站源为 SDR，无需色调映射

            if (!string.IsNullOrWhiteSpace(subtitlePath))
            {
                // Input seeking resets frame PTS. Render ASS/SRT at the original media time.
                if (segmentStart > 0) vf.Add("setpts=PTS+" + Num(segmentStart * CompressionCheckpoint.Seconds) + "/TB");
                vf.Add("subtitles='" + Esc(subtitlePath!) + "'");
                if (segmentStart > 0) vf.Add("setpts=PTS-" + Num(segmentStart * CompressionCheckpoint.Seconds) + "/TB");
            }

            vf.Add("setsar=1/1");

            var a = new List<string>
            {
                "-hide_banner", "-y",
                "-hwaccel", "auto",
                "-i", input,
                "-vf", string.Join(",", vf),
                "-af", "aresample=" + Num(SampleRate) + ":resampler=soxr",
            };
            if (segmentStart > 0)
                a.InsertRange(a.IndexOf("-i"), new[] { "-ss", Num(segmentStart * CompressionCheckpoint.Seconds) });
            AddVideoEncoder(a);
            if (Fps > 0) { a.Add("-r:v"); a.Add(Num(Fps)); }
            if (!string.IsNullOrWhiteSpace(FpsMode)) { a.Add("-fps_mode"); a.Add(FpsMode); }

            // 关键帧间隔：N 秒 → 标准 -g（帧数 = 秒 × 帧率）
            if (KeyframeInterval > 0)
            {
                var fps = Fps > 0 ? Fps : 60;
                a.Add("-g:v"); a.Add(Num(KeyframeInterval * fps));
            }

            a.Add("-c:a"); a.Add(AudioCodec);
            if (!string.IsNullOrWhiteSpace(AacProfile)) { a.Add("-profile:a"); a.Add(AacProfile); }
            if (AudioChannels > 0) { a.Add("-ac"); a.Add(Num(AudioChannels)); }
            a.Add("-b:a"); a.Add(Num(AudioBitrateKbps) + "k");
            a.Add("-ar"); a.Add(Num(SampleRate));

            if (segmentStart >= 0)
            {
                var seconds = Num(CompressionCheckpoint.Seconds);
                a.AddRange(new[] { "-map", "0:V:0", "-map", "0:a:0?", "-force_key_frames", "expr:gte(t,n_forced*" + seconds + ")",
                    "-avoid_negative_ts", "disabled", "-f", "segment", "-segment_format", "mp4", "-segment_time", seconds,
                    "-segment_start_number", Num(segmentStart), "-reset_timestamps", "1" });
            }
            else { a.Add("-f"); a.Add(string.IsNullOrWhiteSpace(Container) ? "mp4" : Container); }
            a.Add("-sn"); a.Add("-map_metadata"); a.Add("-1"); a.Add("-map_chapters"); a.Add("-1");
            a.Add("-progress"); a.Add("pipe:1");
            a.Add("-nostats");
            a.Add(output);
            return a;
        }

        public string BuildArguments(string input, string output, string? subtitlePath,
            int sourceWidth = 0, int sourceHeight = 0, int segmentStart = -1)
        {
            var tokens = BuildTokens(input, output, subtitlePath, sourceWidth, sourceHeight, segmentStart);
            var sb = new StringBuilder();
            foreach (var t in tokens)
            {
                if (sb.Length > 0) sb.Append(' ');
                if (t.IndexOfAny(new[] { ' ', '"', '\t' }) >= 0) sb.Append(Quote(t));
                else sb.Append(t);
            }
            return sb.ToString();
        }
    }

    /// <summary>压制设置持久化（页面与自动压制共用）。</summary>
    public static class VideoCompressSettings
    {
        private static readonly ILogger logger = Log.ForContext(typeof(VideoCompressSettings));
        private static readonly object sync = new object();
        private static VideoCompressOptions? current;

        private static string ConfigPath =>
            Path.Combine(AppContext.BaseDirectory, "VideoCompressSettings.json");

        public static VideoCompressOptions Current
        {
            get
            {
                lock (sync)
                {
                    if (current == null) current = Load();
                    return current;
                }
            }
        }

        private static VideoCompressOptions Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var o = JsonConvert.DeserializeObject<VideoCompressOptions>(File.ReadAllText(ConfigPath));
                    if (o != null) return o;
                }
            }
            catch (Exception ex) { logger.Warning(ex, "[压制] 读取设置失败，使用默认值"); }
            return new VideoCompressOptions();
        }

        public static void Save()
        {
            try
            {
                lock (sync)
                {
                    File.WriteAllText(ConfigPath,
                        JsonConvert.SerializeObject(current ?? new VideoCompressOptions(), Formatting.Indented));
                }
            }
            catch (Exception ex) { logger.Warning(ex, "[压制] 保存设置失败"); }
        }
    }
}
