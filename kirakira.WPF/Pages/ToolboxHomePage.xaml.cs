using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using kirakira.WPF.Services;

#nullable enable
namespace kirakira.WPF.Pages
{
    /// <summary>工具箱入口页（Launchpad 风格）。</summary>
    public partial class ToolboxHomePage
    {
        private bool compressionSubscribed;

        public ToolboxHomePage()
        {
            this.InitializeComponent();
            this.Loaded += (s, e) => this.AttachCompressionPanel();
            this.Unloaded += (s, e) => this.DetachCompressionPanel();
        }

        private void ToolCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string tag }) return;
            e.Handled = true;
            if(tag=="LocalTimeline"){PlaybackPage.RequestTimeline();tag="PlaybackPage";}
            if (tag == "SongCut") tag="ToolboxSongsPage";
            RootPage.Current?.NavigateToPage(tag);
        }

        private void OpenCompression_Click(object sender, RoutedEventArgs e) =>
            RootPage.Current?.NavigateToPage("ToolboxCompressPage");

        private void AttachCompressionPanel()
        {
            if (this.compressionSubscribed) return;
            this.compressionSubscribed = true;
            var session = CompressSession.Instance;
            this.CompressionItems.ItemsSource = session.Items;
            session.Items.CollectionChanged += this.CompressionItems_CollectionChanged;
            session.PropertyChanged += this.CompressionSession_PropertyChanged;
            this.UpdateCompressionPanel();
        }

        private void DetachCompressionPanel()
        {
            if (!this.compressionSubscribed) return;
            this.compressionSubscribed = false;
            CompressSession.Instance.Items.CollectionChanged -= this.CompressionItems_CollectionChanged;
            CompressSession.Instance.PropertyChanged -= this.CompressionSession_PropertyChanged;
        }

        private void CompressionSession_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CompressSession.Progress)) this.UpdateCompressionPanel();
        }

        private void CompressionItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            this.UpdateCompressionPanel();
        }

        private void UpdateCompressionPanel()
        {
            if (!this.Dispatcher.CheckAccess())
            {
                this.Dispatcher.BeginInvoke(new System.Action(this.UpdateCompressionPanel));
                return;
            }
            var session = CompressSession.Instance;
            var count = session.Items.Count;
            this.CompressionPanel.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var busy = session.IsBusy;
            OpenCompression.Content = busy ? "查看进度" : count > 0 ? "管理队列" : "添加视频";
            CompressionSummaryText.Text = busy
                ? (session.IsPaused ? "已暂停" : "压制中") + "   " + session.CountText + $"   ·   整批 {session.OverallPercent:0.00}%"
                : count > 0 ? $"{count} 个任务" : "压缩录播视频，可同时烧录弹幕";
            CompressionProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (!busy) return;
            var p = session.Progress;
            CompressionProgressBar.IsIndeterminate = p.TotalDurationSec <= 0;
            CompressionProgressBar.Value = p.Percent;
            CompressionProgressText.Text = p.TotalDurationSec > 0 ? $"{p.Percent:0.00}%" : "准备中";
            CompressionCurrentText.Text = session.ActiveItem?.Edition + "   " + session.CurrentName;
            CompressionCurrentText.ToolTip = session.OutputPath;
            CompressionRemainingText.Text = $"{MediaProbe.FormatDuration(p.OutTimeSec)} / {MediaProbe.FormatDuration(p.TotalDurationSec)}     ·     {p.Speed:0.00}×     ·     已输出 {MediaProbe.FormatSize(p.TotalSizeBytes)}     ·     整批{session.RemainingText}";
        }
    }
}
