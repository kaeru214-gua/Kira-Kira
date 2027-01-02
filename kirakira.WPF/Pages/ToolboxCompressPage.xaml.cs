using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using kirakira.WPF.Services;
using Microsoft.WindowsAPICodePack.Dialogs;
using Serilog;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class ToolboxCompressPage
    {
        private static readonly ILogger logger = Log.ForContext<ToolboxCompressPage>();
        private static readonly string DesktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        private readonly VideoCompressOptions Options = VideoCompressSettings.Current;
        private readonly ObservableCollection<BitrateBar> Bars = new ObservableCollection<BitrateBar>();
        private double maxBitrate;
        private CompressFileItem? displayedItem;
        private readonly DispatcherTimer progressTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private bool sessionHooked;

        private static CompressSession Session => CompressSession.Instance;

        public ToolboxCompressPage()
        {
            this.InitializeComponent();
            Loaded+=(s,e)=>SyncSongs();
            this.FileList.ItemsSource = Session.Items;
            this.ProgressFileList.ItemsSource = Session.Items;
            this.BitrateBars.ItemsSource = this.Bars;

            Session.PropertyChanged += this.OnSessionChanged;
            this.sessionHooked = true;
            this.progressTimer.Tick += (s, e) => this.RefreshProgressHeartbeat();

            this.Loaded += this.OnLoaded;
            this.Unloaded += this.OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!this.sessionHooked)
            {
                Session.PropertyChanged += this.OnSessionChanged;
                this.sessionHooked = true;
            }
            this.progressTimer.Start();
            this.RefreshViewState();
            this.UpdateInputOutput();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            // 页面离开时不取消任何任务，只解除订阅避免泄漏
            if (this.sessionHooked)
            {
                Session.PropertyChanged -= this.OnSessionChanged;
                this.sessionHooked = false;
            }
            this.progressTimer.Stop();
        }

        private void RefreshProgressHeartbeat()
        {
            if (!this.IsLoaded || !Session.IsBusy) return;
            RefreshViewState();
        }

        private void OnSessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CompressSession.Progress) && IsLoaded) RefreshViewState();
        }

        partial void AdjustProgressHeading();

        private void RefreshViewState()
        {
            bool busy = Session.IsBusy;
            RefreshSelection();
            ListView.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            ProgressView.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (!busy) { displayedItem = null; return; }
            var item = Session.ActiveItem;
            if (displayedItem != item)
            {
                displayedItem = item;
                Bars.Clear();
                maxBitrate = 0;
                lastFrame = -1;
                MaxBitrateText.Text = "峰值码率  —";
            }
            PauseButton.Content = Session.IsPaused ? "继续" : "暂停";
            ProgressFileName.Text = (Session.IsPaused ? "已暂停" : "压制中") + "   ·   " + item?.Edition + "   " + Session.CurrentName;
            if (item != null)
                EncodeDetails.Text = $"源文件  {item.FilePath}\n输出到  {Session.OutputPath}\n" +
                    (string.IsNullOrEmpty(item.SubtitlePath) ? "" : $"字幕  {item.SubtitlePath}\n") +
                    item.InputInfoText + "\n" + item.OutputInfoText;
            UpdateProgressUi(Session.Progress);
            AdjustProgressHeading();
            if(VideoCompressService.Recognizing&&!Session.IsPaused){
                ProgressFileName.Text="暂停 · 识别优先，完成后继续    "+Session.CurrentName;
                PauseButton.IsEnabled=VideoCompressService.IsRunning&&!VideoCompressService.Repairing;
            }
        }

        // ================= 添加 / 移除 =================

        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var d = new CommonOpenFileDialog
            {
                Title = "选择视频（可同时选择字幕）",
                Multiselect = true,
                EnsureFileExists = true,
                EnsurePathExists = true,
                DefaultDirectory = DesktopPath,
            };
            d.Filters.Add(new CommonFileDialogFilter("媒体文件", "*.mp4;*.flv;*.mkv;*.ts;*.mov;*.ass;*.srt"));
            if (d.ShowDialog() != CommonFileDialogResult.Ok) return;

            AddMedia(d.FileNames.ToArray());
        }

        private void DropMedia(object sender, DragEventArgs e)
        {
            if (!Session.IsBusy && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                e.Handled = true;
                AddMedia(paths);
            }
        }

        private void AddMedia(string[] paths)
        {
            var formats = new[] { ".mp4", ".flv", ".mkv", ".ts", ".mov", ".ass", ".srt" };
            foreach (var path in paths.Where(p => File.Exists(p) && formats.Contains(Path.GetExtension(p).ToLowerInvariant()))
                .OrderBy(p => new[] { ".ass", ".srt" }.Contains(Path.GetExtension(p).ToLowerInvariant())))
            {
                var ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".ass" || ext == ".srt") Session.AttachSubtitle(path);
                else Session.Add(path);
            }
            this.UpdateInputOutput();
        }

        private void Selection_Changed(object sender, SelectionChangedEventArgs e) => RefreshSelection();

        private void RefreshSelection()
        {
            var item = ProgressFileList.SelectedItem as CompressFileItem;
            CancelSelected.IsEnabled = item != null && !item.Committed && item.State != CompressionState.Done;
            StopSelected.IsEnabled = CancelSelected.IsEnabled && !item!.Stopped && item.State != CompressionState.Failed;
        }

        private void StopItem_Click(object sender, RoutedEventArgs e)
        {
            if (ProgressFileList.SelectedItem is CompressFileItem item) Session.StopItem(item);
            RefreshSelection();
        }

        private void CancelAll_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("将所有未完成任务移出队列？源视频、字幕和已完成的文件都会保留。", "全部取消",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try { Session.CancelAll(); }
            catch (Exception ex) { MessageBox.Show("未能全部取消：" + ex.Message, "全部取消"); }
        }

        private void CancelItem_Click(object sender,RoutedEventArgs e)
        {
            if (ProgressFileList.SelectedItem is not CompressFileItem item) return;
            if(MessageBox.Show($"取消「{item.Name}」的{item.Edition}任务？其他任务会继续，源文件、字幕和完整断点都会保留。","取消单个压制任务",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{
                if(!Session.CancelItem(item))MessageBox.Show("此任务已经结束或移出队列。","取消任务");
            }catch(Exception ex){MessageBox.Show("取消未完成："+ex.Message,"取消任务");}
        }

        private void Remove_Click(object sender, RoutedEventArgs e)
        {
            if (Session.IsBusy) return;
            try
            {
                foreach (var item in FileList.SelectedItems.Cast<CompressFileItem>().ToArray())
                    Session.RemoveIdle(item);
            }
            catch (Exception ex) { MessageBox.Show("移除未完成：" + ex.Message, "移除任务"); }
            this.UpdateInputOutput();
        }

        private void RemoveAll_Click(object sender, RoutedEventArgs e)
        {
            try { Session.RemoveAll(); }
            catch (Exception ex) { MessageBox.Show("清空未完成：" + ex.Message, "清空队列"); }
            this.UpdateInputOutput();
        }

        private void Project_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("项目文件功能尚未实现。", "项目", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void QuickSettings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new kirakira.WPF.Controls.QuickSettingsDialog { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() == true)
            {
                foreach (var f in Session.Items) f.RaiseAll();
                this.UpdateInputOutput();
            }
        }

        private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e) => this.UpdateInputOutput();

        private void UpdateInputOutput()
        {
            var item = this.FileList.SelectedItem as CompressFileItem
                       ?? (Session.Items.Count > 0 ? Session.Items[0] : null);

            if (item == null)
            {
                this.InputInfoText.Text = "";
                this.OutputInfoText.Text = "";
                return;
            }

            this.InputInfoText.Text = item.InputInfoText;
            this.OutputInfoText.Text = item.OutputInfoText;
        }

        // ================= 开始压制 =================

        private void SyncSongs(){
            DetectSongs.IsChecked=VideoCompressSettings.Current.AutoPerformances;
            PostSongs.IsChecked=VideoCompressSettings.Current.PublishPerformances;
            PostSongs.IsEnabled=DetectSongs.IsChecked==true;
        }
        private void ChangeSongs(object sender,RoutedEventArgs e){
            var options=VideoCompressSettings.Current;
            options.AutoPerformances=DetectSongs.IsChecked==true;
            options.PublishPerformances=options.AutoPerformances && PostSongs.IsChecked==true;
            VideoCompressSettings.Save();
            SyncSongs();
        }
        private void Start_Click(object sender, RoutedEventArgs e)
        {
            if (Session.IsBusy) return;
            if (Session.Items.Count == 0)
            {
                MessageBox.Show("没有待压制的文件。", "视频压制", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            this.Bars.Clear();
            this.maxBitrate = 0;
            displayedItem = null;
            this.PauseButton.Content = "暂停";

            Session.Start(this.Options, restartStopped: true);
            this.RefreshViewState();
        }

        private long lastFrame = -1;
        private void UpdateProgressUi(CompressProgress p)
        {
            var pct = Math.Min(100.0, Session.OverallPercent);
            FileProgress.IsIndeterminate = p.TotalDurationSec <= 0;
            FileProgress.Value = p.Percent;
            ProgressPercentText.Text = p.TotalDurationSec > 0 ? $"{p.Percent:0.00}%" : "准备中";
            AllProgress.Value = pct;
            DetFrameText.Text = $"{p.Frame:N0}";
            CurrentBitrate.Text = "当前码率  " + (string.IsNullOrWhiteSpace(p.Bitrate) ? "—" : p.Bitrate);
            DetPositionText.Text = MediaProbe.FormatDuration(p.OutTimeSec) + " / " + MediaProbe.FormatDuration(p.TotalDurationSec);
            DetSizeText.Text = MediaProbe.FormatSize(p.TotalSizeBytes);
            DetSpeedText.Text = $"{p.Speed:0.00}×   {p.Fps:0.#} fps";
            DetElapsedText.Text = MediaProbe.FormatDuration(Session.ElapsedSeconds);
            DetRemainText.Text = p.TotalDurationSec > 0 && p.Speed > 0 ?
                MediaProbe.FormatDuration(Math.Max(0, (p.TotalDurationSec - p.OutTimeSec) / p.Speed)) : "估算中";
            AllText.Text = $"整批进度    {Session.CountText}    ·    {pct:0.00}%";
            AllElapsedText.Text = Session.TimeText;
            AllRemainText.Text = Session.RemainingText;
            if (p.Frame == lastFrame) return;
            lastFrame = p.Frame;
            if (TryParseBitrate(p.Bitrate.Trim(), out var br) && br > 0)
            {
                if (br > this.maxBitrate) this.maxBitrate = br;
                this.MaxBitrateText.Text = "采样峰值  "
                    + this.maxBitrate.ToString("0.0", CultureInfo.InvariantCulture) + "Kbps";
                this.Bars.Add(new BitrateBar { Height = Math.Min(72.0, br / 20000.0 * 72.0) });
                while (this.Bars.Count > 60) this.Bars.RemoveAt(0);
            }
        }

        private static bool TryParseBitrate(string s, out double v)
        {
            v = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            var digits = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // ================= 控制按钮 =================

        private void Pause_Click(object sender, RoutedEventArgs e)
        {
            Session.SetPaused(!Session.IsPaused);
            RefreshViewState();
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("停止所有压制任务并保留队列？再次开始时将从最近的完整分段继续，未满一段的部分会重压。", "全部停止",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                Session.StopAll();
        }

        private void CloseProgress_Click(object sender, RoutedEventArgs e)
            => RootPage.Current?.NavigateToPage("ToolboxHomePage");
    }

    /// <summary>比特率柱状图的一根柱子。</summary>
    public sealed class BitrateBar
    {
        public double Height { get; set; }
    }
}
