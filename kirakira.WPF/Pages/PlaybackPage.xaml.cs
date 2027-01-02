using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using IOPath = System.IO.Path;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using kirakira.Core;
using kirakira.WPF.Services;
using Newtonsoft.Json.Linq;
using kirakira.WPF.Controls;
using Serilog;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        private static readonly ILogger logger = Log.ForContext<PlaybackPage>();

        private IRoom? _selectedRoom;
        private static int? _pendingRoomId;
        private IRoom? viewing;

        private readonly LiveStreamProvider _streamProvider = new();
        private readonly DanmakuSender _danmakuSender = new();
        private LivePlaybackServer? _playbackServer;

        internal static void RequestRoomId(int id) => _pendingRoomId = id;
        internal static void RequestRoom(IRoom room) => _pendingRoomId = room.RoomConfig.RoomId;

        private readonly DispatcherTimer _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        private IRecorder? Recorder => this.DataContext as IRecorder;

        private static readonly HttpClient local = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromMinutes(30) };
        private NativeLiveWindow? Live => PlayerHost.Content as NativeLiveWindow;
        private string wallKey = "";
        private bool monitoring, wasLive;
        public PlaybackPage()
        {
            InitializeComponent();
            InitializeWorkspace();
            NativeLiveWindow.FollowVideoVisibility(EditSurface, LiveCommentPreview);
            TimelineDock.SizeChanged+=(_,__)=>{if(Clips.Visibility==Visibility.Visible)FitMonitor();};
            SizeChanged += (_,__) => LayoutEditor();
            previewTimer.Tick += PreviewTick;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            _refreshTimer.Tick += (s,e) => { if (monitoring) UpdateWall();
                else if (_selectedRoom != null && _selectedRoom.Streaming != wasLive && Clips.Visibility != Visibility.Visible)
                    OpenRoom(_selectedRoom); };
        }
        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if(songEdit!=null){if(editSession==null)await OpenTimeline(null);return;}
            if(timelineRequested){timelineRequested=false;await OpenTimeline(null);return;}
            _refreshTimer.Start();
            var pending = _pendingRoomId;
            _pendingRoomId = null;
            var room = pending is int id ? Recorder?.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == id || r.ShortId == id) : null;
            if (room == null && pending is int roomId && roomId > 0 && Recorder != null)
            {
                viewing = room = Recorder.CreateViewingRoom(roomId);
                try { await room.RefreshRoomInfoAsync(); }
                catch (Exception ex) { if (viewing==room) { ShowMonitor(); MessageBox.Show(ex.Message,"直播间加载失败"); } return; }
                if (viewing!=room || !IsLoaded) return;
            }
            if (room != null) OpenRoom(room);
            else ShowMonitor();
        }
        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _refreshTimer.Stop();
            monitoring = false;
            ResetWall();
            ClearPlayer();
            ReleaseViewing();
        }
        private void ReleaseViewing()
        {
            if (viewing == null) return;
            viewing.Dispose();
            viewing = null;
        }

        private void ClearPlayer()
        {
            if (Live != null) RootPage.Current?.VideoOpened(false);
            LiveLayout.Margin = new Thickness(14,8,14,8);
            CloseClip();
            PlayerHost.Content = null;
            _selectedRoom = null;
            _playbackServer?.Dispose();
            _playbackServer = null;
            BiliUploadService.LiveViewing=false;
            Clips.Visibility = Visibility.Collapsed;
            Segments.Items.Clear();
            Clips.IsEnabled = true;
        }
        internal void ShowMonitor()
        {
            ResetWall();
            ClearPlayer();
            ReleaseViewing();
            monitoring = true;
            Wall.Visibility = Visibility.Visible;
            wallKey = "-";
            UpdateWall();
        }
        private void BackButton_Click(object sender, RoutedEventArgs e) => ShowMonitor();
        private void OpenRoom(IRoom room)
        {
            monitoring = false;
            ResetWall();
            Wall.Visibility = Visibility.Collapsed;
            ClearPlayer();
            _selectedRoom = room;
            if (viewing != null && room != viewing) ReleaseViewing();
            wasLive = room.Streaming;
            StatusOverlay.Text = room.Streaming ? "" : "主播暂未开播";
            var current = new NativeLiveWindow(room);
            current.MenuRequested += ShowOptions;
            current.CaptureRequested += CaptureCurrentFrame;
            PlayerHost.Content = current;
            LiveLayout.Margin = new Thickness(0);
            WallPager.Visibility = Visibility.Collapsed;
            RootPage.Current?.VideoOpened(true);
            if (!room.Streaming || room == viewing) return;
            try
            {
                BiliUploadService.LiveViewing=true;
                _playbackServer = new LivePlaybackServer(_streamProvider, _danmakuSender) { Recorder = Recorder, CurrentRoomId = room.RoomConfig.RoomId };
                _playbackServer.Start();
                _ = _playbackServer.StartDvrAsync(room.RoomConfig.RoomId);
            }
            catch { StatusOverlay.Text = "回放缓存启动失败"; }
        }
        internal void LiveCommand(string action,Button anchor)
        {
            if (editSession != null)
            {
                if (!exporting && action=="prev") HideClips(this,new RoutedEventArgs());
                return;
            }
            if (action == "menu") ShowOptions(anchor);
            else if (action == "prev") ShowMonitor();
            else if (action == "next" && Recorder != null)
            {
                var rooms = Recorder.Rooms.ToList();
                if (rooms.Count > 1 || (rooms.Count == 1 && viewing != null))
                    OpenRoom(rooms[(rooms.FindIndex(r => r == _selectedRoom) + 1) % rooms.Count]);
            }
        }
        private void ShowOptions(Button anchor)
        {
            if (anchor.ContextMenu?.IsOpen == true) { anchor.ContextMenu.IsOpen = false; return; }
            var menu = new ContextMenu
            {
                PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                MinWidth = 168, VerticalOffset = 5, MaxHeight = Math.Max(160, ActualHeight - 100)
            };
            menu.Opened += (_,__) => menu.HorizontalOffset = anchor.ActualWidth - menu.ActualWidth;
            void Add(string title,RoutedEventHandler handler)
            {
                var option = new MenuItem { Header = title };
                option.Click += handler;
                menu.Items.Add(option);
            }
            if (_selectedRoom != null && _selectedRoom != viewing)
            {
                var roomToFollow=_selectedRoom;
                Add("歌舞切片",(_,__)=>Live?.OpenSongs(roomToFollow,_playbackServer,
                    ResolveCurrentRecordingFolder()??Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)));
            }
            if (_selectedRoom != null && _selectedRoom != viewing && _selectedRoom.Streaming) Add("直播剪辑",ShowClip);
            if(_selectedRoom?.Streaming==true)Add("收藏刚才 30 秒",(_,__)=>RememberLive());
            else if (_selectedRoom != null && !_selectedRoom.Streaming) Add("本地视频剪辑",async (_,__)=>await OpenTimeline(_selectedRoom.RoomConfig.RoomId));
            if (Live is NativeLiveWindow live)
            {
                var brightness = new MenuItem { Header = "播放亮度" };
                foreach (int dim in new[] { 0, 10, 20, 30 })
                {
                    var item = new MenuItem { Header = dim == 0 ? "原始亮度" : $"降低 {dim}%", IsChecked = live.Dimming == dim };
                    item.Click += (_, __) => live.SetDimming(dim);
                    brightness.Items.Add(item);
                }
                menu.Items.Add(brightness);
            }
            Add("打开录制目录",OpenFolderButton_Click);
            Add("监控室",BackButton_Click);
            var roomsMenu = new MenuItem { Header = "切换直播间" };
            foreach (var item in Recorder!.Rooms.Where(r => r != _selectedRoom))
            {
                var entry = new MenuItem { Header = new TextBlock { Text = item.Name, MaxWidth = 200,
                    TextTrimming = TextTrimming.CharacterEllipsis } };
                entry.Click += (_,__) => OpenRoom(item);
                roomsMenu.Items.Add(entry);
            }
            if (roomsMenu.HasItems) menu.Items.Add(roomsMenu);
            menu.IsOpen = true;
        }
        internal void SetPlayerVisible(bool visible)
        {
            Live?.SetSurface(visible);
            EditSurface.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            Wall.Visibility = visible && monitoring ? Visibility.Visible : Visibility.Collapsed;
        }
        internal void OpenRecordingFolder() => this.OpenFolderButton_Click(this, new RoutedEventArgs());
        internal void CaptureCurrentFrame() => this.CaptureButton_Click(this, new RoutedEventArgs());
        internal void ToggleCurrentClip() => this.ClipButton_Click(this, new RoutedEventArgs());

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)        {
            try
            {
                var dir = this.ResolveCurrentRecordingFolder();
                if (string.IsNullOrWhiteSpace(dir))
                {
                    logger.Warning("[实时播放] 打开文件夹失败：无当前录制文件");
                    return;
                }

                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
                logger.Information("[实时播放] 打开录制文件夹 {Dir}", dir);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[实时播放] 打开文件夹失败");
            }
        }

        /// <summary>当前录制文件所在目录；未录制时回退到录播根目录。</summary>
        private string? ResolveCurrentRecordingFolder()
        {
            var cur = this._selectedRoom?.CurrentRecordFilePath;
            if (!string.IsNullOrWhiteSpace(cur))
            {
                var dir = IOPath.GetDirectoryName(cur);
                if (!string.IsNullOrWhiteSpace(dir)) return dir;
            }

            try
            {
                if (this.DataContext is kirakira.Core.IRecorder rec)
                {
                    var d = rec.Config.Global.WorkDirectory;
                    if (!string.IsNullOrWhiteSpace(d)) return d;
                }
            }
            catch { }
            return null;
        }

        private const string StreamUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.0.0 Safari/537.36 Edg/132.0.0.0";

        private async void CaptureButton_Click(object sender, RoutedEventArgs e)
        {
            var live=Live;
            if(live==null) return;
            bool saved=false;
            try
            {
                var file=ResolveScreenshotPath();
                if(live.Snapshot(file))
                {
                    saved=await Task.Run(async ()=>{
                        for(int n=0;n<80;n++)
                        {
                            try
                            {
                                using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
                                {
                                    if(stream.Length>=32)
                                    {
                                        stream.Seek(-8,SeekOrigin.End);
                                        if(stream.ReadByte()==73 && stream.ReadByte()==69 &&
                                           stream.ReadByte()==78 && stream.ReadByte()==68) return true;
                                    }
                                }
                            }
                            catch(IOException) {}
                            await Task.Delay(40);
                        }
                        return false;
                    });
                    if(saved) logger.Information("[实时播放] 播放器截图已保存 {Path}",file);
                }
            }
            catch(Exception ex) { logger.Warning(ex,"[实时播放] 当前帧截图失败"); }
            if(live==Live) live.CaptureResult(saved);
        }

        /// <summary>截图保存路径：优先当前录制文件目录（切片同目录），否则回退录播根目录。</summary>
        private string ResolveScreenshotPath()
        {
            var cur = this._selectedRoom?.CurrentRecordFilePath;
            if (!string.IsNullOrWhiteSpace(cur))
            {
                var dir = IOPath.GetDirectoryName(cur);
                var baseName = IOPath.GetFileNameWithoutExtension(cur);
                if (!string.IsNullOrWhiteSpace(dir) && !string.IsNullOrWhiteSpace(baseName))
                    return IOPath.Combine(dir, baseName + "-screenshot-" + DateTime.Now.ToString("HHmmss_fffffff") + ".png");
            }

            return IOPath.Combine(this.ResolveRecordingFolder(), this.BuildScreenshotName() + ".png");
        }

        private string ResolveRecordingFolder()
        {
            try
            {
                if (this.DataContext is kirakira.Core.IRecorder rec)
                {
                    var dir = rec.Config.Global.WorkDirectory;
                    if (!string.IsNullOrWhiteSpace(dir)) return dir!;
                }
            }
            catch { }
            return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        }

        private string BuildScreenshotName()
        {
            var roomName = this._selectedRoom?.Name ?? "live";
            var invalid = IOPath.GetInvalidFileNameChars();
            var sb = new System.Text.StringBuilder();
            foreach (var c in roomName)
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            return sb.ToString() + "_截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss_fffffff");
        }

        private void ClipButton_Click(object sender, RoutedEventArgs e)
        {
            this._selectedRoom?.ToggleClip();
        }
    }
}
