using System;
using System.IO;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    // Only display and playback preferences. Chat text and repeat actions never persist.
    internal sealed class PlaybackPreferences
    {
        public bool Enabled = true, Stroke = true, Avoid = true, Sc = true, ScRight;
        public double LiveDensity = 100;
        public int LiveDimming;
        public double Size = 22, Opacity = 100, Seconds = 9, ScOpacity = 85, Volume = 60;
        public int Area, Ink, Quality;
        public bool HideMoving, HideColor, HideAdvanced = true, HideFixed, ProtectCaptions, ScaleVideo;
        public int Density, DisplayArea;
        public string BlockKeywords = "";
        public float Rate = 1;

        private static string FileName(bool live) => Path.Combine(AppContext.BaseDirectory,
            live ? "LivePreferences.json" : "VideoPreferences.json");

        public static PlaybackPreferences Load(bool live)
        {
            try
            {
                var file = FileName(live);
                if (File.Exists(file))
                {
                    var value = JsonConvert.DeserializeObject<PlaybackPreferences>(File.ReadAllText(file));
                    if (value != null && value.Size >= 16 && value.Size <= 34 && value.Seconds >= (live ? 3 : 6) &&
                        value.Seconds <= 16 && value.Volume >= 0 && value.Volume <= 100 &&
                        value.Rate >= .5f && value.Rate <= 2 && value.Opacity >= 10 && value.Opacity <= 100 &&
                        value.BlockKeywords != null && value.Density >= 0 && value.Density <= 2 && value.Area >= 0 && value.Area <= 2 && value.Ink >= 0 && value.Ink <= 4 &&
                        value.ScOpacity >= 10 && value.ScOpacity <= 100) return value;
                }
            }
            catch (Exception ex) { Serilog.Log.Debug(ex, "读取播放偏好失败"); }
            return live ? new PlaybackPreferences() : new PlaybackPreferences { Size = 20, Volume = 65, Seconds = 8 };
        }

        public void Save(bool live)
        {
            try
            {
                var file = FileName(live);
                var temp = file + ".tmp";
                File.WriteAllText(temp, JsonConvert.SerializeObject(this));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "保存播放偏好失败"); }
        }
    }
}
