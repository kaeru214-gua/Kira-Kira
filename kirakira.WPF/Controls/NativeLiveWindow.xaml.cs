using System.Linq;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using kirakira.Core;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using VlcMediaPlayer = LibVLCSharp.Shared.MediaPlayer;
using Serilog;

#nullable enable
namespace kirakira.WPF.Controls
{
    /// <summary>LibVLC 原生播放窗口：视频由 LibVLC 解码，聊天/Danmaku 由 WPF 绘制。</summary>
    public partial class NativeLiveWindow : UserControl
    {
        private static readonly ILogger logger = Log.ForContext<NativeLiveWindow>();
        private static readonly Random random = new();
        private readonly IRoom room;
        private readonly LiveStreamProvider provider;
        private readonly DanmakuSender sender = new();
        private readonly ObservableCollection<ChatEntry> chat = new();
        // Only ordinary messages age out. SC stays in arrival order until this room is closed.
        private readonly Queue<ChatEntry> ordinaryChat = new();
        private readonly CancellationTokenSource cts = new();

        // Limit concurrent native initializations when the wall opens with nine streams.
        private static readonly System.Threading.SemaphoreSlim PreviewStarts = new(2);
        private static readonly object PreviewGate = new();
        private static LibVLC? sharedPreview;
        private static int previewUsers;
        private static LibVLC AcquirePreview()
        {
            lock (PreviewGate)
            {
                sharedPreview ??= new LibVLC("--no-video-title-show", "--quiet", "--stats", "--avcodec-threads=2", "--avcodec-hw=any");
                previewUsers++;
                return sharedPreview;
            }
        }
        private static void ReleasePreview(LibVLC engine)
        {
            lock (PreviewGate)
            {
                if (--previewUsers != 0) return;
                sharedPreview = null;
            }
            engine.Dispose();
        }
        private LibVLC? libVlc;
        private VlcMediaPlayer? player;
        private bool ready;
        private int requestedQn, streamVersion;

        private DateTime lastSendAt = DateTime.MinValue;

        public NativeLiveWindow(IRoom room, bool preview = false)
        {
            this.room = room;
            isPreview = preview;
            provider = new LiveStreamProvider { NativePlayback = !preview };
            this.InitializeComponent();
            FollowVideoVisibility(Video, VideoOverlay);
            VideoOverlay.SizeChanged += (_, args) => ResizeSc(args.NewSize.Width);
            HoverTools.SizeChanged += (_,__) => PositionOptions();
            ToolStrip.SizeChanged += (_,__) => PositionOptions();
            StreamRate.DataContext = room;
            this.Unloaded += Window_Closing;
            if (!preview)
            {
                VideoOverlay.MouseMove += (_,__) => { if (liveScreen) ShowScreenTools(); };
                hideScreenTools.Tick += (_,__) =>
                {
                    if (ToolStrip.IsMouseOver || ToolStrip.IsMouseCaptureWithin || optionAnchor != null) return;
                    ToolStrip.Visibility = Visibility.Hidden;
                    hideScreenTools.Stop();
                };
            }
            SizeChanged += (_, args) =>
            {
                if (isPreview) return;
                if (ChatPanel.Visibility == Visibility.Visible)
                    ChatWidth.Width = new GridLength(PanelWidth);

            };
            if (!preview)
            {
                var prefs = PlaybackPreferences.Load(true);
                SetDimming(prefs.LiveDimming);
                DmOn.IsChecked = PlayerDm.IsChecked = prefs.Enabled;
                DmSize.Value = Math.Round(prefs.Size/2d,MidpointRounding.AwayFromZero)*2;
                DmDensity.Value = Math.Round(prefs.LiveDensity/10d,MidpointRounding.AwayFromZero)*10;
                DmOpacity.Value = Math.Round(prefs.Opacity/10d,MidpointRounding.AwayFromZero)*10;
                DmTime.Value = prefs.Seconds;
                Area.SelectedIndex = prefs.Area;
                Ink.SelectedIndex = prefs.Ink;
                Stroke.IsChecked = prefs.Stroke;
                Avoid.IsChecked = prefs.Avoid;
                ScOn.IsChecked = prefs.Sc;
                ScRight.IsChecked = prefs.ScRight;
                ScOpacity.Value = Math.Round(prefs.ScOpacity/10d,MidpointRounding.AwayFromZero)*10;
                Sound.Value = Math.Round(prefs.Volume/10d,MidpointRounding.AwayFromZero)*10;
                // Start with the highest regular rendition. Dolby can still be
                // selected explicitly on a display that supports it.
                requestedQn = 20000;
            }
            if (preview)
            {
                // A zero-alpha pixel in VLC's layered HWND passes clicks through to the decoder.
                VideoOverlay.Background = new SolidColorBrush(Color.FromArgb(2, 0, 0, 0));
                VideoOverlay.Cursor = System.Windows.Input.Cursors.Hand;
                HoverTools.Visibility = Visibility.Collapsed;
                TopBar.Visibility = Visibility.Collapsed;
                TopHeight.Height = new GridLength(0);
                ChatWidth.Width = new GridLength(0);
                ChatPanel.Visibility = Visibility.Collapsed;
                Sound.Value = 0;
                requestedQn = 150;
                DanmakuCanvas.Visibility = Visibility.Collapsed;
            }
            this.TitleText.Text = room.Name;
            this.OverlayTitle.Text = string.Empty;
            var raw = room.RawBilibiliApiJsonData;
            if (!preview && room.Streaming && long.TryParse(raw?.SelectToken("room_info.uid")?.ToString(), out var uid))
                _ = RefreshAudience(uid);
            watchdog.Tick += CheckPlayback;
            rateTimer.Tick += SampleRate;
            if (!preview) chatTimer.Interval = TimeSpan.FromMilliseconds(16);
            chatTimer.Tick += FlushChat;
            if (preview)
            {
                previewExpiry.Tick += (_, __) =>
                {
                    previewExpiry.Stop();
                    if (compactPreview) DanmakuCanvas.Children.Clear();
                };
                SizeChanged += (_, args) =>
                {
                    bool compact = args.NewSize.Width < 520 || args.NewSize.Height < 255;
                    if (compact == compactPreview) return;
                    compactPreview = compact;
                    previewExpiry.Stop();
                    DanmakuCanvas.Children.Clear();
                    chatTimer.Interval = TimeSpan.FromMilliseconds(compact ? 900 : 40);
                };
            }
            this.ChatList.ItemsSource = this.chat;

            this.Loaded += this.Window_Loaded;
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            if (this.ready) return;
            this.ready = true;

            try
            {
                LibVLCSharp.Shared.Core.Initialize();
                if (isPreview)
                {
                    await PreviewStarts.WaitAsync(cts.Token);
                    try
                    {
                        var engine = await Task.Run(AcquirePreview, cts.Token);
                        if (cts.IsCancellationRequested)
                        {
                            _ = Task.Run(() => ReleasePreview(engine));
                            return;
                        }
                        libVlc = engine;
                    }
                    finally { PreviewStarts.Release(); }
                }
                else libVlc = PlaybackEffects.Current.CreateEngine("--no-video-title-show", "--quiet", "--stats", "--no-snapshot-preview");
                this.player = new VlcMediaPlayer(this.libVlc);
                if (!isPreview) PlaybackEffects.Current.Configure(this.player);
                this.Video.MediaPlayer = this.player;
                this.player.Playing += (s, a) => this.SetStatus("直播中");
                WatchMonitorAudio(this.player);
                this.player.EndReached += (_, __) => QueueRetry();
                this.player.EncounteredError += (s, a) =>
                {
                    this.SetStatus("播放失败，正在重试…");
                    QueueRetry();
                };

                if (ChatPanel.Visibility == Visibility.Visible) this.room.DanmakuReceived += this.Room_DanmakuReceived;

                if (!room.Streaming)
                {
                    Offline.Visibility = Visibility.Visible;
                    SetStatus("等待开播");
                    PauseLive.IsEnabled = false;
                    return;
                }
                watchdog.Start();

                await PlayAsync(requestedQn);
                this.SendState.Text = this.sender.IsReady ? "已登录，可发送弹幕" : "未登录，无法发送弹幕";
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.Warning(ex, "[原生播放] 初始化失败");
                this.SetStatus("直播连接失败：" + ex.Message);
                if (player != null) QueueRetry();
            }
        }

        internal static int[] FallbackLevels(int ceiling)=>new[]{30000,20000,15000,10000,400,250,150,80}.Where(v=>v<=ceiling).ToArray();
        private int actualQn;
        internal static string QualityName(int value) => value switch
        {
            30000 => "杜比", 20000 => "4K", 15000 => "2K", 10000 => "原画",
            400 => "蓝光", 250 => "超清", 150 => "高清", 80 => "流畅",
            _ => value > 0 ? value.ToString() : "画质"
        };

        internal int Dimming { get; private set; }
        internal void SetDimming(int percent)
        {
            Dimming = percent is 10 or 20 or 30 ? percent : 0;
            VideoShade.Opacity = Dimming / 100d;
        }

        private void RenderQuality()
        {
            QualityLabel.Text = QualityName(actualQn);
            QualityTab.ToolTip = actualQn > 0
                ? "正在播放 " + QualityLabel.Text + (actualQn < requestedQn ? " · 已从" + QualityName(requestedQn) + "自动降档" : "")
                : "直播画质";
            if (QualityTab.IsChecked != true) return;
            QualityItems.Children.Clear();
            foreach (int qn in FallbackLevels(30000))
            {
                if (qn < 250 && actualQn != qn) continue;
                var selected = actualQn == qn;
                var row = new Button {
                    Style = (Style)FindResource("LiveButton"), Height = 33, Padding = new Thickness(10,0,10,0),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal
                };
                row.SetResourceReference(ForegroundProperty, selected ? "MacAccentBrush" : "MacTextPrimaryBrush");
                var layout = new DockPanel();
                var mark = new TextBlock { Text = selected ? "✓" : "", VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(mark,Dock.Right);
                layout.Children.Add(mark);
                layout.Children.Add(new TextBlock { Text = QualityName(qn), VerticalAlignment = VerticalAlignment.Center });
                row.Content = layout;
                row.Click += (_,__) => ChangeLiveQuality(qn);
                QualityItems.Children.Add(row);
            }
        }

        private async void ChangeLiveQuality(int qn)
        {
            CloseOptions();
            if (!room.Streaming || player == null) {
                requestedQn = qn;
                ShowLiveNotice("开播后优先尝试" + QualityName(qn));
                return;
            }
            int previous = requestedQn;
            int attempt = streamVersion + 1;
            provider.ForgetStream(room.RoomConfig.RoomId, qn);
            try { await PlayAsync(qn); }
            catch (Exception ex) when (!cts.IsCancellationRequested) {
                if (attempt != streamVersion) return;
                requestedQn = previous;
                logger.Debug(ex,"切换直播画质失败");
                SetStatus(player?.IsPlaying == true ? "直播中" : "连接失败，请重试");
                ShowLiveNotice("画质切换失败，请重试");
                RenderQuality();
            }
            catch (Exception) when (cts.IsCancellationRequested) { }
        }

        private Task<LiveStreamInfo> SelectLiveStream(int ceiling)
        {
            var id = room.RoomConfig.RoomId;
            return isPreview ? provider.GetAsync(id,ceiling,cts.Token)
                : SelectAvailable(ceiling,level => provider.GetAsync(id,level,cts.Token),cts.Token);
        }

        internal static async Task<LiveStreamInfo> SelectAvailable(int ceiling, Func<int,Task<LiveStreamInfo>> fetch, CancellationToken token)
        {

            LiveStreamInfo? best=null;
            foreach(var level in FallbackLevels(ceiling))
            {
                token.ThrowIfCancellationRequested();
                if(best!=null && best.Qn>=level)break;
                try{
                    var candidate=await fetch(level).ConfigureAwait(false);
                    if(candidate.Qn>0 && candidate.Qn<=ceiling && (best==null || candidate.Qn>best.Qn))best=candidate;
                }
                catch(Exception ex) when(!token.IsCancellationRequested){Log.Debug(ex,"直播画质 {Quality} 不可用",level);}
            }
            return best??throw new InvalidOperationException("当前画质及以下档位均不可用");
        }
        private readonly SemaphoreSlim transportGate = new(1,1);
        private async Task PlayAsync(int qn, LiveStreamInfo? current = null)
        {
            if (this.player == null || this.libVlc == null) return;
            int version = Interlocked.Increment(ref streamVersion);
            this.requestedQn = qn;
            this.SetStatus("连接中…");

            var info=current ?? await SelectLiveStream(qn).ConfigureAwait(false);
            await transportGate.WaitAsync(cts.Token).ConfigureAwait(false);
            try
            {
                var previous = player;
                if (version!=streamVersion || cts.IsCancellationRequested || previous==null) return;
                await Task.Run(() => previous.Stop()).ConfigureAwait(false);
                await Dispatcher.InvokeAsync(() =>
            {
                if (version != streamVersion || cts.IsCancellationRequested || this.player == null || this.libVlc == null) return;
                ResetRate();
                using var media = new Media(this.libVlc, new Uri(info.Url));
                media.AddOption(":http-referrer=https://live.bilibili.com/" + this.room.RoomConfig.RoomId);
                media.AddOption(":http-user-agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/132.0.0.0 Safari/537.36");
                media.AddOption(":network-caching=800");
                media.AddOption(":live-caching=800");
                if (isPreview) PrepareMonitorMedia(media,info);
                lastMovement = DateTime.UtcNow;
                lastPosition = -1;
                if (!this.player.Play(media)) { QueueRetry(); return; }
                if (!isPreview)
                {
                    actualQn = info.Qn;
                    RenderQuality();
                    if (actualQn < qn) ShowLiveNotice(QualityName(qn) + "不可用，已切换到" + QualityName(actualQn));
                    rateTimer.Start();
                }
                ApplyMonitorAudio();
                PauseLive.IsEnabled = true;
                this.SetStatus("直播中");
            });
            }
            finally { transportGate.Release(); }
        }

        private readonly System.Windows.Threading.DispatcherTimer watchdog = new() { Interval = TimeSpan.FromSeconds(4) };
        private DateTime lastMovement = DateTime.UtcNow;
        private long lastPosition = -1;
        private int retryCount;
        private bool retryPending;

        private void CheckPlayback(object? sender, EventArgs e)
        {
            if (player == null || retryPending || !room.Streaming || cts.IsCancellationRequested) return;
            var time = player.Time;
            if (player.State == LibVLCSharp.Shared.VLCState.Paused || (time > 0 && time != lastPosition))
            {
                lastMovement = DateTime.UtcNow;
                lastPosition = time;
                retryCount = 0;
            }
            else if ((DateTime.UtcNow - lastMovement).TotalSeconds >= 24) QueueRetry();
        }

        private void QueueRetry()
        {
            if (!cts.IsCancellationRequested)
                Dispatcher.BeginInvoke(new Action(() => _ = RetryAsync()));
        }

        private async Task RetryAsync()
        {
            if (retryPending || !room.Streaming || cts.IsCancellationRequested || player == null) return;
            retryPending = true;
            int version = streamVersion;
            try
            {
                int delay = Math.Min(30, 2 << Math.Min(4, retryCount++));
                SetStatus($"直播连接中断，{delay} 秒后重连");
                await Task.Delay(delay * 1000 + random.Next(800), cts.Token);
                if (version != streamVersion || !room.Streaming || player == null ||
                    player.State == LibVLCSharp.Shared.VLCState.Paused) return;
                if (player.IsPlaying && player.Time > 0 && player.Time != lastPosition) return;
                provider.ForgetStream(room.RoomConfig.RoomId, requestedQn);
                await PlayAsync(requestedQn);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.Debug(ex, "[原生播放] 重试失败");
                if (version + 1 == streamVersion) QueueRetry();
            }
            finally { retryPending = false; }
        }

        private static readonly System.Net.Http.HttpClient rankClient = new() { Timeout = TimeSpan.FromSeconds(10) };

        private async Task RefreshAudience(long uid)
        {
            var token = cts.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var url = $"https://api.live.bilibili.com/xlive/general-interface/v1/rank/getOnlineGoldRank?roomId={room.RoomConfig.RoomId}&ruid={uid}&page=1&pageSize=1";
                    using var response = await rankClient.GetAsync(url, token);
                    var data = Newtonsoft.Json.Linq.JObject.Parse(await response.Content.ReadAsStringAsync())["data"];
                    if (token.IsCancellationRequested) return;
                    if (long.TryParse(data?["onlineNum"]?.ToString(), out var count))
                        Audience.Text = $"房间观众 ({count})";
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { logger.Debug(ex, "观众人数暂不可用"); }
                try { await Task.Delay(30000, token); }
                catch (OperationCanceledException) { return; }
            }
        }
        private void DismissTools(object sender, MouseButtonEventArgs e) => PanelClick(sender,e);

        private readonly System.Windows.Threading.DispatcherTimer rateTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private readonly kirakira.Core.RoomStats playbackRate = new();
        private readonly System.Collections.Generic.Queue<(long time,uint bytes,long position)> samples = new();
        private void ResetRate()
        {
            rateTimer.Stop();
            samples.Clear();
            StreamRate.Tag = null;
        }

        private void SampleRate(object? sender,EventArgs args)
        {
            if (player == null || !player.IsPlaying)
            {
                samples.Clear();
                StreamRate.Tag = null;
                return;
            }
            using var media = player.Media;
            if (media == null) return;
            var stats = media.Statistics;
            uint bytes = unchecked((uint)(stats.ReadBytes != 0 ? stats.ReadBytes : stats.DemuxReadBytes));
            if (bytes == 0 && samples.Count == 0) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long position = player.Time;
            samples.Enqueue((now,bytes,position));
            while (samples.Count > 6) samples.Dequeue();
            var first = samples.Peek();
            double seconds = (now-first.time)/(double)System.Diagnostics.Stopwatch.Frequency;
            if (seconds < .5) return;
            // LibVLC uses wrapping 32-bit byte counters.
            uint delta = unchecked(bytes-first.bytes);
            if (delta > int.MaxValue) { samples.Clear(); StreamRate.Tag=null; return; }
            playbackRate.NetworkMbps = delta * 8d / 1000000 / seconds;
            // Smooth the coarse VLC playback clock over the same window as the byte count.
            playbackRate.DurationRatio = seconds < 2.5 || first.position < 0 || position < first.position
                ? double.NaN : (position-first.position)/(seconds*1000d);
            StreamRate.Tag = playbackRate;
        }

        private void SetStatus(string text)
        {
            if (!this.Dispatcher.CheckAccess())
            {
                _ = this.Dispatcher.BeginInvoke(new Action(() => this.SetStatus(text)));
                return;
            }
            if (text == "直播中") SetPlayIcon(true);
            this.StatusText.Text = text;
            this.StatusText.ToolTip = text;
            this.StatusText.Visibility = text == "直播中" || string.IsNullOrWhiteSpace(text)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private readonly System.Windows.Threading.DispatcherTimer chatTimer = new()
            { Interval = TimeSpan.FromMilliseconds(40) };
        // Small VLC surfaces each have their own transparent WPF window. Updating all
        // nine on every animation frame can stall the compositor.
        private readonly System.Windows.Threading.DispatcherTimer previewExpiry = new()
            { Interval = TimeSpan.FromSeconds(3) };
        private volatile bool compactPreview;
        private readonly Queue<RoomDanmakuEventArgs> pendingChat = new();
        private bool scheduled;
        private static readonly Brush PreviewBackdrop = new SolidColorBrush(Color.FromArgb(105, 0, 0, 0));
        private static readonly Brush[] DanColors = { Brushes.White, Brushes.Gold, Brushes.Cyan, Brushes.Pink, Brushes.LightGreen };

        private void Room_DanmakuReceived(object? sender, RoomDanmakuEventArgs e)
        {
            lock (pendingChat)
            {
                if (cts.IsCancellationRequested || editing) return;
                if (isPreview && compactPreview) pendingChat.Clear();
                if (pendingChat.Count >= (isPreview ? 12 : 60) && (isPreview || !e.IsSuperChat)) return;
                pendingChat.Enqueue(e);
                if (scheduled) return;
                scheduled = true;
            }
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (cts.IsCancellationRequested) return;
                if (!isPreview) FlushChat(null, EventArgs.Empty);
                lock (pendingChat) if (scheduled) chatTimer.Start();
            }));
        }

        private void AddChat(ChatEntry entry)
        {
            chat.Add(entry);
            if (entry.IsSuperChat) return;
            ordinaryChat.Enqueue(entry);
            if (ordinaryChat.Count > 120) chat.Remove(ordinaryChat.Dequeue());
        }

        private void FlushChat(object? sender, EventArgs args)
        {
            if (compactPreview)
            {
                RoomDanmakuEventArgs? latest = null;
                lock (pendingChat)
                {
                    if (pendingChat.Count > 0) latest = pendingChat.Dequeue();
                    scheduled = false;
                    chatTimer.Stop();
                }
                if (latest == null || !DanmakuCanvas.IsVisible || DmOn.IsChecked != true) return;
                var uri = LiveEmoticon.LiveImage(latest.ImageUrl);
                FrameworkElement item = uri == null
                    ? new TextBlock { Text = latest.Text, FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI Emoji, Segoe UI Symbol"), Foreground = Brushes.White, FontSize = 14,
                        Padding = new Thickness(5,2,5,2), TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = Math.Max(1, DanmakuCanvas.ActualWidth - 12), Background = PreviewBackdrop }
                    : new Image { Source = new System.Windows.Media.Imaging.BitmapImage(uri), Height = 32, MaxWidth = 75 };
                Canvas.SetLeft(item, 6);
                Canvas.SetBottom(item, 6);
                DanmakuCanvas.Children.Clear();
                DanmakuCanvas.Children.Add(item);
                previewExpiry.Stop();
                previewExpiry.Start();
                return;
            }
            bool updated = false;
            var deadline = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 250;
            for (int i = 0; i < (isPreview ? 3 : 12); i++)
            {
                if (i > 0 && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
                RoomDanmakuEventArgs e;
                lock (pendingChat)
                {
                    if (pendingChat.Count == 0)
                    {
                        scheduled = false;
                        chatTimer.Stop();
                        break;
                    }
                    e = pendingChat.Dequeue();
                }
                if (!isPreview)
                {
                    updated = true;
                    AddChat(new ChatEntry(e.UserName, e.Text, e.ImageUrl, e));
                    if (e.IsSuperChat) { _ = DisplaySc(e); continue; }
                }
                if (DmOn.IsChecked == true) FlyDanmaku(e.Text, LiveEmoticon.LiveImage(e.ImageUrl));
            }
            if (!updated) return;
            if (followChat) ChatList.ScrollIntoView(chat[chat.Count - 1]);
        }

        // A strip stores only its last scheduled tail. Times are monotonic seconds.
        private (double Entry, double Exit)[] strips = Array.Empty<(double, double)>();
        private readonly System.Diagnostics.Stopwatch flightClock = System.Diagnostics.Stopwatch.StartNew();

        private double ReserveLane(double top, double bottom, double height, double width,
            double screen, double velocity)
        {
            const int step = 4;
            int end = (int)(bottom / step);
            if (strips.Length < end) Array.Resize(ref strips, end);
            int needed = (int)Math.Ceiling((height + 4) / step);
            int first = (int)Math.Ceiling(top / step);
            double now = flightClock.Elapsed.TotalSeconds;
            double cross = screen / velocity;
            for (int i = first; i < end; i++)
            {
                var previous = strips[i];
                if (previous.Entry > now || previous.Exit > now + cross)
                {
                    first = i + 1;
                    continue;
                }
                if (i - first + 1 < needed) continue;
                double entry = now + (width + 20) / velocity;
                for (int j = first; j <= i; j++) strips[j] = (entry, entry + cross);
                return first * step;
            }
            return -1;
        }

        private static readonly System.Windows.Media.Effects.DropShadowEffect shadow = CreateShadow();
        private static System.Windows.Media.Effects.DropShadowEffect CreateShadow()
        {
            var effect = new System.Windows.Media.Effects.DropShadowEffect
                { Color=Colors.Black,BlurRadius=2,ShadowDepth=1,Opacity=.9 };
            effect.Freeze();
            return effect;
        }
        private void FlyDanmaku(string text, Uri? picture = null)
        {
            if (editing || cts.IsCancellationRequested || DmOn.IsChecked != true || !DanmakuCanvas.IsVisible) return;
            try
            {
                RenderDanmaku(text, picture);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is NotSupportedException || ex is FormatException || ex is System.IO.IOException ||
                ex is System.Runtime.InteropServices.COMException || ex is OverflowException)
            {
                logger.Warning(ex, "[直播弹幕] 跳过无法绘制的消息");
            }
        }

        private void RenderDanmaku(string text, Uri? picture)
        {
            if (DanmakuCanvas.Children.Count>=48) return;
            if (!isPreview && DmDensity.Value < 100 && random.Next(100) >= DmDensity.Value) return;
            if (DmOn.IsChecked != true || !DanmakuCanvas.IsVisible || DanmakuCanvas.Children.Count >= (isPreview ? Math.Max(2, Math.Min(12, (int)(DanmakuCanvas.ActualHeight / 26))) : 48) || string.IsNullOrWhiteSpace(text) || this.DanmakuCanvas.ActualWidth <= 0) return;

            FrameworkElement block;
            if (picture != null)
            {
                var image = new Image { Height = 46, Width = 64, Stretch = Stretch.Uniform };
                image.ImageFailed += (_, args) =>
                {
                    args.Handled = true;
                    if (DanmakuCanvas.Children.Contains(image))
                    {
                        DanmakuCanvas.Children.Remove(image);
                        FlyDanmaku(text);
                    }
                };
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.DecodePixelWidth = 96;
                bitmap.UriSource = picture;
                bitmap.EndInit();
                image.Source = bitmap;
                block = image;
            }
            else block = new TextBlock
            {
                Foreground = DanColors[Math.Max(0, Ink.SelectedIndex)],
                FontSize = DmSize.Value,
                FontWeight = FontWeights.SemiBold,
                Background = isPreview ? PreviewBackdrop : null,
                Effect = !isPreview && Stroke.IsChecked==true ? shadow : null,
            };
            if(block is TextBlock fly) kirakira.WPF.Services.EmojiText.Append(fly,text);
            // VLC already composites a layered window. Avoid allocating a second
            // GPU bitmap per moving comment, especially for long text at high DPI.
            block.Opacity = DmOpacity.Value / 100;
            if (Stroke.IsChecked != true) block.Effect = null;
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = Math.Max(1, block.DesiredSize.Width);
            var height = this.DanmakuCanvas.ActualHeight;
            var top = Area.SelectedIndex == 2 ? height / 2 : 0;
            var limit = Area.SelectedIndex == 0 ? height / 2 : height;
            var y = top + (top == 0 && !isPreview ? 30 : 6);
            if (!isPreview) limit = Math.Min(limit, height - Math.Max(56, ToolStrip.ActualHeight));
            var screen = DanmakuCanvas.ActualWidth;
            // Equal pixel velocity prevents long comments from overtaking shorter ones.
            double velocity = (screen + DmSize.Value * 8 + 20) / DmTime.Value;
            if (limit < y + block.DesiredSize.Height) return;
            if (Avoid.IsChecked == true)
            {
                if (DanmakuCanvas.Children.Count == 0) Array.Clear(strips, 0, strips.Length);
                y = ReserveLane(y, limit, block.DesiredSize.Height, width, screen, velocity);
                if (y < 0) return;
            }
            else y += random.NextDouble() * (limit - y - block.DesiredSize.Height);
            Canvas.SetTop(block,y);
            this.DanmakuCanvas.Children.Add(block);
            var transform = new TranslateTransform(this.DanmakuCanvas.ActualWidth, 0);
            block.RenderTransform = transform;

            var animation = new DoubleAnimation(
                this.DanmakuCanvas.ActualWidth,
                -width - 20,
                TimeSpan.FromSeconds((screen + width + 20) / velocity));
            animation.Completed += (s, e) => this.DanmakuCanvas.Children.Remove(block);
            transform.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        private async void SendButton_Click(object sender, RoutedEventArgs e)
        {
            await this.SendAsync();
        }

        private async void ChatInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await this.SendAsync();
            }
        }

        private async Task SendAsync()
        {
            var text = (this.ChatInput.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text)) return;
            if (DateTime.UtcNow - this.lastSendAt < TimeSpan.FromSeconds(2.5))
            {
                this.SendState.Text = "发送太快了，请稍等…";
                return;
            }

            this.lastSendAt = DateTime.UtcNow;
            this.SendButton.IsEnabled = false;
            this.SendState.Text = "发送中…";
            try
            {
                var emoji = pendingEmoji?.Name == text ? pendingEmoji : null;
                var result = emoji == null ? await this.sender.SendAsync(room.RoomConfig.RoomId, text, cts.Token)
                    : await this.sender.SendEmoticonAsync(room.RoomConfig.RoomId, emoji.Unique, cts.Token);
                this.Dispatcher.Invoke(() =>
                {
                    if (result.Ok)
                    {
                        this.ChatInput.Text = "";
                        pendingEmoji = null;
                        AddChat(new ChatEntry("我", text, emoji?.Url));
                        this.FlyDanmaku(text, emoji?.Preview);
                        this.SendState.Text = "已发送 ✓";
                    }
                    else
                    {
                        this.SendState.Text = result.Message;
                    }
                });
            }
            catch (Exception ex)
            {
                this.SendState.Text = "发送失败：" + ex.Message;
            }
            finally
            {
                await Task.Delay(2500).ConfigureAwait(false);
                this.Dispatcher.Invoke(() => this.SendButton.IsEnabled = true);
            }
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (this.player == null) return;
            bool play = !player.IsPlaying;
            if (play) player.Play(); else player.Pause();
            SetPlayIcon(play);
        }

        private void SetPlayIcon(bool playing)
        {
            LivePlayGlyph.Active = playing;
            PauseLiveIcon.Data = Geometry.Parse(playing ? "M0 0H5V18H0Z M11 0H16V18H11Z" : "M0 0L16 9 0 18Z");
        }

        private bool liveScreen, chatWasOpen;
        private readonly System.Windows.Threading.DispatcherTimer hideScreenTools = new()
        {
            Interval = TimeSpan.FromSeconds(2)
        };

        private void ShowScreenTools()
        {
            ToolStrip.Visibility = Visibility.Visible;
            hideScreenTools.Stop();
            hideScreenTools.Start();
        }

        private void LiveScreenClick(object sender, RoutedEventArgs e)
        {
            if (isPreview || editing) return;
            (Window.GetWindow(this) as NewMainWindow)?.RootPage.TogglePlayerScreen(SetLiveScreen);
        }

        private void SetLiveScreen(bool enabled)
        {
            CloseOptions();
            liveScreen = enabled;
            // Fully transparent pixels pass mouse events through VLC's overlay.
            VideoOverlay.Background = enabled ? new SolidColorBrush(Color.FromArgb(2,0,0,0)) : Brushes.Transparent;
            if (enabled) chatWasOpen = ChatPanel.Visibility == Visibility.Visible;
            SetChatVisible(!enabled && chatWasOpen);

            LiveScreenButton.ToolTip = enabled ? "退出窗口全屏 · Esc" : "窗口全屏";
            hideScreenTools.Stop();
            ToolStrip.Visibility = enabled ? Visibility.Hidden : Visibility.Visible;
        }

        private readonly bool isPreview;
        private bool followChat = true;
        private double previousSound = 60;
        private void LiveWheel(object sender,MouseWheelEventArgs args)
        {
            args.Handled=true;
            Sound.Value=Math.Max(0,Math.Min(100,Sound.Value+Math.Sign(args.Delta)*10));
        }
        private void ShowVolumeLevels(object sender,RoutedEventArgs args)
        {
            var menu=new ContextMenu {PlacementTarget=MuteButton,Placement=System.Windows.Controls.Primitives.PlacementMode.Top};
            for(int i=10;i>=0;i--)
            {
                int volume=i*10;
                var item=new MenuItem { Header=volume==0?"静音":volume+"%", IsChecked=Sound.Value==volume };
                item.Click+=(_,__)=>Sound.Value=volume;
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }
        private void Mute(object sender,RoutedEventArgs e)
        {
            if (Sound.Value > 0) { previousSound = Sound.Value; Sound.Value = 0; }
            else Sound.Value = previousSound;
        }
        private async void Reconnect(object sender,RoutedEventArgs e)
        {
            if (!room.Streaming) return;
            try { await PlayAsync(requestedQn); }
            catch { SetStatus("连接失败，请重试"); }
        }
        private void ChatScroll(object sender,ScrollChangedEventArgs e)
        {
            if (e.ExtentHeightChange != 0 || e.VerticalChange == 0) return;
            followChat = e.ExtentHeight - e.ViewportHeight - e.VerticalOffset < 1;
            CatchUp.Visibility = followChat ? Visibility.Collapsed : Visibility.Visible;
        }
        private void CatchUpClick(object sender,RoutedEventArgs e)
        {
            followChat = true;
            CatchUp.Visibility = Visibility.Collapsed;
            if (chat.Count > 0) ChatList.ScrollIntoView(chat[chat.Count-1]);
        }
        internal Grid MonitorSurface => VideoOverlay;
        private volatile bool editing;
        private bool hiddenBeforeEdit;
        // The live monitor and the timeline own different VLC players. The editing
        // volume is never copied to room preferences or to the export mix.
        int editorLiveVolume,editorLastVolume;
        int LiveGain=>editing?editorLiveVolume:(int)Sound.Value;
        void SetEditorLiveGain(int value){
            editorLiveVolume=Math.Max(0,Math.Min(100,value));
            bool muted=editorLiveVolume==0;
            if(!muted)editorLastVolume=editorLiveVolume;
            EditorLiveGlyph.Active=muted;
            EditorLiveLabel.Text=muted?"直播静音":"直播 "+editorLiveVolume+"%";
            EditorLiveMark.Data=Geometry.Parse(muted?
                "M2,9 H6 L12,4 V20 L6,15 H2 Z M16,9 L22,15 M16,15 L22,9":
                "M2,9 H6 L12,4 V20 L6,15 H2 Z M16,8 Q20,12 16,16 M19,5 Q26,12 19,19");
            System.Windows.Automation.AutomationProperties.SetName(EditorLiveAudio,muted?"打开直播声音":"静音直播");
            ApplyMonitorAudio();
        }
        void ToggleEditorLiveAudio(object sender,RoutedEventArgs e){
            if(editing)SetEditorLiveGain(editorLiveVolume==0?editorLastVolume:0);
            e.Handled=true;
        }
        void EditorLiveWheel(object sender,MouseWheelEventArgs e){
            if(editing)SetEditorLiveGain(editorLiveVolume+Math.Sign(e.Delta)*5);
            e.Handled=true;
        }
        internal void EditMode(bool enabled)
        {
            if (editing == enabled) return;
            editing = enabled;
            if (enabled)
            {
                hiddenBeforeEdit = ChatPanel.Visibility != Visibility.Visible;
                editorLastVolume=Sound.Value>0?(int)Sound.Value:35;
                SetEditorLiveGain(0);
                DanmakuCanvas.Children.Clear();
            }
            else
            {
                ApplyMonitorAudio();
            }
            EditorLiveAudio.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
            bool hide = enabled || hiddenBeforeEdit;
            TopHeight.Height = new GridLength(hide ? 0 : 44);
            ChatWidth.Width = new GridLength(hide ? 0 : PanelWidth);
            TopBar.Visibility = ChatPanel.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            if (enabled) CloseOptions();
            HoverTools.Visibility = ScStack.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            DanmakuCanvas.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        }
        private double PanelWidth=>SongHost.Visibility==Visibility.Visible ? Math.Max(275,Math.Min(416,ActualWidth*.34)) : ActualWidth<850?256:284;
        internal void OpenSongs(kirakira.Core.IRoom host,kirakira.WPF.Services.LivePlaybackServer? server,string folder)
        {
            if(SongHost.Content!=null)return;
            var panel=new kirakira.WPF.Pages.SongCutPanel();
            panel.ReturnRequested+=()=>{
                SongHost.Content=null;
                SongHost.Visibility=Visibility.Collapsed;
                ChatBody.Visibility=Visibility.Visible;
                ChatWidth.Width=new GridLength(PanelWidth);
            };
            ChatBody.Visibility=Visibility.Collapsed;
            SongHost.Content=panel;
            SongHost.Visibility=Visibility.Visible;
            ChatWidth.Width=new GridLength(PanelWidth);
            panel.Follow(host,server!,folder);
        }
        internal event Action<Button>? MenuRequested;
        private void MoreLive(object sender,RoutedEventArgs e) => MenuRequested?.Invoke((Button)sender);
        private void SetChatVisible(bool visible)
        {
            bool hide = !visible;
            ChatWidth.Width = new GridLength(hide ? 0 : PanelWidth);

            TopHeight.Height = new GridLength(hide ? 0 : 44);
            TopBar.Visibility = ChatPanel.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ToggleDan(object sender, RoutedEventArgs e)
        {
            if (cts.IsCancellationRequested || sender is not CheckBox toggle) return;
            bool enabled = toggle.IsChecked == true;
            PlayerDm.IsChecked = DmOn.IsChecked = enabled;
            if (!enabled)
            {
                foreach (UIElement item in DanmakuCanvas.Children)
                    if (item.RenderTransform is TranslateTransform move && move.HasAnimatedProperties)
                        move.BeginAnimation(TranslateTransform.XProperty, null);
                DanmakuCanvas.Children.Clear();
                Array.Clear(strips, 0, strips.Length);
            }
        }

        private FrameworkElement? optionAnchor;
        private void PositionOptions()
        {
            var anchor = optionAnchor;
            if (anchor == null || HoverTools.ActualWidth < 1 || anchor.ActualWidth < 1) return;
            var mid = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2,0), HoverTools);
            var width = Math.Min(anchor == QualityTab ? 126 : anchor == ScTab ? 232 : 324, Math.Max(0,HoverTools.ActualWidth-12));
            var left = Math.Max(6,Math.Min(mid.X-width/2,HoverTools.ActualWidth-width-6));
            LiveOptions.Width = width;
            LiveOptions.MaxHeight = Math.Max(0,mid.Y-14);
            LiveOptions.Margin = new Thickness(left,0,0,Math.Max(0,HoverTools.ActualHeight-mid.Y+7));
        }

        private void CloseOptions() => PanelClick(this,new RoutedEventArgs());

        private void OverlayPressed(object sender, MouseButtonEventArgs e)
        {
            if (LiveOptions.IsMouseOver || DmTab.IsMouseOver || ScTab.IsMouseOver || QualityTab.IsMouseOver) return;
            CloseOptions();
        }

        private void OverlayKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || optionAnchor == null) return;
            CloseOptions();
            e.Handled=true;
        }

        private void PanelClick(object sender, RoutedEventArgs e)
        {
            EmojiPane.Visibility = Visibility.Collapsed;
            optionAnchor = null;
            foreach (var (tab, panel) in new[] { (DmTab,DmPane), (ScTab,ScPane), (WheelTab,WheelPane), (QualityTab,QualityPane) })
            {
                if (sender != tab) tab.IsChecked = false;
                panel.Visibility = tab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                if (tab != WheelTab && tab.IsChecked == true) optionAnchor=tab;
            }
            LiveOptions.Visibility = optionAnchor == null ? Visibility.Collapsed : Visibility.Visible;
            if (optionAnchor == null) return;
            if (optionAnchor == QualityTab) RenderQuality();
            PositionOptions();
            Dispatcher.BeginInvoke(new Action(PositionOptions),System.Windows.Threading.DispatcherPriority.Loaded);
        }
        private CancellationTokenSource? wheel;
        private void StopWheel(object sender, RoutedEventArgs e) => wheel?.Cancel();

        private async void RunWheel(object sender, RoutedEventArgs e)
        {
            if (wheel != null) return;
            var text = WheelText.Text.Trim();
            var selectedEmoji = wheelEmoji?.Name == text ? wheelEmoji : null;
            if (!this.sender.IsReady || !room.Streaming)
            {
                ProgressText.Text = "请登录并在开播后使用";
                return;
            }
            if (text.Length == 0 || LivePlaybackServer.WheelBlocked(text) ||
                !int.TryParse(Interval.Text, out int seconds) || seconds < 1 || seconds > 60 ||
                !int.TryParse(RepeatCount.Text, out int count) || count < 1 || count > 200)
            {
                ProgressText.Text = "检查内容、间隔（1–60 秒）和次数（1–200）";
                return;
            }
            using var run = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            wheel = run;
            StartWheel.IsEnabled = false;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    run.Token.ThrowIfCancellationRequested();
                    if (!room.Streaming || !IsVisible) { ProgressText.Text = "已停止"; return; }
                    var result = selectedEmoji == null
                        ? await this.sender.SendAsync(room.RoomConfig.RoomId, text, run.Token)
                        : await this.sender.SendEmoticonAsync(room.RoomConfig.RoomId, selectedEmoji.Unique, run.Token);
                    if (!result.Ok) { ProgressText.Text = result.Message; return; }
                    ProgressText.Text = $"已发送 {i+1} / {count}";
                    if (i+1 < count) await Task.Delay(seconds * 1000, run.Token);
                }
            }
            catch (OperationCanceledException) { ProgressText.Text = "已停止"; }
            catch (Exception) { ProgressText.Text = "发送失败，已停止"; }
            finally { wheel = null; StartWheel.IsEnabled = true; }
        }

        private void ResizeSc(double width)
        {
            // Bound the entire column, including the scrollbar, to the video area.
            ScViewport.MaxWidth = Math.Floor(width / 3);
        }

        private void ScScrolled(object sender, ScrollChangedEventArgs e)
        {
            if (e.OriginalSource != sender) return;
            var view=(ScrollViewer)sender;
            view.IsHitTestVisible=view.ScrollableHeight>0;
            // Follow new arrivals unless the viewer has scrolled up to read.
            if (e.ExtentHeightChange==0 && e.ViewportHeightChange==0) return;
            double oldBottom=e.ExtentHeight-e.ExtentHeightChange-(e.ViewportHeight-e.ViewportHeightChange);
            if (e.VerticalOffset-e.VerticalChange>=oldBottom-2) view.ScrollToBottom();
        }

        private void ClearSc(object sender, RoutedEventArgs e) => ScStack.Children.Clear();
        private void MoveSc(object sender, RoutedEventArgs e) =>
            ScViewport.HorizontalAlignment = ((CheckBox)sender).IsChecked == true ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        private void FadeSc(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ScStack != null) ScStack.Opacity = e.NewValue / 100;
        }

        private static Color SuperColor(double amount) => amount>=2000 ? Color.FromRgb(171,26,50) :
            amount>=1000 ? Color.FromRgb(208,49,87) : amount>=500 ? Color.FromRgb(197,86,17) :
            amount>=100 ? Color.FromRgb(153,111,0) : amount>=50 ? Color.FromRgb(0,126,115) : Color.FromRgb(22,103,165);

        private async Task DisplaySc(RoomDanmakuEventArgs message)
        {
            if (ScOn.IsChecked != true) return;
            var header=new TextBlock { Text=$"{message.UserName}    ¥{message.Price}",FontWeight=FontWeights.SemiBold,
                Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,6,12,6) };
            var body=new TextBlock { Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(12,8,12,10),FontSize=15 };
            kirakira.WPF.Services.EmojiText.Append(body,message.Text);
            var panel=new StackPanel();
            panel.Children.Add(header);
            panel.Children.Add(new Border { Background=new SolidColorBrush(Color.FromArgb(42,0,0,0)),
                CornerRadius=new CornerRadius(0,0,6,6),Child=body });
            var card = new Border
            {
                Background = new SolidColorBrush(SuperColor((double)message.Price)),
                CornerRadius = new CornerRadius(6), Margin = new Thickness(0,4,0,0),Child=panel
            };
            // Each message sizes to its own text and follows the chosen edge,
            // even when another message fills the available column.
            card.SetBinding(HorizontalAlignmentProperty,
                new System.Windows.Data.Binding(nameof(HorizontalAlignment)) { Source = ScViewport });
            ScStack.Children.Add(card);
            try { await Task.Delay(TimeSpan.FromSeconds(message.KeepTime > 0 ? Math.Min(86400,message.KeepTime) : 30), cts.Token); }
            catch (OperationCanceledException) { return; }
            ScStack.Children.Remove(card);
        }

        private LiveStreamInfo? silentStream;
        internal bool MonitorMuted => Sound.Value == 0;
        private void PrepareMonitorMedia(Media media,LiveStreamInfo info)
        {
            // The Windows audio output does not exist yet at Play(). A muted
            // tile must start without an audio decoder, including on reconnect.
            silentStream = MonitorMuted ? info : null;
            if (MonitorMuted) media.AddOption(":no-audio");
        }

        private void WatchMonitorAudio(VlcMediaPlayer tile)
        {
            // Never call back into VLC while its event lock is held.
            void Sync() => Dispatcher.BeginInvoke(new Action(() => {
                if (!cts.IsCancellationRequested && tile == player) ApplyMonitorAudio();
            }));
            tile.Playing += (_,__) => Sync();
            tile.ESSelected += (_,__) => Sync();
            // WASAPI can restore a previous volume after the first Playing event.
            tile.TimeChanged += (_,e) => { if (e.Time >= 0 && e.Time < 1600) Sync(); };
        }

        private void ApplyMonitorAudio()
        {
            if (player == null || silentStream != null) return;
            int volume=LiveGain;
            if(volume==0)player.Mute=true;
            player.Volume=volume;
            if(volume>0)player.Mute=false;
        }

        internal async void MonitorVolume(double value)
        {
            Sound.Value = value;
            if (MonitorMuted || silentStream == null) { ApplyMonitorAudio(); return; }
            // Only the first unmute of a video-only stream needs to reopen it.
            try { await PlayAsync(requestedQn,silentStream); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Debug(ex,"监控室恢复音频失败"); QueueRetry(); }
        }

        internal bool WallDanmakuAllowed { get; private set; } = true;
        internal bool WallDanmakuRequested { get; private set; }

        internal void AllowWallDanmaku(bool allowed)
        {
            if (allowed == WallDanmakuAllowed) return;
            WallDanmakuAllowed = allowed;
            MonitorDanmaku(WallDanmakuRequested);
        }

        internal void MonitorDanmaku(bool enabled)
        {
            WallDanmakuRequested = enabled;
            enabled &= WallDanmakuAllowed;
            room.DanmakuReceived -= Room_DanmakuReceived;
            previewExpiry.Stop();
            lock (pendingChat) pendingChat.Clear();
            DanmakuCanvas.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            DanmakuCanvas.Children.Clear();
            DmSize.Value = 16;
            Avoid.IsChecked = true;
            Area.SelectedIndex = 1;
            if (enabled) room.DanmakuReceived += Room_DanmakuReceived;
        }

        internal async Task MonitorQuality(int qn)
        {
            requestedQn = qn;
            if (!ready || !room.Streaming) return;
            try { await PlayAsync(qn); }
            catch (OperationCanceledException) { }
            catch { OverlayTitle.Text = room.Name + " · 画质切换失败"; }
        }

        private void SetVolume(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if(player!=null)ApplyMonitorAudio();
            if (LiveVolumeGlyph != null) LiveVolumeGlyph.Active = e.NewValue == 0;
            if (MuteButton != null) MuteButtonIcon.Data = e.NewValue == 0 ? Geometry.Parse("M2,9 H6 L12,4 V20 L6,15 H2 Z M16,9 L22,15 M16,15 L22,9") : Geometry.Parse("M2,9 H6 L12,4 V20 L6,15 H2 Z M16,8 Q20,12 16,16 M19,5 Q26,12 19,19");
        }
        internal event Action? CaptureRequested;
        private void CapturePressed(object sender,RoutedEventArgs e) => CaptureRequested?.Invoke();
        internal bool Snapshot(string file) => player?.TakeSnapshot(0,file,0,0)==true;
        int noticeSerial;
        internal void CaptureResult(bool success) => ShowLiveNotice(success ? "截图已保存" : "截图失败，请确认当前有画面");
        private async void ShowLiveNotice(string message)
        {
            var serial=++noticeSerial;
            CaptureText.Text=message;
            CaptureNotice.Visibility=Visibility.Visible;
            await Task.Delay(1300);
            if(serial==noticeSerial) CaptureNotice.Visibility=Visibility.Collapsed;
        }
        // LibVLCSharp hosts VideoView.Content in a separate top-level WPF
        // window. Hiding the decoder HWND alone leaves that window interactive.
        internal static void FollowVideoVisibility(FrameworkElement video, FrameworkElement overlay)
        {
            Window? hidden = null;
            void Sync()
            {
                var host = Window.GetWindow(overlay);
                if (host == null || host == Window.GetWindow(video)) return;
                if (!video.IsVisible)
                {
                    if (!host.IsVisible) return;
                    hidden = host;
                    host.Hide();
                }
                else if (host == hidden)
                {
                    hidden = null;
                    if (!host.IsVisible && new System.Windows.Interop.WindowInteropHelper(host).Handle != IntPtr.Zero)
                        host.Show();
                }
            }
            video.IsVisibleChanged += (_, __) => Sync();
            overlay.Loaded += (_, __) => Sync();
            video.Unloaded += (_, __) => hidden = null;
        }

        internal void SetSurface(bool visible)
        {
            if (cts.IsCancellationRequested) return;
            Video.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        }

        private async void OpenEmoji(object sender, RoutedEventArgs e)
        {
            if (EmojiPane.Visibility == Visibility.Visible) { EmojiPane.Visibility = Visibility.Collapsed; return; }
            choosingWheel = sender == WheelEmoji;
            PanelClick(sender, e);
            EmojiPane.Visibility = Visibility.Visible;
            if (Packs.Items.Count > 0) return;
            SendState.Text = "加载表情中…";
            var result = await this.sender.GetEmoticonsAsync(room.RoomConfig.RoomId, cts.Token);
            if (cts.IsCancellationRequested) return;
            Packs.ItemsSource = result.packs;
            Packs.SelectedIndex = 0;
            SendState.Text = !result.ok ? result.error : result.packs.Count == 0 ? "当前房间暂无表情" : "选择表情后点击发送";
        }

        private bool choosingWheel;
        private LiveEmoticon? wheelEmoji;
        private LiveEmoticon? pendingEmoji;
        private void PickEmoji(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).DataContext is not LiveEmoticon item) return;
            if (item.Perm != 1) { SendState.Text = "此表情暂不可用"; return; }
            if (choosingWheel)
            {
                choosingWheel=false;
                wheelEmoji=item;
                WheelText.Text=item.Name;
                WheelTab.IsChecked=true;
                PanelClick(WheelTab,e);
                ProgressText.Text="已选大表情："+item.Name;
                return;
            }
            pendingEmoji = item;
            ChatInput.Text = item.Name;
            EmojiPane.Visibility = Visibility.Collapsed;
            SendState.Text = "已选：" + item.Name;
        }

        private void Window_Closing(object? sender, RoutedEventArgs e)
        {
            hideScreenTools.Stop();
            if (liveScreen) (Application.Current.MainWindow as NewMainWindow)?.RootPage.ExitPlayerScreen();
            ResetRate();
            if (!isPreview)
                new PlaybackPreferences
                {
                    LiveDimming = Dimming,
                    Enabled = DmOn.IsChecked == true, Size = DmSize.Value, LiveDensity = DmDensity.Value, Opacity = DmOpacity.Value,
                    Seconds = DmTime.Value, Area = Area.SelectedIndex, Ink = Ink.SelectedIndex,
                    Stroke = Stroke.IsChecked == true, Avoid = Avoid.IsChecked == true,
                    Sc = ScOn.IsChecked == true, ScRight = ScRight.IsChecked == true, ScOpacity = ScOpacity.Value,
                    Volume = Sound.Value, Quality = requestedQn
                }.Save(true);
            try { this.room.DanmakuReceived -= this.Room_DanmakuReceived; } catch { }
            watchdog.Stop();
            chatTimer.Stop();
            previewExpiry.Stop();
            DanmakuCanvas.Children.Clear();
            chat.Clear();
            ordinaryChat.Clear();
            lock (pendingChat) pendingChat.Clear();
            try { this.cts.Cancel(); } catch { }
            this.Video.MediaPlayer = null;
            // This room instance is disposed on unload. Detach the owned
            // foreground window as well, so a later load cannot reopen it.
            this.Video.Content = null;
            var old = player;
            var engine = libVlc;
            _ = Task.Run(async () => {
                await transportGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    try { old?.Stop(); }
                    finally
                    {
                        try { old?.Dispose(); }
                        finally
                        {
                            if (engine != null && isPreview) ReleasePreview(engine);
                            else engine?.Dispose();
                        }
                    }
                } catch (Exception ex) { logger.Debug(ex,"释放直播播放器失败"); } finally { transportGate.Release(); } });
            this.player = null;
            this.libVlc = null;
        }

        public sealed class ChatEntry
        {
            public bool IsSuperChat => ScBrush != null;
            public Brush? ScBrush { get; }
            public string AmountText { get; } = "";
            public Brush Tint => Picture == null ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(35,32,158,191));
            public Uri? Picture { get; }
            public Visibility HasPicture => Picture == null ? Visibility.Collapsed : Visibility.Visible;
            public ChatEntry(string user, string text, string? url = null, RoomDanmakuEventArgs? message=null)
            {
                if (message?.IsSuperChat == true)
                {
                    ScBrush = new SolidColorBrush(SuperColor(message.Price));
                    ScBrush.Freeze();
                    AmountText = $"SC  ¥{message.Price:0.##}";
                }
                MedalName = message?.MedalName ?? "";
                MedalLevel = message?.MedalLevel ?? 0;
                UserLevel = message?.UserLevel ?? 0;
                Picture = LiveEmoticon.LiveImage(url);
                this.User = user;
                this.Text = text;
            }

            public string MedalName { get; }
            public int MedalLevel { get; }
            public int UserLevel { get; }
            public string User { get; }
            public string Text { get; }
        }
    }
}
