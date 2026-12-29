using System;
using System.Collections.Generic;
using System.IO;
using LibVLCSharp.Shared;
using Newtonsoft.Json;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    // Only applied to interactive playback. Never pass these options to the recorder or encoder.
    internal sealed class PlaybackEffects
    {
        private static string FileName => Path.Combine(AppContext.BaseDirectory, "PlaybackEffects.json");
        internal static PlaybackEffects Current { get; } = Load();
        public bool Hardware { get; set; } = true;
        public bool Picture { get; set; }
        public bool Voice { get; set; }
        public bool LocalSubtitles { get; set; }

        private static PlaybackEffects Load()
        {
            try
            {
                if (File.Exists(FileName))
                    return JsonConvert.DeserializeObject<PlaybackEffects>(File.ReadAllText(FileName)) ?? new PlaybackEffects();
            }
            catch (Exception ex) { Log.Warning(ex, "读取播放增强设置失败"); }
            return new PlaybackEffects();
        }

        internal void Save()
        {
            var temp = FileName + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(this));
            if (File.Exists(FileName)) File.Replace(temp, FileName, null);
            else File.Move(temp, FileName);
        }

        internal LibVLC CreateEngine(params string[] defaults)
        {
            var options = new List<string>(defaults) { Hardware ? "--avcodec-hw=any" : "--avcodec-hw=none" };
            if (Picture)
            {
                // A mild luma-only sharpen after debanding avoids amplifying flat gradients.
                options.Add("--video-filter=gradfun:sharpen");
                options.Add("--gradfun-strength=1.0");
                options.Add("--sharpen-sigma=0.08");
            }
            try { return new LibVLC(options.ToArray()); }
            catch (VLCException ex)
            {
                Log.Warning(ex, "增强模式不可用，使用标准播放");
                return new LibVLC(defaults);
            }
        }

        internal void Configure(MediaPlayer player)
        {
            player.EnableHardwareDecoding = Hardware;
            if (!Voice) return;
            try
            {
                using var eq = new Equalizer();
                eq.SetPreamp(-3f);
                for (uint band = 0; band < eq.BandCount; band++)
                {
                    float hz = eq.BandFrequency(band);
                    eq.SetAmp(hz < 150 ? -2f : hz < 400 ? -1f : hz < 900 ? 1f : hz <= 4000 ? 3f : 0f, band);
                }
                if (!player.SetEqualizer(eq)) Log.Warning("人声增强不可用，使用原声");
            }
            catch (VLCException ex) { Log.Warning(ex,"人声增强不可用，使用原声"); }
        }

        internal void SetLocalSubtitle(Media media, string? file)
        {
            media.AddOption(":no-sub-autodetect-file");
            if (LocalSubtitles && !string.IsNullOrEmpty(file))
            {
                foreach (var ext in new[] { ".srt", ".ass", ".ssa" })
                {
                    var path = Path.ChangeExtension(file, ext);
                    if (ext==".ass" && !File.Exists(path) && Path.GetFileName(file)=="直播录像.mp4")
                        path=Path.Combine(Path.GetDirectoryName(file)!,"直播弹幕.ass");
                    if (!File.Exists(path)) continue;
                    media.AddOption(":sub-file=" + Path.GetFullPath(path));
                    return;
                }
            }
            media.AddOption(":sub-track=-1");
        }
    }
}
