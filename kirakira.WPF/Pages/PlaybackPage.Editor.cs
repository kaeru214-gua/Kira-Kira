#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using Newtonsoft.Json.Linq;
using Microsoft.WindowsAPICodePack.Dialogs;
using Microsoft.WindowsAPICodePack.Dialogs.Controls;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        private readonly DispatcherTimer previewTimer = new() { Interval=TimeSpan.FromMilliseconds(75) };
        private LibVLC? editEngine;
        private MediaPlayer? previewPlayer;
        private CancellationTokenSource? editSession;
        private (string Path,double Duration,bool Dvr) source;
        private double cursor, left, right, grabOffset, loadedDuration;
        private bool updatingBounds, rangePlaying, exporting;
        private int grip, revision;
        private double? seekPending;
        private DateTime seekAfter;
        private bool resumeAfterDrag;
        int originalDelayMs,dragAudioStart;
        double audioGrabX;
        internal static int DragOffset(int initial,double dx,double span,double width)=>
            (int)Math.Round(Math.Max(-10000,Math.Min(10000,initial+dx*1000*span/Math.Max(1,width))));
        void SetAudioOffset(int ms,bool apply){
            originalDelayMs=Math.Max(-10000,Math.Min(10000,ms));
            AudioOffset.Content=originalDelayMs==0?"对齐 0 ms":originalDelayMs.ToString("+0;-0")+" ms";
            PositionWave();
            if(!apply)return;
            StopAudioSample();
            if(previewPlayer!=null)previewPlayer.SetAudioDelay(originalDelayMs*1000L);
            StopWave();RequestWave();
        }
        void NudgeSound(object sender,RoutedEventArgs e){
            if(exporting||source.Duration<=0)return;
            int delta=int.Parse((string)((Button)sender).Tag,CultureInfo.InvariantCulture);
            SetAudioOffset(delta==0?0:originalDelayMs+delta,true);Checkpoint();
        }
        double lastOriginal=100;
        void OriginalVolumeChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(SourceMute==null)return;
            if(e.NewValue>0)lastOriginal=e.NewValue;
            SourceMute.Content=e.NewValue==0?"原声静音":$"原声 {e.NewValue:0}%";
            if(OriginalVolume!=null)SetEditVolume(editVolume);
        }
        void ToggleSourceMute(object sender,RoutedEventArgs e){
            OriginalVolume.Value=OriginalVolume.Value>0?0:lastOriginal;
            Checkpoint();
        }
        private int editVolume=60;
        private CancellationTokenSource? frameJob;
        private double stripSpan;
        private static string FineTime(double value)=>TimeSpan.FromSeconds(Math.Max(0,value)).ToString(@"hh\:mm\:ss\.fff");
        private void SetEditVolume(int value)
        {
            StopAudioSample();editVolume=Math.Max(0,Math.Min(100,value));
            if(previewPlayer!=null)previewPlayer.Volume=(int)Math.Round(editVolume*OriginalVolume.Value/100);
            EditSound.Content=editVolume==0?"试听静音":$"试听 {editVolume}%";
        }
        private void EditVolumeWheel(object sender,MouseWheelEventArgs e)
        {
            SetEditVolume(editVolume+Math.Sign(e.Delta)*10);
            e.Handled=true;
        }
        private void EditVolumeMenu(object sender,RoutedEventArgs e)
        {
            var menu=new ContextMenu { PlacementTarget=EditSound,Placement=System.Windows.Controls.Primitives.PlacementMode.Top };
            for(int n=10;n>=0;n--){
                int level=n*10;
                var item=new MenuItem {Header=level==0?"静音":level+"%",IsChecked=editVolume==level};
                item.Click+=(_,__)=>SetEditVolume(level);
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }

        private void StopFilmstrip()
        {
            StopWave();
            frameJob?.Cancel();
            frameJob?.Dispose();
            frameJob=null;
            stripSpan=0;
            Filmstrip.Children.Clear();
        }

        // Read one small frame at a time, never decode the full recording into memory.
        private async Task FillFilmstrip(string path,double duration,int count,CancellationToken ct,double offset)
        {
            await Task.Delay(180);if(ct.IsCancellationRequested)return;
            var cells=new Image[count];
            for(int i=0;i<count;i++){
                cells[i]=new Image {Stretch=System.Windows.Media.Stretch.UniformToFill,Margin=new Thickness(0,0,1,0)};
                Filmstrip.Children.Add(cells[i]);
            }
            try {
                int failures=0;
                foreach(int i in Enumerable.Range(0,count).OrderBy(i=>Math.Abs((i+.5)*duration/count+offset-cursor))){
                    ct.ThrowIfCancellationRequested();
                    var pos=offset+(i+.5)*duration/count;
                    var frame=await Task.Run(()=>ClipFrame(path,pos,ct),ct);
                    ct.ThrowIfCancellationRequested();
                    if(frame!=null)cells[i].Source=frame;
                    else if(++failures>=3)break;
                }
            }
            catch(OperationCanceledException) { }
            catch(Exception ex){logger.Debug(ex,"时间轴缩略图读取失败");}
        }

        private static System.Windows.Media.Imaging.BitmapSource? ClipFrame(string path,double time,CancellationToken ct,int width=160,int height=90)
        {
            ct.ThrowIfCancellationRequested();
            int stride=width*3;
            using var process=new System.Diagnostics.Process();
            process.StartInfo=new System.Diagnostics.ProcessStartInfo {
                FileName=File.Exists(VideoCompressService.FfmpegPath)?VideoCompressService.FfmpegPath:"ffmpeg",
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                Arguments="-hide_banner -loglevel error -nostdin -threads 1 -ss "+time.ToString("0.000",CultureInfo.InvariantCulture)+
                    " -i \""+path+"\" -map 0:v:0 -an -sn -dn -frames:v 1 -filter_threads 1 -vf scale="+width+":"+height+":force_original_aspect_ratio=increase,crop="+width+":"+height+" -threads 1 -pix_fmt bgr24 -f rawvideo pipe:1"
            };
            process.Start();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(5500);
            using var stop=timeout.Token.Register(()=>{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
            process.BeginErrorReadLine();
            var pixels=new byte[stride*height];
            var stream=process.StandardOutput.BaseStream;
            for(int offset=0;offset<pixels.Length;){
                int read=stream.Read(pixels,offset,pixels.Length-offset);
                if(read==0)return null;
                offset+=read;
            }
            process.WaitForExit();
            ct.ThrowIfCancellationRequested();
            var image=System.Windows.Media.Imaging.BitmapSource.Create(width,height,96,96,System.Windows.Media.PixelFormats.Bgr24,null,pixels,stride);
            image.Freeze();
            return image;
        }
        private sealed class Segment : System.ComponentModel.INotifyPropertyChanged
        {
            public double Start, End;
            [Newtonsoft.Json.JsonIgnore] public System.Windows.Media.ImageSource? Thumbnail {get;private set;}
            [Newtonsoft.Json.JsonIgnore] public string Label=>ToString();
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            private static readonly SemaphoreSlim frameSlots=new(2,2);
            private int version;
            public async void UpdateImage(string path,CancellationToken token)
            {
                int job=++version;
                PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Label)));
                try {
                    await Task.Delay(240,token);
                    if(job!=version)return;
                    var pos=(Start+End)/2;
                    await frameSlots.WaitAsync(token);
                    try{
                        if(job!=version)return;
                        var image=await Task.Run(()=>ClipFrame(path,pos,token),token);
                        if(job!=version || token.IsCancellationRequested)return;
                        Thumbnail=image;
                    }finally{frameSlots.Release();}
                    PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumbnail)));
                }
                catch(OperationCanceledException){}
                catch(Exception ex){ logger.Debug(ex,"读取选段缩略图失败"); }
            }
            public override string ToString() => Stamp(Start) + "  –  " + Stamp(End);
        }
        private static string Stamp(double seconds) => TimeSpan.FromSeconds(Math.Max(0,seconds)).ToString(@"hh\:mm\:ss");
        private void LayoutEditor()
        {
            if (Clips?.Visibility != Visibility.Visible) return;
            if(focusedPreview)return;
            FitTrack();
            var space=Math.Max(0,ActualWidth-48);
            var w=Math.Max(220,Math.Min(space*.38,sideWidth??Math.Min(340,Math.Max(238,ActualWidth*.265))));
            bool pro=ProMode.IsChecked==true;
            bool collapsed=pro&&hideInspector&&editingLocal&&_playbackServer==null&&CaptionPane.Visibility!=Visibility.Visible&&!exporting;
            if(collapsed)w=0;
            EditorSidebar.Visibility=RightGrip.Visibility=collapsed?Visibility.Collapsed:Visibility.Visible;
            LayerBar.Visibility=LibraryGrip.Visibility=pro&&hideLibrary?Visibility.Collapsed:Visibility.Visible;
            LayerBar.Width=Math.Max(156,Math.Min(space-w-330,libraryWidth??Math.Min(216,ActualWidth*.195)));
            // Leave the live monitor in its native top-right slot.
            bool full=editingLocal && _playbackServer==null;
            double barWidth=full?space:space-w;
            Grid.SetColumnSpan(EditorHeader,full?2:1);
            EditorHeader.Margin=new Thickness(0,0,full?0:10,0);
            EditorSidebar.Margin=new Thickness(0,full?56:8,0,0);
            RightGrip.Margin=new Thickness(-10,full?56:0,0,0);
            EditorTitle.Visibility=barWidth>555?Visibility.Visible:Visibility.Collapsed;
            SaveState.Visibility=barWidth>640?Visibility.Visible:Visibility.Collapsed;
            DetailWidth.Width = EditWidth.Width = new GridLength(w);
            FitMonitor();
        }
        void FitMonitor(){
            double room=Math.Max(0,ActualHeight-16-TimelineDock.ActualHeight);
            var h=editingLocal && _playbackServer==null?0:
                Math.Min(DetailWidth.Width.Value*9/16,Math.Max(54,room-234));
            DetailHeight.Height=MiniHeight.Height=new GridLength(h);
        }
        void ApplyClipTemplate(string host,string title){
            try{
                var fields=PostingDesk.Apply(UserSessionStore.Load()?.Uid??0,"普通切片",host,title,
                    new UploadOverrides{Title=ClipTitle.Text,Tags=ClipTags.Text,Desc=ClipDescription.Text});
                ClipTitle.Text=fields.Title;ClipTags.Text=fields.Tags;ClipDescription.Text=fields.Desc;
            }catch{ClipHint.Text="投稿模板读取失败，已沿用原文案。";}
        }
        private async void ShowClip(object sender, RoutedEventArgs e)
        {
            if(_selectedRoom!=null && !_selectedRoom.Streaming){await OpenTimeline(_selectedRoom.RoomConfig.RoomId);return;}
            if (_selectedRoom == null || _playbackServer == null || editSession != null) return;
            fromTools=false;
            ShowEditorStart(false);
            EditorTitle.Text="直播剪辑";CloseEditor.Content="返回直播";
            CleanOptions();
            editSessionId=Guid.NewGuid().ToString("N");
            editSession = new CancellationTokenSource();
            ClipTitle.Text = ("【"+_selectedRoom.Name+"】"+_selectedRoom.Title).Trim();
            if (ClipTitle.Text.Length>80) ClipTitle.Text=ClipTitle.Text.Substring(0,80);
            ClipDescription.Text = "";
            ClipTags.Text = _selectedRoom.Name + ",直播切片";
            ApplyClipTemplate(_selectedRoom.Name,_selectedRoom.Title);
            LiveName.Text = "直播中   ·   " + _selectedRoom.Name;
            Live?.EditMode(true);
            Grid.SetColumn(PlayerHost,1);
            Grid.SetRowSpan(PlayerHost,1);
            Clips.Visibility=Visibility.Visible;
            LayoutEditor();
            await LoadSource();
        }
        private void EditorVisible(object sender, DependencyPropertyChangedEventArgs e)
        {
            if(!Clips.IsVisible && focusedPreview)SetFocusPreview(false);
            if (Clips.IsVisible && editSession != null) previewTimer.Start();
            else
            {
                previewTimer.Stop();
                StopSounds();
                if (previewPlayer?.IsPlaying==true) previewPlayer.SetPause(true);
            }
        }
        private async void RefreshClip(object sender,RoutedEventArgs e)
        {
            if (!exporting) await LoadSource();
        }
        private static void RemoveSnapshot((string Path,double Duration,bool Dvr) input)
        {
            if (input.Dvr && Path.GetFileName(input.Path).StartsWith("editor-",StringComparison.Ordinal))
                try { File.Delete(input.Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        private void ReleasePreview()
        {
            StopShuttle();
            RestoreCamera(null);
            StopAudioSample();StopSounds();lastCrop="";attachedAss=false;
            StopFilmstrip();
            ScrubBadge.Visibility=Visibility.Collapsed;
            var old = previewPlayer;
            var engine = editEngine;
            var input = source;
            source = default;
            EditSurface.MediaPlayer=null;
            previewPlayer=null;
            editEngine=null;
            seekPending=null;
            queuePreview=null;rangePlaying=false;cueStop=null;repeatFrom=null;
            _ = Task.Run(() => {
                try { old?.Stop(); }
                catch(Exception ex){logger.Debug(ex,"停止预览播放器失败");}
                finally {
                    try{old?.Dispose();}catch(Exception ex){logger.Debug(ex,"释放播放器失败");}
                    try{engine?.Dispose();}catch(Exception ex){logger.Debug(ex,"释放预览引擎失败");}
                    RemoveSnapshot(input);
                }
            });
        }
        private void CloseClip()
        {
            ResetMix();ResetLibraryScope();
            if (editSession == null) return;
            FinishProject();ResetProxy();
            ResetExport();
            revision++;
            grip=0;
            if (Track.IsMouseCaptured) Track.ReleaseMouseCapture();
            exportCancel?.Cancel();
            ClearComments();
            ClearMoments();
            ResetLayers();Library.Items.Clear();LibraryTip.Text="拖入文件，或点上方按钮导入";
            RangeMessage();
            editingLocal=false;selectedFile=null;
            Sessions.ItemsSource=null;Sessions.Visibility=Visibility.Collapsed;
            PlayerHost.Visibility=Visibility.Visible;
            var folder=EditFolder;
            editSession.Cancel();
            editSession.Dispose();
            editSession = null;
            previewTimer.Stop();
            ReleasePreview();
            StopWave();
            if(LocalInference.Light||LocalInference.Recording){ClipWave.ClearCache();MediaProbe.ClearCache();}
            queuePreview=null;Segments.Items.Clear();
            exporting=false;
            Clips.IsEnabled=true;
            Clips.Visibility=Visibility.Collapsed;
            Grid.SetColumn(PlayerHost,0);
            Grid.SetRowSpan(PlayerHost,2);
            requested=null;
            EditWidth.Width=MiniHeight.Height=new GridLength(0);
            Live?.EditMode(false);
            _=Task.Run(async ()=>{
                await Task.Delay(1500);
                try{
                    if(!Directory.Exists(folder))return;
                    foreach(var f in Directory.GetFiles(folder))
                        if(Guid.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(f),"N",out _) &&
                            (f.EndsWith(".ass")||f.EndsWith(".jpg")))File.Delete(f);
                    Directory.Delete(folder,false);
                }catch(Exception ex){logger.Debug(ex,"剪辑临时文件清理失败");}
            });
        }
        private void HideClips(object sender,RoutedEventArgs e){
            if(songEdit!=null){Window.GetWindow(this)?.Close();return;}
            bool tools=editingLocal&&fromTools;
            CloseClip();
            if(tools)RootPage.Current?.NavigateToPage("ToolboxHomePage");
        }
        private async Task LoadSource()
        {
            var server=_playbackServer;
            if (editSession==null || (editingLocal ? selectedFile==null : server==null)) return;
            int req=++revision;
            grip=0;
            if(Track.IsMouseCaptured)Track.ReleaseMouseCapture();
            ScrubBadge.Visibility=Visibility.Collapsed;
            ClipHint.Text="读取可剪辑范围…";
            PublishClip.IsEnabled=Export.IsEnabled=WithComments.IsEnabled=false;
            try
            {
                string? file=selectedFile?.PathName;
                (string Path,double Duration,bool Dvr) next=file==null?await Task.Run(server!.EditorSource):
                    (file,await Task.Run(()=>MediaProbe.Probe(file)?.DurationSec??0),false);
                if (revision!=req) { RemoveSnapshot(next); return; }
                if (next.Duration < 1) { RemoveSnapshot(next); throw new InvalidOperationException("缓存不足，请稍后更新范围"); }
                bool keep=source.Duration>0 && next.Dvr==source.Dvr && (next.Dvr || source.Path==next.Path) && next.Duration>=right;
                if(!keep){FinishProject();ClearMoments();ClearComments();removedChat.Clear();ResetLibraryScope();}
                ReleasePreview();
                ShowEditorStart(false);
                source=next;
                loadedDuration=source.Duration;
                if (!keep)
                {
                    queuePreview=null;Segments.Items.Clear();
                    right=Math.Floor(source.Duration);
                    left=editingLocal?0:Math.Max(0,right-30);
                    if(editingLocal)right=Math.Min(30,source.Duration);
                    if(songEdit!=null){
                        left=songEdit.Begin;right=Math.Min(songEdit.End,source.Duration);
                        if(left>=right){source=default;throw new InvalidOperationException("原片长度已变化，请重新识别。");}
                    }
                    cursor=left;
                    if(locateSpeech is { } jump&&jump.file==source.Path)cursor=Math.Min(source.Duration,jump.time);
                }
                if(!keep){Zoom.Value=Pan.Value=0;fps=0;Layers.Aspect=16d/9;RangeMessage();}
                _=ReadRate(next.Path,req);
                DrawScale();
                Bounds();
                LibVLCSharp.Shared.Core.Initialize();
                editEngine=PlaybackEffects.Current.CreateEngine("--no-video-title-show","--quiet","--avcodec-threads=2");
                previewPlayer=new MediaPlayer(editEngine);
                EditSurface.MediaPlayer=previewPlayer;
                using var media=new Media(editEngine,PreviewInput,FromType.FromPath);
                PlaybackEffects.Current.Configure(previewPlayer);
                // The editor owns subtitle selection. Auto-detected tracks would not appear in the export.
                media.AddOption(":no-sub-autodetect-file");
                if(editingLocal)media.AddOption(":sub-track=9999");
                media.AddOption(":start-time="+cursor.ToString(CultureInfo.InvariantCulture));
                if (!previewPlayer.Play(media)) throw new InvalidOperationException("无法打开预览");
                SetEditVolume(editVolume);
                PreviewPlay.Content="暂停";
                previewTimer.Start();
                ClipHint.Text=(editingLocal?"本地录播":source.Dvr ? "回放缓存" : "当前录制文件")+"  ·  "+Stamp(source.Duration)+"\n拖动手柄调整选段，拖动画面条定位。拖动时静音，松开后恢复。";
                WithComments.IsEnabled=PublishClip.IsEnabled=Export.IsEnabled=true;
                if(!keep){
                    if(songEdit!=null)ApplySongSelection();
                    var location=locateSpeech;
                    locateSpeech=null;
                    BeginProject();
                    if(req==revision&&location is { } hit&&hit.file==source.Path){
                        previewPlayer?.SetPause(true);Seek(hit.time);CenterOn(cursor);Layers.ShowTime(cursor);
                    }
                }
                if(req!=revision)return;
                if(WithComments.IsChecked==true||ChatSearch.IsExpanded)CommentsClick(this,new RoutedEventArgs());
            }
            catch(Exception ex)
            {
                if (revision!=req) return;
                ClipHint.Text=ex.Message;
                PublishClip.IsEnabled=Export.IsEnabled=WithComments.IsEnabled=source.Duration>0;
            }
        }
        private async Task RefreshDvrLength(int req)
        {
            var server=_playbackServer;
            if (server==null) return;
            try
            {
                var data=JObject.Parse(await local.GetStringAsync(server.BaseUrl+"/api/dvr/status"));
                if(req!=revision || !source.Dvr || exporting || grip!=0) return;
                var duration=(double?)data["duration"] ?? 0;
                if(duration>source.Duration+.5)
                {
                    source.Duration=duration;
                    DrawScale();
                    ClipHint.Text="回放缓存  ·  "+Stamp(duration);
                }
            }
            catch (Exception ex) {logger.Debug(ex,"刷新剪辑范围失败");}
        }
        private void PreviewTick(object? sender,EventArgs e)
        {
            var p=previewPlayer;
            if (p==null || source.Duration<=0) return;
            WatchPreview(p.IsPlaying);
            var displayTime=seekPending??(grip!=0 || (frameHold && !p.IsPlaying)?cursor:p.Time/1000d);
            Layers.ShowTime(displayTime);
            UpdateCameraGuide(displayTime);
            PreviewExtras(displayTime);
            UpdateLiveHeat();
            IndexChat();
            if(ComposedChat && WithComments.IsChecked==true)
                DrawLiveComments(displayTime);
            if (!exporting && grip==0 && source.Dvr && DateTime.UtcNow>=nextRangeCheck)
            {
                nextRangeCheck=DateTime.UtcNow.AddSeconds(6);
                _=RefreshDvrLength(revision);
            }
            if (!exporting && grip==0 && !source.Dvr && _selectedRoom?.CurrentRecordFilePath==source.Path &&
                DateTime.UtcNow>=nextRangeCheck)
            {
                nextRangeCheck=DateTime.UtcNow.AddSeconds(3);
                var length=_selectedRoom?.Stats?.FileMaxTimestamp.TotalSeconds ?? 0;
                if (length>source.Duration && length<86400)
                {
                    source.Duration=length;
                    DrawScale();
                }
            }
            if(grip!=4 && p.IsPlaying && p.AudioDelay!=originalDelayMs*1000L)p.SetAudioDelay(originalDelayMs*1000L);
            if (seekPending.HasValue)
            {
                if (cursor>=loadedDuration && source.Duration>loadedDuration+.5 && grip==0 && !exporting)
                {
                    seekPending=null;
                    _=LoadSource();
                    return;
                }
                if (DateTime.UtcNow<seekAfter) return;
                var next=seekPending.Value;
                if(p.State==VLCState.Ended) { p.Stop(); p.Play(); return; }
                if(p.State==VLCState.Opening || p.State==VLCState.Buffering)return;
                seekPending=null;
                seekAfter=DateTime.UtcNow.AddMilliseconds(65);
                p.Time=(long)(Math.Min(next,Math.Max(0,loadedDuration-.08))*1000);
                if((grip!=0||frameHold) && p.IsPlaying)p.SetPause(true);
                return;
            }
            if (grip!=0) return;
            if (p.State==VLCState.Error) { ClipHint.Text="预览读取失败，请更新范围"; previewTimer.Stop(); return; }
            if (p.State==VLCState.Ended) cursor=loadedDuration;
            else if (p.Time>=0 && (!frameHold||p.IsPlaying)) cursor=Math.Min(source.Duration,p.Time/1000d);
            if ((p.IsPlaying || (p.State==VLCState.Ended && (queuePreview!=null||repeatFrom.HasValue))) && cursor >= (cueStop ?? (rangePlaying ? right : source.Duration)))
            {
                if(repeatFrom is double a&&cueStop is double b){
                    Seek(a);repeatFrom=a;cueStop=b;
                    if(!p.IsPlaying)p.Play();
                    return;
                }
                if(queuePreview!=null && PlayNextPart())return;
                p.SetPause(true); queuePreview=null;rangePlaying=false;cueStop=null;repeatFrom=null;
            }
            PreviewPlay.Content=p.IsPlaying ? "暂停" : "播放";
            DrawTrack();
        }
        System.Collections.Generic.Queue<Segment>? queuePreview;
        void PlayListPreview(object sender,RoutedEventArgs e){
            if(previewPlayer==null||exporting||Segments.Items.Count==0)return;
            queuePreview=new System.Collections.Generic.Queue<Segment>(Segments.Items.Cast<Segment>());
            PlayNextPart();
        }
        bool PlayNextPart(){
            var q=queuePreview;queuePreview=null;
            if(q==null||q.Count==0||previewPlayer==null)return false;
            var part=q.Dequeue();
            Seek(part.Start);queuePreview=q;cueStop=part.End;
            if(!previewPlayer.IsPlaying)previewPlayer.Play();
            ClipHint.Text=$"列表连播 · {part.Start:0.##}～{part.End:0.##} 秒，后面还有 {q.Count} 段";
            return true;
        }
        private void TogglePreview(object sender,RoutedEventArgs e)
        {
            if(selectedMix!=null)StopMixStill();
            StopShuttle();
            var p=previewPlayer;
            if (p==null) return;
            queuePreview=null;rangePlaying=false;cueStop=null;repeatFrom=null;
            StopAudioSample();if (p.IsPlaying) p.SetPause(true);
            else { if (cursor>=source.Duration-.2 || p.State==VLCState.Ended) Seek(0); p.Play(); }
        }
        double? repeatFrom;
        internal static (double start,double end) AuditionBounds(double a,double b,double duration,int edge){
            if(edge==0)return (a,b);
            double t=edge<0?a:b;
            return (Math.Max(0,t-1),Math.Min(duration,t+1));
        }
        void OpenAudition(object sender,RoutedEventArgs e){
            var menu=new ContextMenu{PlacementTarget=AuditionMenu,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            void Add(string title,int edge){
                var item=new MenuItem{Header=title};
                item.Click+=(_,__)=>{
                    if(previewPlayer==null||exporting||!ValidRange())return;
                    var (a,b)=AuditionBounds(left,right,source.Duration,edge);
                    Seek(a);cueStop=b;repeatFrom=a;
                    if(!previewPlayer.IsPlaying)previewPlayer.Play();
                    ClipHint.Text=title+" · 点暂停或拖动播放头退出，不改变选段和成片。";
                };
                menu.Items.Add(item);
            }
            Add("循环试听选段",0);Add("循环检查入点前后 1 秒",-1);Add("循环检查出点前后 1 秒",1);
            menu.Items.Add(new Separator());
            var cuts=Segments.Items.Cast<Segment>().SelectMany(x=>new[]{x.Start,x.End})
                .Concat(new[]{left,right}).Distinct().OrderBy(x=>x).ToArray();
            void Jump(string label,double? time){
                var item=new MenuItem{Header=label,IsEnabled=time.HasValue};
                item.Click+=(_,__)=>{
                    if(time is not double target||editSession==null||exporting||CameraBusy)return;
                    previewPlayer?.SetPause(true);
                    Seek(target);
                    ClipHint.Text=label+" · "+FineTime(target)+"，选段不变。";
                };
                menu.Items.Add(item);
            }
            Jump("上一切点",cuts.Where(x=>x<cursor-.001).Select(x=>(double?)x).LastOrDefault());
            Jump("下一切点",cuts.Where(x=>x>cursor+.001).Select(x=>(double?)x).FirstOrDefault());
            menu.IsOpen=true;
        }
        private void PlayRange(object sender,RoutedEventArgs e)
        {
            if (previewPlayer==null || !ValidRange()) return;
            Seek(left); rangePlaying=true;
            if (!previewPlayer.IsPlaying) previewPlayer.Play();
        }
        private void Seek(double t,bool fromShuttle=false)
        {
            if(selectedMix!=null)StopMixStill();
            if(!fromShuttle)StopShuttle();
            StopAudioSample();queuePreview=null;rangePlaying=false;cueStop=null;repeatFrom=null;frameHold=false;
            cursor=Math.Max(0,Math.Min(source.Duration,t));
            seekPending=cursor;
            // Keep the latest target; pointer events must not push the next seek into the future.
            if(grip==0)seekAfter=DateTime.MinValue;
            DrawTrack();
        }
        double fps,stripOffset;
        bool changingScale,frameHold;
        double SpanSeconds=>source.Duration>0?source.Duration/Math.Pow(Math.Max(1,source.Duration/2),Zoom.Value):1;
        async Task ReadRate(string path,int id){
            try{
                var f=await Task.Run(()=>MediaProbe.Probe(path));
                if(id!=revision || f==null)return;
                fps=f.Fps;
                var shown=proxyEnabled?await Task.Run(()=>MediaProbe.Probe(PreviewInput)):f;
                if(id!=revision)return;
                frameW=shown?.Width??0;frameH=shown?.Height??0;
                Layers.Aspect=f.Height>0?(double)f.Width/f.Height:16d/9;
            }
            catch(Exception ex){logger.Debug(ex,"读取帧率失败");}
        }
        void StepFrame(object sender,RoutedEventArgs e){
            if(previewPlayer==null)return;
            if(fps<=0){ClipHint.Text="暂未读到帧率";return;}
            previewPlayer.SetPause(true);
            double t=(Math.Round(cursor*fps)+int.Parse((string)((Button)sender).Tag))/fps;
            Seek(Math.Min(t,Math.Max(0,source.Duration-1/fps)));frameHold=true;
            CenterOn(cursor);
        }
        void CenterOn(double t){
            if(Zoom.Value>0 && (t<Pan.Value||t>Pan.Value+SpanSeconds))Pan.Value=Math.Max(0,t-SpanSeconds/2);
        }
        void ZoomWheel(object sender,MouseWheelEventArgs e){
            if(source.Duration<=0||Track.ActualWidth<1||grip!=0)return;
            double fraction=Math.Max(0,Math.Min(1,e.GetPosition(Track).X/Track.ActualWidth));
            double position=Pan.Value+SpanSeconds*fraction;
            Zoom.Value=Math.Min(1,Math.Max(0,Zoom.Value+Math.Sign(e.Delta)*.08));
            Pan.Value=Math.Max(0,position-SpanSeconds*fraction);e.Handled=true;
        }
        void FullScale(object sender,RoutedEventArgs e)=>Zoom.Value=0;
        void ZoomChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(Pan==null||source.Duration<=0)return;
            DrawScale();Pan.Value=Math.Max(0,cursor-SpanSeconds/2);DrawTrack();
        }
        void PanChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(!changingScale && source.Duration>0){DrawScale();DrawTrack();}
        }
        private void TimelineResize(object sender,SizeChangedEventArgs e) { DrawScale(); DrawTrack(); PaintHeat(); }
        private void DrawScale()
        {
            DrawLanes();
            if (source.Duration<=0 || Track.ActualWidth<=0) return;
            double w=Rail.Width=Track.ActualWidth;
            WaveHandle.Width=w;WaveHandle.Height=Math.Max(0,TrackHost.Height-84);
            int count=Math.Max(4,Math.Min(22,(int)Math.Round(w/82)));
            var span=SpanSeconds;
            changingScale=true;
            Pan.Maximum=Math.Max(0,source.Duration-span);Pan.ViewportSize=span;
            Pan.SmallChange=span/20;Pan.LargeChange=span*.8;
            changingScale=false;PaintHeat();
            if(editSession!=null && span>0 && (frameJob==null || stripOffset!=Pan.Value || span<stripSpan || span>stripSpan*1.12)){
                StopFilmstrip();
                stripSpan=span;stripOffset=Pan.Value;
                frameJob=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
                _=FillFilmstrip(PreviewInput,span,count,frameJob.Token,stripOffset);
                RequestWave();
            }
            PaintWave();
            Marks.Children.Clear();
            // Do not stretch older samples over newly recorded time.
            Rail.Width=w*stripSpan/span;
            int n=Math.Max(1,(int)(w/90));
            for(int i=0;i<=n;i++)
            {
                var label=new TextBlock {Text=span<60?FineTime(Pan.Value+span*i/n):Stamp(Pan.Value+span*i/n),FontSize=11};
                label.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                Canvas.SetTop(label,TrackHost.Height-23); Canvas.SetLeft(label,Math.Max(0,w-78)*i/n);
                Marks.Children.Add(label);
            }
        }
        private void DrawTrack()
        {
            if(source.Duration<=0) return;
            double scale=Track.ActualWidth/SpanSeconds;
            double l=Math.Max(0,Math.Min(Track.ActualWidth,(left-Pan.Value)*scale));
            double r=Math.Max(0,Math.Min(Track.ActualWidth,(right-Pan.Value)*scale));
            BeforeBand.Width=l;
            Canvas.SetLeft(AfterBand,r);
            AfterBand.Width=Math.Max(0,Track.ActualWidth-r);
            Canvas.SetLeft(SelectionBand,l);
            SelectionBand.Width=r-l;
            // The parent reserves a gutter for each handle, even at 0 and at EOF.
            var end=Pan.Value+SpanSeconds;
            InGrip.Visibility=left>=Pan.Value-.000001 && left<=end+.000001?Visibility.Visible:Visibility.Hidden;
            OutGrip.Visibility=right>=Pan.Value-.000001 && right<=end+.000001?Visibility.Visible:Visibility.Hidden;
            Canvas.SetLeft(InGrip,l-InGrip.Width);
            Canvas.SetLeft(OutGrip,r);
            Canvas.SetLeft(Head,(cursor-Pan.Value)*scale-1);
            if(laneHead!=null)Canvas.SetLeft(laneHead,(cursor-Pan.Value)*Track.ActualWidth/SpanSeconds);
            if(grip!=0)ScrubTime.Text=(grip==1?"起点  ":grip==2?"终点  ":"")+FineTime(cursor);
            ClockLabel.Text=FineTime(cursor)+"  /  "+Stamp(source.Duration);
            LengthLabel.Text=$"{right-left:0.#} 秒";
        }
        private void Bounds()
        {
            updatingBounds=true;
            StartSec.Text=left.ToString("0.######");
            EndSec.Text=right.ToString("0.######");
            updatingBounds=false;
            UpdateSelection();
            UpdateOutput();
            DrawTrack();
        }
        private void EndDrag(object sender,MouseEventArgs e)
        {
            if(grip==0)return;
            if(grip==4){
                grip=0;SetAudioOffset(originalDelayMs,true);Checkpoint();
                if(resumeAfterDrag)previewPlayer?.SetPause(false);
                return;
            }
            if(grip!=3 && Segments.SelectedItem is Segment selected && editSession!=null)
                selected.UpdateImage(source.Path,editSession.Token);
            grip=0;
            ScrubBadge.Visibility=Visibility.Collapsed;
            seekAfter=DateTime.MinValue;
            var before=previewPlayer;
            if(before==null)return;
            PreviewTick(null,EventArgs.Empty);
            if(previewPlayer!=before)return;
            previewPlayer.Mute=false;
            if(resumeAfterDrag && cursor<source.Duration-.08)previewPlayer.SetPause(false);
            else previewPlayer.SetPause(true);
        }
        private void TimelineDown(object sender,MouseButtonEventArgs e)
        {
            if(source.Duration<=0 || exporting || projectBusy) return;
            if(WaveHandle.IsMouseOver && !InGrip.IsMouseOver && !OutGrip.IsMouseOver){
                e.Handled=true;
                if(e.ClickCount>1){SetAudioOffset(0,true);Checkpoint();return;}
                if(!Track.CaptureMouse())return;
                grip=4;audioGrabX=e.GetPosition(Track).X;dragAudioStart=originalDelayMs;
                resumeAfterDrag=previewPlayer?.IsPlaying==true;previewPlayer?.SetPause(true);
                StopAudioSample();return;
            }
            dragEnd=right;dragLength=right-left;RangeMessage();
            grip=InGrip.IsMouseOver ? 1 : OutGrip.IsMouseOver ? 2 : 3;
            var x=e.GetPosition(Track).X;
            grabOffset=grip==3 ? 0 : x-((grip==1 ? left : right)-Pan.Value)*Track.ActualWidth/SpanSeconds;
            if(!Track.CaptureMouse()){grip=0;return;}
            resumeAfterDrag=previewPlayer?.IsPlaying==true;
            if(previewPlayer!=null){
                previewPlayer.Mute=true;
                previewPlayer.SetPause(true);
            }
            ScrubBadge.Visibility=Visibility.Visible;
            seekAfter=DateTime.MinValue;
            dragHead=cursor;
            DragTime(e); PreviewTick(null,EventArgs.Empty); e.Handled=true;
        }
        private void TimelineMove(object sender,MouseEventArgs e) { if (Track.IsMouseCaptured && grip!=0) DragTime(e); }
        private void TimelineUp(object sender,MouseButtonEventArgs e)
        {
            if (grip==0) return;
            DragTime(e); Track.ReleaseMouseCapture();
        }
        private void DragTime(MouseEventArgs e)
        {
            if(grip==4){
                SetAudioOffset(DragOffset(dragAudioStart,e.GetPosition(Track).X-audioGrabX,SpanSeconds,Track.ActualWidth),false);
                return;
            }
            double t=Pan.Value+Math.Max(0,Math.Min(1,(e.GetPosition(Track).X-grabOffset)/Math.Max(1,Track.ActualWidth)))*SpanSeconds;
            if(grip==1||grip==2)t=Math.Max(0,Math.Min(source.Duration,Magnet(t,true)));
            if(fps>0)t=Math.Min(source.Duration,Math.Round(t*fps)/fps);
            if(grip==1){
                (left,right)=MoveStart(t,dragEnd,dragLength,source.Duration);
                t=left;
            }
            if(grip==2) t=right=Math.Min(source.Duration,Math.Max(t,left+.5));
            if(grip!=3)Bounds();
            Seek(t);
        }
        double dragEnd,dragLength,dragHead;
        internal static (double Start,double End) MoveStart(double t,double end,double length,double duration)
        {
            double a=Math.Max(0,Math.Min(t,duration-.5));
            return (a,a>end-.5?Math.Min(duration,a+Math.Max(.5,length)):end);
        }
        void RangeMessage(string? message=null){
            RangeHint.Text=message??"";
            RangeHint.Visibility=message==null?Visibility.Collapsed:Visibility.Visible;
        }
        private void MarkIn(object sender,RoutedEventArgs e){
            if(source.Duration<=0)return;
            (left,right)=MoveStart(cursor,right,right-left,source.Duration);
            Bounds();RangeMessage();CenterOn(left);
        }
        private void MarkOut(object sender,RoutedEventArgs e){
            if(source.Duration<=0)return;
            if(cursor<left+.5){RangeMessage("终点至少要比起点晚 0.5 秒。");return;}
            right=Math.Min(cursor,source.Duration);Bounds();RangeMessage();CenterOn(right);
        }
        internal static bool Seconds(string value,out double seconds){
            var s=value.Trim().Replace('：',':');
            if(!s.Contains(":"))
                return double.TryParse(s.Replace(',','.'),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out seconds)
                    && seconds>=0 && !double.IsInfinity(seconds);
            seconds=0;
            var parts=s.Split(':');
            if(parts.Length!=2 && parts.Length!=3)return false;
            for(int k=0;k<parts.Length;k++){
                var format=k==parts.Length-1?NumberStyles.AllowDecimalPoint:NumberStyles.None;
                if(!double.TryParse(parts[k].Replace(',','.'),format,CultureInfo.InvariantCulture,out var n)||
                    !(n>=0) || (k>0 && n>=60))return false;
                seconds=seconds*60+n;
                if(double.IsInfinity(seconds))return false;
            }
            return true;
        }
        void BoundKey(object sender,KeyEventArgs e){
            if(e.Key==Key.Enter){ApplyTime((TextBox)sender);e.Handled=true;}
            else if(e.Key==Key.Escape){Bounds();RangeMessage();e.Handled=true;}
        }
        void CommitBound(object sender,KeyboardFocusChangedEventArgs e){
            var box=(TextBox)sender;
            if(box.Text!=(box==StartSec?left:right).ToString("0.######"))ApplyTime(box);
        }
        private void ApplyTime(TextBox box)
        {
            if(updatingBounds || source.Duration<=0 || exporting)return;
            bool start=box==StartSec;
            if(!Seconds(box.Text,out double value) || !(value<=source.Duration+.000001)){
                Bounds();RangeMessage("请输入视频范围内的秒数、分:秒或时:分:秒，例如 75 或 01:15。");return;
            }
            if(start){
                (left,right)=MoveStart(value,right,right-left,source.Duration);
            }else{
                if(value<left+.5-.000001){Bounds();RangeMessage("终点至少要比起点晚 0.5 秒。");return;}
                right=Math.Min(value,source.Duration);
            }
            Bounds();RangeMessage();var t=start?left:right;Seek(t);CenterOn(t);
        }
        private bool ValidRange()
        {
            if (source.Duration<=0 || !Seconds(StartSec.Text,out var a) || !Seconds(EndSec.Text,out var b) ||
                !(a>=0 && b-a>=.5-.000001 && b<=source.Duration+.000001))return false;
            left=a;right=Math.Min(b,source.Duration);UpdateSelection();DrawTrack();return true;
        }
        private void UpdateSelection()
        {
            if (Segments.SelectedItem is Segment item && (item.Start!=left || item.End!=right))
            {
                item.Start=left;item.End=right;
                if(grip==0 && editSession!=null)item.UpdateImage(source.Path,editSession.Token);
            }
        }
        private void AddClip(object sender,RoutedEventArgs e)
        {
            if(!ValidRange()) { ClipHint.Text="请检查起止秒数，片段至少 0.5 秒"; return; }
            if (!Segments.Items.Cast<Segment>().Any(s=>s.Start==left && s.End==right))
                {
                var added=new Segment {Start=left,End=right};
                Segments.Items.Add(added);
                if(editSession!=null)added.UpdateImage(source.Path,editSession.Token);
            }
            Segments.SelectedIndex=-1;
            UpdateOutput();
            ClipHint.Text=$"已加入 {Segments.Items.Count} 段 · 选择已有片段可修改";
        }
        private void RemoveClip(object sender,RoutedEventArgs e)
        {
            if(exporting||projectBusy||Segments.SelectedIndex<0)return;
            Checkpoint();
            Segments.Items.RemoveAt(Segments.SelectedIndex);
            UpdateOutput();Checkpoint();
        }
        private void ChooseSegment(object sender,SelectionChangedEventArgs e)
        {
            if (Segments.SelectedItem is Segment seg) { left=seg.Start; right=seg.End; Bounds(); Seek(left);CenterOn(left); }
            UpdateSequenceControls();
        }
    }
}
