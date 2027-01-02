using System;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;

#nullable enable
namespace kirakira.WPF.Services
{
    internal enum CompressionState { Waiting, Scheduled, Running, Yielding, Stopped, Failed, Done }

    /// <summary>压制列表中的一行。</summary>
    public sealed class CompressFileItem : INotifyPropertyChanged
    {
        private CompressionState state;
        private string subtitleText = "";
        private string presetText = "自定义";

        public CompressFileItem(string filePath)
        {
            this.FilePath = filePath;
            this.Name = Path.GetFileName(filePath);
            this.Info = MediaProbe.Probe(filePath);
            try { RecordingTime=UploadPendingService.RecordingStart(filePath,filePath); }
            catch (IOException) { RecordingTime=DateTimeOffset.MaxValue; }
            catch (UnauthorizedAccessException) { RecordingTime=DateTimeOffset.MaxValue; }
        }

        internal DateTimeOffset RecordingTime { get; }
        internal volatile bool Stopped;
        internal bool Automatic;
        internal bool Committed { get; set; }
        internal bool Disambiguate { get; set; }
        internal string OutputStem => Disambiguate ? Path.GetFileName(FilePath) : Path.GetFileNameWithoutExtension(FilePath);
        public string FilePath { get; }
        public string Name { get; }
        public MediaInfo? Info { get; }
        public string? SubtitlePath { get; set; }

        public string Edition => string.IsNullOrWhiteSpace(SubtitlePath) ? "纯净版" : "弹幕版";
        public string DurationText => this.Info?.DurationText ?? "--:--";
        public string FormatText => this.Info?.Format ?? "";

        public string SubtitleText
        {
            get => this.subtitleText;
            set { this.subtitleText = value; this.Raise(nameof(SubtitleText)); this.Raise(nameof(Edition)); }
        }

        public string PresetText
        {
            get => this.presetText;
            set { this.presetText = value; this.Raise(nameof(PresetText)); }
        }

        internal CompressionState State
        {
            get => state;
            set
            {
                if(state==value)return;
                state=value;
                Raise(nameof(StatusText));
                Raise(nameof(StatusBrush));
            }
        }

        internal bool AwaitingOutput => !Stopped && !Committed &&
            (State==CompressionState.Waiting || State==CompressionState.Scheduled ||
             State==CompressionState.Running || State==CompressionState.Yielding);
        public string StatusText => State switch
        {
            CompressionState.Done=>"完成", CompressionState.Failed=>"失败",
            CompressionState.Running=>"压制中", CompressionState.Yielding=>"暂停 · 切片优先",
            CompressionState.Stopped=>"已停止", CompressionState.Scheduled=>"等待时段",
            _=>"等待"
        };

        public Brush StatusBrush => State switch
        {
            CompressionState.Done => Brushes.ForestGreen,
            CompressionState.Failed => Brushes.Red,
            CompressionState.Running => Brushes.DodgerBlue,
            _ => Brushes.Gray,
        };

        /// <summary>输入侧信息（多行）。</summary>
        public string InputInfoText
        {
            get
            {
                var i = this.Info;
                if (i == null) return "输入：解析失败";
                return "输入：" + i.Format + ", " + i.DurationText + ", " + i.SizeText + "\n"
                     + "视频：" + i.VideoText + "\n"
                     + "音频：" + i.AudioText;
            }
        }

        /// <summary>输出侧信息（按当前设置推算）。</summary>
        public string OutputInfoText
        {
            get
            {
                var i = this.Info;
                if (i == null) return "输出：-";
                var o = VideoCompressSettings.Current.ForInput(i,!string.IsNullOrWhiteSpace(SubtitlePath) && !SongCut.IsLyricTask(SubtitlePath));

                var v = (o.VideoCodec ?? "").ToUpperInvariant();
                if (v.EndsWith("_NVENC")) v = v.Replace("_NVENC", " (NVENC)");
                var size=o.ResolveOutputSize(i.Width,i.Height);
                var res=size.HasValue?$"{size.Value.W}×{size.Value.H}":"源分辨率";
                var fps = o.Fps > 0 ? o.Fps + "fps(" + (o.FpsMode == "cfr" ? "CFR" : "VFR") + ")"
                                    : i.Fps.ToString("0.##") + "fps";
                var br = o.RateMode switch
                {
                    "quality" => "CQ " + o.Quality,
                    "quantizer" => "QP " + o.Quantizer,
                    _ => o.VideoBitrateKbps + "Kbps",
                };
                var a = (o.AudioCodec ?? "").ToUpperInvariant();
                if (a.Contains("FDK")) a = "AAC";
                var ch = o.AudioChannels > 0 ? o.AudioChannels + "ch" : i.Channels + "ch";

                return "输出：" + o.Container + ", " + i.DurationText + ", 约 " + EstimateSizeText + "\n"
                     + "视频：" + v + ", " + res + ", " + fps + ", " + br + "\n"
                     + "音频：" + a + ", " + o.SampleRate + "Hz, " + ch + ", " + o.AudioBitrateKbps + "Kbps";
            }
        }

        private string EstimateSizeText
        {
            get
            {
                var i = this.Info;
                if (i == null || i.DurationSec <= 0) return "-";
                var o = VideoCompressSettings.Current.ForInput(i,!string.IsNullOrWhiteSpace(SubtitlePath) && !SongCut.IsLyricTask(SubtitlePath));
                var kbps = o.RateMode == "bitrate" ? o.VideoBitrateKbps : 0;
                if (kbps <= 0) return "（质量模式）";
                var bytes = (long)((kbps + o.AudioBitrateKbps) * 1000.0 / 8.0 * i.DurationSec);
                return MediaProbe.FormatSize(bytes);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void Raise(string n) => this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        public void RaiseAll()
        {
            this.Raise(nameof(OutputInfoText));
            this.Raise(nameof(InputInfoText));
        }
    }
}
