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
                finally { old?.Dispose(); engine?.Dispose(); RemoveSnapshot(input); }
            });
        }
        private void CloseClip()
        {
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
                if(!keep){FinishProject();ClearMoments();ClearComments();removedChat.Clear();}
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
        private void Seek(double t)
        {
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
        sealed class Moment : System.ComponentModel.INotifyPropertyChanged
        {
            public int Second,Count,Reactions;
            public bool Manual;
            public string? ModelText;
            string evidence="";
            public string Evidence {get=>evidence;set{if(value==evidence)return;evidence=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Evidence)));}}
            public double Score;
            public string Topic="弹幕激增";
            string summary="等待语音分析";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public string Summary {get=>summary;set{if(value==summary)return;summary=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Summary)));}}
            public string Caption=>ToString();
            public List<string> Samples=new List<string>();
            public override string ToString()=>Stamp(Second)+(Manual?"   ★ 我的标记":$"   {Topic}" + (Count>0?$" · {Count} 条":""));
        }
        readonly List<Moment> moments=new List<Moment>();
        int heatVersion;
        void ClearMoments(){
            ClearFindings();
            StopLiveHeat();StopSpeech();speechThrough=0;speech.Clear();speakers.Clear();SpeechStatus.Text="";frameHold=false;
            heatVersion++;ScanButton.IsEnabled=true;
            moments.Clear();PeakList.Items.Clear();Heat.Children.Clear();
            PeakPanel.Visibility=Visibility.Collapsed;
            HeatHint.Text="开启后本地分析语音和弹幕，选择标签不会改变播放位置。";
        }
        static List<Moment> FindMoments(IEnumerable<string> rows,double duration,CancellationToken token){
            var tags=new System.Text.RegularExpressions.Regex(@"\{[^}]*\}");
            var bins=new Dictionary<int,Moment>();
            var reaction=new System.Text.RegularExpressions.Regex("哈{2,}|好好笑|太好笑|绷不住|生日快乐|生日快樂|恭喜|卧槽|我靠|笑死|救命|绝了|名场面|切片|高能|好听|泪目|好帅|好可爱|[！!？?]{2,}|6{3,}|草草|🤣|😂");
            foreach(var line in rows){
                token.ThrowIfCancellationRequested();
                if(!line.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
                var f=line.Split(new[]{','},10);
                if(f.Length!=10||!TimeSpan.TryParse(f[1],CultureInfo.InvariantCulture,out var t)||t.TotalSeconds<0||t.TotalSeconds>=duration)continue;
                int k=(int)t.TotalSeconds/5;
                if(!bins.TryGetValue(k,out var b))bins[k]=b=new Moment{Second=k*5};
                b.Count++;
                string message=tags.Replace(f[9],"").Replace(@"\N"," ").Trim();
                if(reaction.IsMatch(message))b.Reactions++;
                if(message.Length>0&&message.Length<=80&&b.Samples.Count<160)b.Samples.Add(message);
            }
            // Compare 10 seconds against the surrounding two minutes, leaving a buffer for lingering reactions.
            var ranked=new List<Moment>();
            foreach(var pair in bins){
                int k=pair.Key;
                bins.TryGetValue(k+1,out var next);
                int n=pair.Value.Count+(next?.Count??0),r=pair.Value.Reactions+(next?.Reactions??0);
                double total=0,reactions=0,samples=0;
                for(int j=k-13;j<=k+14;j++){
                    if(j<0||j*5>=duration||(j>=k-1&&j<=k+2))continue;
                    samples++;if(bins.TryGetValue(j,out var neighbor)){total+=neighbor.Count;reactions+=neighbor.Reactions;}
                }
                double expected=2*total/Math.Max(1,samples);
                double reactionSurge=Math.Max(0,r-2*reactions/Math.Max(1,samples));
                double score=(n-expected+1.6*reactionSurge)/Math.Sqrt(expected+2);
                if(n<4||score<3.8)continue;
                var samplesText=pair.Value.Samples.Concat(next?.Samples??Enumerable.Empty<string>()).ToArray();
                if(r==0 && samplesText.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count()<2)continue;
                var topics=new[]{("笑场","哈哈|笑死|太好笑|好好笑|绷不住|🤣|😂"),("歌舞","好听|唱歌|跳舞|舞蹈|开口跪"),("感动","泪目|哭了|感动|呜呜"),("惊喜","好帅|可爱|厉害|绝了|好美"),("高能","名场面|卧槽|我靠|救命|高能|切片|[？?]{2,}")};
                var best=topics.Select(x=>(Name:x.Item1,Hits:samplesText.Count(y=>System.Text.RegularExpressions.Regex.IsMatch(y,x.Item2)))).OrderByDescending(x=>x.Hits).First();
                var snapshot=new Moment{Second=k*5,Count=n,Reactions=r,Score=score,Topic=best.Hits>=2?best.Name:"热议"};
                snapshot.Samples.AddRange(samplesText.Distinct().Take(10));
                ranked.Add(snapshot);
            }
            var result=new List<Moment>();
            foreach(var m in ranked.OrderByDescending(x=>x.Score)){
                if(result.All(x=>Math.Abs(x.Second-m.Second)>=45))result.Add(m);
            }
            return result;
        }
        kirakira.Core.IRoom? heatRoom;
        DateTime heatOrigin,heatDue;
        bool heatBusy;
        readonly Queue<(double time,string row)> heatBuffer=new Queue<(double,string)>();
        void StopLiveHeat(){
            if(heatRoom!=null)heatRoom.DanmakuReceived-=HeatMessage;
            lock(heatBuffer){heatRoom=null;heatBuffer.Clear();}
            heatBusy=false;ScanButton.Content="精华标签";
        }
        void HeatMessage(object? sender,kirakira.Core.RoomDanmakuEventArgs e){
            lock(heatBuffer){
                if(heatRoom==null||sender!=heatRoom||string.IsNullOrWhiteSpace(e.Text))return;
                var t=DateTime.UtcNow-heatOrigin;
                heatBuffer.Enqueue((t.TotalSeconds,$@"Dialogue: 0,{t:h\:mm\:ss\.ff},,,,,,,,{e.Text}"));
                while(heatBuffer.Count>0&&heatBuffer.Peek().time<t.TotalSeconds-160)heatBuffer.Dequeue();
            }
        }
        async void UpdateLiveHeat(){
            if(heatRoom==null||heatBusy||editSession==null||DateTime.UtcNow<heatDue)return;
            heatDue=DateTime.UtcNow.AddSeconds(5);
            bool ended=!heatRoom.Streaming;
            int version=heatVersion;var token=editSession.Token;var duration=source.Duration;
            string[] rows;lock(heatBuffer)rows=heatBuffer.Select(x=>x.row).ToArray();
            heatBusy=true;
            try{
                var found=await Task.Run(()=>FindMoments(rows,duration,token),token);
                if(version!=heatVersion||token.IsCancellationRequested)return;
                foreach(var item in found.Where(x=>x.Second>=duration-75)){
                    if(moments.Any(x=>!x.Manual&&Math.Abs(x.Second-item.Second)<45))continue;
                    moments.Add(item);Describe(item);PeakList.Items.Add(item);
                    PeakPanel.Visibility=Visibility.Visible;PaintHeat();
                }
                HeatHint.Text=(ended?"直播已结束":"实时更新中")+" · "+moments.Count+" 个标签，仅手动试听";
                if(ended){StopLiveHeat();if(speechJob!=null)ScanButton.Content="停止分析";}
            }catch(OperationCanceledException){}
            catch(Exception ex){if(version==heatVersion)HeatHint.Text=ex.Message;}
            finally{if(version==heatVersion)heatBusy=false;}
        }
        async void ScanHighlights(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0||previewPlayer==null){HeatHint.Text="请先打开一场录播或回放。";return;}
            if(speechJob!=null||heatRoom!=null){heatVersion++;StopLiveHeat();StopSpeech();SpeechStatus.Text="";HeatHint.Text="已停止更新，已有标签保留。";return;}
            var ct=editSession.Token;var input=source;var folder=EditFolder;
            if(!editingLocal&&_selectedRoom!=null&&_selectedRoom.Streaming){
                heatRoom=_selectedRoom;heatOrigin=DateTime.UtcNow.AddSeconds(-input.Duration);
                heatRoom.DanmakuReceived+=HeatMessage;ScanButton.Content="停止更新";
            }
            int version=++heatVersion;
            ScanButton.Content="停止分析";HeatHint.Text="正在比较各时段的弹幕密度和观众反应…";
            try{
                bool live=heatRoom!=null;
                ClipMessage[]? snapshot=null;
                if(chatReady)lock(liveMessages)snapshot=liveMessages.ToArray();
                var found=await Task.Run(()=>{
                    var raw=snapshot??TimelineClip.RecordedChat(input.Path,ct).ToArray();
                    var rows=raw.Length>0?raw.Select(m=>$@"Dialogue: 0,{TimeSpan.FromSeconds(m.Time):h\:mm\:ss\.ff},,,,,,,,{m.Text}"):
                        File.ReadLines(TimelineClip.LoadComments(input.Path,folder,ct));
                    return FindMoments(rows,input.Duration,ct);
                },ct);
                if(ct.IsCancellationRequested||version!=heatVersion)return;
                if(live){
                    foreach(var old in moments.Where(x=>!x.Manual))
                        if(found.All(x=>Math.Abs(x.Second-old.Second)>=45))found.Add(old);
                }
                moments.RemoveAll(x=>!x.Manual);
                moments.AddRange(found);RefreshMoments();
                HeatHint.Text=live?"正在分析直播 · 选择标签不跳转":found.Count==0?(input.Dvr?"正在分析缓存语音。":"未发现明显弹幕峰值，继续分析语音。"):
                    $"{found.Count} 个候选 · 每 10 秒统计一次，试听会回看前文，加入后可微调。";
            }catch(Exception ex){if(version==heatVersion)HeatHint.Text=heatRoom!=null?"已开启实时标签 · 从当前弹幕开始分析":ex is FileNotFoundException?"未找到同场弹幕，使用语音分析。":ex.Message;}
            finally{if(version==heatVersion){
                    speechJob=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _=DescribeRecording(speechJob.Token);
                }}
        }
        readonly Dictionary<int,string> speakers=new Dictionary<int,string>();
        int speechThrough;
        CancellationTokenSource? speechJob;
        readonly SortedDictionary<int,string> speech=new SortedDictionary<int,string>();
        void StopSpeech(){
            speechJob?.Cancel();speechJob?.Dispose();speechJob=null;ScanButton.Content="精华标签";
        }
        KeyValuePair<int,string>[] ContextFor(int second){
            var result=new List<KeyValuePair<int,string>>();
            for(int t=Math.Max(0,second-55);t<=second+35;t++)
                if(speech.TryGetValue(t,out var value))result.Add(new KeyValuePair<int,string>(t,value));
            return result.ToArray();
        }
        void Describe(Moment m){
            var lines=ContextFor(m.Second);
            if(lines.Length==0){
                m.Summary=speechJob!=null&&speechThrough<m.Second+10?"等待语音分析":"语音不清或没有对白 · 待核对";
                return;
            }
            var excerpt=StoryDigest.Extract(lines,m.Second);
            if(string.IsNullOrEmpty(excerpt)){m.Summary="语音不清 · 待核对";return;}
            var named=lines.Where(x=>speakers.ContainsKey(x.Key)&&Math.Abs(x.Key-m.Second)<=12).ToArray();
            m.Evidence=named.Length>0?string.Join(" · ",named.Select(x=>speakers[x.Key]+"："+x.Value)):excerpt;
            if(m.ModelText==null)m.Summary=named.Length>0?"语音摘录 · "+string.Join(" · ",named.OrderBy(x=>Math.Abs(x.Key-m.Second)).Take(3).OrderBy(x=>x.Key).Select(x=>speakers[x.Key]+"："+x.Value)):StoryDigest.Fallback(lines,m.Second,excerpt);
        }
        async Task ImproveMoments(int start,int end,bool final,CancellationToken token,Moment? selected=null){
            if(!StoryDigest.Ready)return;
            var pending=selected!=null?new[]{selected}:moments.Where(m=>m.ModelText==null&&m.Second>=start-36&&m.Second<=(final?end:end-35))
                .OrderByDescending(m=>m.Second).ToArray();
            async Task Summarize(Moment m){
                token.ThrowIfCancellationRequested();
                var lines=ContextFor(m.Second);
                var labels=lines.Where(x=>speakers.ContainsKey(x.Key)).ToDictionary(x=>x.Key,x=>speakers[x.Key]);
                var text=await StoryDigest.Generate(lines,m.Second,token,labels);
                token.ThrowIfCancellationRequested();
                if(text!=null){m.ModelText=text;m.Summary="本地摘要 · "+text;}
            }
            foreach(var moment in pending)await Summarize(moment);
        }
        static (Dictionary<int,string> lines,Dictionary<int,string> names) SpeechChunk(string path,int start,int end,CancellationToken token,bool quick=false,bool detailed=false){
            string raw=new SongCut{Start=start,End=end}.RecognizeVocal(path,token,"auto",detailed,quick);
            var spans=new List<double[]>();
            var lines=new Dictionary<int,string>();
            foreach(System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(raw.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d+) --> (\d\d:\d\d:\d\d,\d+)\n([^\n]+)")){
                double a=TimeSpan.Parse(match.Groups[1].Value.Replace(',','.'),CultureInfo.InvariantCulture).TotalSeconds;
                double b=TimeSpan.Parse(match.Groups[2].Value.Replace(',','.'),CultureInfo.InvariantCulture).TotalSeconds;
                spans.Add(new[]{a,b});
                int t=start+(int)a;
                string line=match.Groups[3].Value.Trim();
                if(t<end&&line.Length>1&&!System.Text.RegularExpressions.Regex.IsMatch(line,"字幕|订阅|訂閱|点赞关注|點贊關注|Amara.org"))lines[t]=line;
            }
            return (lines,SongCut.Speakers(path,start,end-start,spans,token));
        }
        async void RefineSpeech(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)||editSession==null||source.Duration<=0)return;
            var token=editSession.Token;
            int version=heatVersion;
            var input=source;
            var server=_playbackServer;
            int start=Math.Max(0,m.Second-17),end=Math.Min((int)input.Duration,m.Second+15);
            if(end-start<3)return;
            RefineButton.IsEnabled=false;
            HeatHint.Text="正在用大模型复听 "+Stamp(m.Second);
            try{
                var result=await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{return SpeechChunk(clip.Path,start,end,token,false,true);}
                    finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },token);
                if(version!=heatVersion||token.IsCancellationRequested||!moments.Contains(m))return;
                if(result.lines.Count==0){HeatHint.Text="未听清，保留原结果";return;}
                for(int t=start;t<end;t++){speech.Remove(t);speakers.Remove(t);}
                foreach(var line in result.lines)speech[line.Key]=line.Value;
                foreach(var name in result.names)speakers[name.Key]=name.Value;
                m.ModelText=null;Describe(m);
                await ImproveMoments(start,end,true,token,m);
                if(version==heatVersion)HeatHint.Text="已复听 "+Stamp(m.Second);
            }catch(Exception ex){if(version==heatVersion)HeatHint.Text="复听未完成 · "+ex.Message;}
            finally{RefineButton.IsEnabled=true;}
        }
        async Task DescribeRecording(CancellationToken token){
            var server=_playbackServer;
            int history=0,limit=(int)Math.Ceiling(source.Duration),tail=limit;
            bool live=heatRoom!=null;
            if(live){limit=Math.Max(0,tail-28);tail=limit;}
            int failures=0;
            try{
                while(!token.IsCancellationRequested){
                    bool running=live&&_selectedRoom?.Streaming==true;
                    int duration=(int)(running?Math.Floor(source.Duration):Math.Ceiling(source.Duration));
                    if(live&&!running&&server!=null){
                        if(source.Dvr)await RefreshDvrLength(revision);
                        token.ThrowIfCancellationRequested();
                        duration=(int)Math.Ceiling(Math.Max(source.Duration,_selectedRoom?.Stats?.FileMaxTimestamp.TotalSeconds??0));
                    }
                    if(running&&duration-tail<24&&history>=limit){await Task.Delay(2000,token);continue;}
                    bool recent=live&&(duration-tail>=24||(!running&&duration>tail));
                    if(!recent&&history>=limit)break;
                    int start=recent?tail:history;
                    int end=recent?Math.Min(duration,tail+28):Math.Min(limit,history+(history==0?18:36));
                    if(end<=start)break;
                    var input=source;
                    SpeechStatus.Text=(recent?"正在跟进直播 ":"正在分析录播 ")+Stamp(start)+" / "+Stamp(duration);
                    try{
                        var lines=await Task.Run(()=>{
                            var clip=input.Dvr&&server!=null?server.EditorSource():input;
                            try{return SpeechChunk(clip.Path,Math.Max(0,start-2),end,token,true);}
                            finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                        },token);
                        token.ThrowIfCancellationRequested();
                        foreach(var line in lines.lines){
                            speech[line.Key]=line.Value;
                            if(lines.names.TryGetValue(line.Key,out var who))speakers[line.Key]=who;
                            else speakers.Remove(line.Key);
                        }
                        if(!recent)speechThrough=end;
                        foreach(var t in lines.lines.Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x.Value,"讲个故事|讲故事|故事|小时候|小時候|有一次|那时候|没想到|沒想到|我跟你说|我跟你說|好好笑|笑死|太好笑|吓死|嚇死|我宣布|第一次|居然|给大家唱|給大家唱"))){
                            if(moments.All(x=>Math.Abs(x.Second-t.Key)>=45))moments.Add(new Moment{Second=t.Key,Topic="语音亮点"});
                        }
                        // Only labels whose [-55,+35] context overlaps this chunk can change.
                        RefreshMoments(start-2,end);
                        await ImproveMoments(start,end,false,token);
                    }catch(Exception ex)when(!token.IsCancellationRequested){
                        logger.Debug(ex,"语音摘要失败");failures++;
                        if(failures>=3&&speech.Count==0)throw;
                    }
                    if(recent)tail=end;else history=end;
                    if(live)SpeechStatus.Text="已跟进至 "+Stamp(tail)+" · 历史已读 "+Stamp(history);
                }
                token.ThrowIfCancellationRequested();
                await ImproveMoments(Math.Max(0,Math.Max(tail,limit)-1),Math.Max(tail,limit),true,token);
                if(editingLocal&&songEdit==null&&!source.Dvr){
                    var path=source.Path;var words=speech.ToArray();
                    await Task.Run(()=>IndexTranscript(path,words),token);
                    token.ThrowIfCancellationRequested();
                }
                speechThrough=int.MaxValue;RefreshMoments();
                SpeechStatus.Text=$"语音分析完成 · {moments.Count} 个标签 · {moments.Count(x=>x.ModelText!=null)} 条模型摘要"+(StoryDigest.Ready?"":" · 本地摘录模式")+(failures>0?$" · {failures} 段失败":"");
            }catch(Exception ex){if(!token.IsCancellationRequested)SpeechStatus.Text="语音分析失败 · "+ex.Message;}
            finally{if(!token.IsCancellationRequested){StopSpeech();if(heatRoom!=null)ScanButton.Content="停止更新";}}
        }
        void BookmarkMoment(object sender,RoutedEventArgs e){
            if(previewPlayer==null||source.Duration<=0)return;
            AddManual((int)cursor);
            HeatHint.Text="已标记 "+Stamp(cursor)+" · 加入选段后可导出。";
        }
        void AddManual(int sec){
            Checkpoint();
            var marker=moments.FirstOrDefault(m=>m.Manual&&m.Second==sec);
            if(marker==null){marker=new Moment{Manual=true,Second=sec};moments.Add(marker);}
            RefreshMoments();PeakList.SelectedItem=marker;PeakList.ScrollIntoView(marker);Checkpoint();
        }
        void RefreshMoments(int? changedFrom=null,int changedTo=0){
            var ordered=moments.OrderBy(x=>x.Second).ToArray();
            foreach(var m in ordered)
                if(!changedFrom.HasValue||m.Second+35>=changedFrom.Value&&m.Second-55<changedTo)Describe(m);
            bool changed=!PeakList.Items.Cast<Moment>().SequenceEqual(ordered);
            if(changed){
                var selected=PeakList.SelectedItem;
                PeakList.Items.Clear();
                foreach(var m in ordered)PeakList.Items.Add(m);
                if(selected!=null && PeakList.Items.Contains(selected))PeakList.SelectedItem=selected;
            }
            PeakPanel.Visibility=moments.Count>0?Visibility.Visible:Visibility.Collapsed;
            if(changed||!changedFrom.HasValue)PaintHeat();
        }
        void PaintHeat(){
            Heat.Children.Clear();
            if(source.Duration<=0)return;
            PaintDensity();
            foreach(var m in moments){
                var mark=new Border{Width=m.Manual?4:3,Height=m.Manual?46:Math.Min(44,8+m.Score*3),
                    Background=m.Manual?System.Windows.Media.Brushes.Gold:System.Windows.Media.Brushes.DeepPink};
                Canvas.SetLeft(mark,(m.Second-Pan.Value)*Track.ActualWidth/SpanSeconds);
                Canvas.SetTop(mark,48-mark.Height);Heat.Children.Add(mark);
            }
        }
        void PrevMoment(object sender,RoutedEventArgs e)=>PeakList.SelectedIndex=PeakList.SelectedIndex<=0?PeakList.Items.Count-1:PeakList.SelectedIndex-1;
        void NextMoment(object sender,RoutedEventArgs e){if(PeakList.Items.Count>0)PeakList.SelectedIndex=(PeakList.SelectedIndex+1)%PeakList.Items.Count;}
        void PreviewMoment(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)||previewPlayer==null)return;
            Seek(MomentStart(m));CenterOn(cursor);
            if(!previewPlayer.IsPlaying)previewPlayer.Play();
        }
        void KeepMoment(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)){HeatHint.Text="请先选中一个候选或标记。";return;}
            Segments.SelectedIndex=-1;
            left=MomentStart(m);right=Math.Floor(Math.Min(source.Duration,m.Second+20)*10)/10;
            Bounds();AddClip(sender,e);
            Segments.SelectedItem=Segments.Items.Cast<Segment>().FirstOrDefault(x=>x.Start==left&&x.End==right);
            HeatHint.Text="选段已保留 · 拖动两端微调，或继续试听下一处。";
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
            if(Segments.SelectedIndex>=0) Segments.Items.RemoveAt(Segments.SelectedIndex);
            UpdateOutput();
        }
        private void ChooseSegment(object sender,SelectionChangedEventArgs e)
        {
            if (Segments.SelectedItem is Segment seg) { left=seg.Start; right=seg.End; Bounds(); Seek(left);CenterOn(left); }
            UpdateSequenceControls();
        }
        sealed class PastCut
        {
            public double Start,End;
            public bool Published;
        }
        static readonly object CutGate=new();
        static string CutLog(string key)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A[a-fA-F0-9]{64}\z"))throw new InvalidDataException();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"clip-receipts","cuts-"+key+".json");
        }
        static List<PastCut> ReadCuts(string file)=>File.Exists(file)?
            Newtonsoft.Json.JsonConvert.DeserializeObject<List<PastCut>>(File.ReadAllText(file))??new():new();
        static bool SimilarCut(double a,double b,double c,double d)
            => b>a && d>c && Math.Min(b,d)-Math.Max(a,c)>=.85*Math.Max(b-a,d-c);
        static void RememberCuts(ClipReceipt receipt,bool published)
        {
            if(string.IsNullOrEmpty(receipt.SourceKey)||receipt.Intervals==null)return;
            try{
                lock(CutGate){
                    var file=CutLog(receipt.SourceKey!);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var history=ReadCuts(file);
                    foreach(var cut in receipt.Intervals){
                        if(cut==null||!(cut.Start>=0 && cut.End>cut.Start)||double.IsInfinity(cut.End))continue;
                        bool sent=published;
                        history.RemoveAll(old=>{
                            if(old==null)return true;
                            if(old.Start!=cut.Start||old.End!=cut.End)return false;
                            sent|=old.Published;return true;
                        });
                        history.Add(new PastCut{Start=cut.Start,End=cut.End,Published=sent});
                    }
                    var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                    File.WriteAllText(tmp,Newtonsoft.Json.JsonConvert.SerializeObject(history.Skip(Math.Max(0,history.Count-1500))));
                    if(File.Exists(file))File.Replace(tmp,file,null);
                    else File.Move(tmp,file);
                }
            }catch(Exception ex){logger.Debug(ex,"保存选段历史失败");}
        }
        static void TrackRanges(ClipReceipt receipt,string file,(double Start,double End)[] cuts){
            receipt.SourceKey=RecognitionCache.Key(RecognitionCache.Version(file));
            receipt.Intervals=cuts.Select(x=>new PastCut{Start=x.Start,End=x.End}).ToArray();
        }
        private sealed class ClipReceipt
        {
            public List<string> Files { get; set; } = new();
            public bool Pending { get; set; }
            public string? Bvid { get; set; }
            public string? SourceKey { get; set; }
            public PastCut[]? Intervals { get; set; }
        }
        private static readonly HashSet<string> Submitting = new(StringComparer.Ordinal);
        private string ReceiptPath(IEnumerable<Segment> ranges)
        {
            var identity=source.Dvr ? $"dvr-{_selectedRoom?.RoomConfig.RoomId}-{editSessionId}" :
                source.Path + "|" + File.GetCreationTimeUtc(source.Path).Ticks;
            if(WithComments.IsChecked==true)identity+=ComposedChat?"|chat-v3:"+Newtonsoft.Json.JsonConvert.SerializeObject(ChatState()):"|danmaku";
            if(ExactFrames.IsChecked==true)identity+="|exact";
            if(Joining)identity+="|join-v1:"+FadeParts.IsChecked;
            var layers=OutputLayers();
            if(layers.Length>0)identity+=Newtonsoft.Json.JsonConvert.SerializeObject(layers.Select(x=>new{x,modified=x.Zoom||x.Processing||x.Book!=null?0:File.GetLastWriteTimeUtc(x.FileName).Ticks}));
            var data=Newtonsoft.Json.JsonConvert.SerializeObject(new {identity,ranges});
            using var hash=System.Security.Cryptography.SHA256.Create();
            var key=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(data))).Replace("-","");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"clip-receipts",key+".json");
        }
        private string editSessionId="";
        private static void Remember(string path,ClipReceipt record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(path,Newtonsoft.Json.JsonConvert.SerializeObject(record));
        }
        private DateTime nextRangeCheck;
        private int exportedCount, exportTotal;
        private bool cancelled;
        private void CancelClipExport(object sender,RoutedEventArgs e)
        {
            cancelled=true;exportCancel?.Cancel();
            CancelExport.IsEnabled=false;
        }
        private void ClipMeter(string phase, double? percent)
        {
            ClipProgress.Visibility=percent.HasValue?Visibility.Visible:Visibility.Collapsed;
            ClipProgress.Value=Math.Max(0,Math.Min(100,percent??0));
            ClipStage.Text=percent.HasValue?$"{phase}   {Math.Floor(ClipProgress.Value)}%":phase;
        }
        private void ResetExport()
        {
            exporting=false;
            RunBehind.IsEnabled=ProjectButton.IsEnabled=BatchTools.IsEnabled=RangeTools.IsEnabled=LayerBar.IsEnabled=Layers.IsHitTestVisible=Sessions.IsEnabled=ClipOptions.IsEnabled=true;
            Export.IsEnabled=PublishClip.IsEnabled=CancelExport.IsEnabled=true;
            CancelExport.Visibility=ClipTransfer.Visibility=Visibility.Collapsed;
            CloseEditor.IsEnabled=true;Buttons();
        }
        private static string FolderPreference => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName, "clip-export-folder.txt");

        internal static string? ReadExportFolder(string preference)
        {
            try {
                if(!File.Exists(preference))return null;
                string path=File.ReadAllText(preference).Trim();
                return Path.IsPathRooted(path) && Directory.Exists(path) ? path : null;
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            catch(ArgumentException){return null;}
        }

        internal static void SaveExportFolder(string preference,string? folder)
        {
            if(string.IsNullOrEmpty(folder)){
                if(File.Exists(preference))File.Delete(preference);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
            File.WriteAllText(preference,folder);
        }

        private void ShowExportFolder(string? folder)
        {
            LocalFolderHint.Text=folder==null?"导出时选择文件夹":"保存到  "+folder;
            LocalFolderHint.ToolTip=folder??"可在选择文件夹时勾选记住位置";
            ForgetExportFolder.Visibility=folder==null?Visibility.Collapsed:Visibility.Visible;
        }
        private void LocalFolderHint_Loaded(object sender,RoutedEventArgs e)
            =>ShowExportFolder(ReadExportFolder(FolderPreference));
        private void ForgetExportFolder_Click(object sender,RoutedEventArgs e)
        {
            try {
                SaveExportFolder(FolderPreference,null);
                ShowExportFolder(null);
                ClipHint.Text="下次导出时将重新选择文件夹";
            }catch(Exception ex){ClipHint.Text="未能取消记住文件夹："+ex.Message;}
        }

        private string? ChooseExportFolder(out bool remember)
        {
            remember=false;
            using var picker=new CommonOpenFileDialog {
                Title="选择切片导出文件夹", IsFolderPicker=true, Multiselect=false,
                EnsurePathExists=true, RestoreDirectory=true
            };
            var keep=new CommonFileDialogCheckBox("下次仍导出至此文件夹",false);
            picker.Controls.Add(keep);
            if(picker.ShowDialog(Window.GetWindow(this))!=CommonFileDialogResult.Ok)return null;
            remember=keep.IsChecked;
            if(!Directory.Exists(picker.FileName))throw new DirectoryNotFoundException("所选文件夹不可用，请重新选择");
            return picker.FileName;
        }

        private async void ExportClips(object sender,RoutedEventArgs e)
        {
            var server=_playbackServer;
            if(editSession==null || exporting || source.Duration<=0 || projectBusy)return;
            if(CameraBusy){ClipHint.Text="请等待镜头跟踪完成或取消跟踪。";return;}
            if(captionJob!=null){ClipHint.Text="请先等待识别完成或取消识别。";return;}
            if(!CommitOpenCue())return;
            StopAudioSample();
            if(LayerList.Items.Cast<ClipLayer>().Any(x=>!x.Zoom&&!x.Mask&&x.Book==null&&!File.Exists(x.FileName))){
                ClipHint.Text="有图层的原文件丢失，请重新导入或移除后再导出。";return;
            }
            bool withDm=WithComments.IsChecked==true;
            if(withDm && (loadingComments || (!chatReady || (!LiveComments && !File.Exists(commentFile))))){
                ClipHint.Text=loadingComments?"正在加载弹幕，请稍候":"没有匹配的弹幕，请重试或关闭弹幕";return;
            }
            if (Segments.SelectedIndex>=0 && !ValidRange()) {ClipHint.Text="请检查选中片段起止时间";return;}
            var ranges=Segments.Items.Cast<Segment>().Select(x=>new Segment{Start=x.Start,End=x.End}).ToList();
            if (ranges.Count==0)
            {
                if (!ValidRange()) { ClipHint.Text="请检查起止时间"; return; }
                ranges.Add(new Segment{Start=left,End=right});
            }
            bool join=Joining,fade=join&&FadeParts.IsChecked==true;
            var cuts=ranges.Select(r=>(r.Start,r.End)).ToArray();
            var outputs=join?new List<Segment>{new Segment{Start=0,End=ranges.Sum(r=>r.End-r.Start)}}:ranges;
            bool publish=sender==PublishClip;
            if(publish && songEdit!=null){
                if(string.IsNullOrWhiteSpace(songEdit.Track)||string.IsNullOrWhiteSpace(songEdit.Cast)||
                    !(songEdit.Kind=="翻唱"||songEdit.Kind=="翻跳"||songEdit.Kind=="唱跳")){
                    ClipHint.Text="请返回歌舞页，核对曲名、表演者和类型后再投稿。";return;
                }
                if(songEdit.NeedsLyrics && !LayerList.Items.Cast<ClipLayer>().Any(l=>l.Caption&&l.Book==null&&
                    ranges.All(r=>l.Start<r.End&&(l.End<=0||l.End>r.Start)))){
                    ClipHint.Text="缺少歌舞歌词轨，请返回歌舞页核对分唱字幕或确认原画歌词。";return;
                }
            }
            bool template=publish&&UseClipPlan.IsChecked==true;
            if(publish && SendMode.IsChecked!=true)return;
            var title=ClipTitle.Text.Trim();
            if(!publish && title.Length==0)title="时间轴切片";
            if (title.Length==0) { ShowIssue(ClipTitle,"请填写视频标题"); return; }
            string? room=selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString();
            string origin=string.IsNullOrWhiteSpace(room)?ClipSource.Text.Trim():"https://live.bilibili.com/"+room;
            if(publish&&origin.Length==0){ClipOrigin.Visibility=Visibility.Visible;ShowIssue(ClipSource,"请填写转载来源");return;}
            var options=new UploadOverrides { CoverPath=template?null:cover,Title=title, Desc=ClipDescription.Text, Tags=ClipTags.Text,
                Source=origin };
            var account=publish?UserSessionStore.Load():null;
            var cookie=account?.Cookie;
            if(publish && !CheckPost(account,options,template,ranges))return;
            DateTime? postAt=null;
            if(publish&&SchedulePost.IsChecked==true){
                if(!ClipDelivery.ParseTime(PostTime.Text,DateTime.Now,out var at)){
                    ShowIssue(PostTime,"请填写未来的本机时间，例如 "+DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm"));return;
                }
                postAt=at;
            }
            string receiptPath;
            ClipReceipt receipt;
            try
            {
                receiptPath=ReceiptPath(ranges);
                receipt=publish && File.Exists(receiptPath)
                    ? Newtonsoft.Json.JsonConvert.DeserializeObject<ClipReceipt>(File.ReadAllText(receiptPath)) ?? throw new InvalidDataException()
                    : new ClipReceipt();
                if (publish && !string.IsNullOrWhiteSpace(receipt.Bvid)) { ClipHint.Text="这组选段已投稿："+receipt.Bvid; return; }
                if(publish && receipt.Pending && RetryPost.IsChecked!=true){
                    RetryPost.Visibility=Visibility.Visible;
                    ClipHint.Text="上次结果未知，请核对创作中心后再确认";return;
                }
                if (receipt.Files==null || receipt.Files.Count>outputs.Count || receipt.Files.Any(f=>!File.Exists(f))) receipt.Files=new List<string>();
            }
            catch(Exception ex) { ClipHint.Text="无法核对投稿记录："+ex.Message;return; }
            if(Submitting.Contains(receiptPath)){ClipHint.Text="这组选段正在处理或等待定时上传，请查看任务中心。";return;}
            if(publish && File.Exists(PostFile(receiptPath))){
                ClipHint.Text="同一组选段有待恢复的定时记录，请到任务中心核对或移除。";return;
            }
            if(!source.Dvr){
                try{
                    TrackRanges(receipt,source.Path,cuts);
                    List<PastCut> past;
                    lock(CutGate)past=ReadCuts(CutLog(receipt.SourceKey!));
                    var repeated=cuts.Where(c=>past.Any(p=>p!=null&&(!publish||p.Published)&&SimilarCut(c.Start,c.End,p.Start,p.End))).ToArray();
                    if(repeated.Length>0){
                        var before=editSession;var rev=revision;
                        var action=publish?"投稿":"导出";
                        var msg=$"有 {repeated.Length} 段与以前{action}的内容重合至少 85%。\n"+
                            string.Join("\n",repeated.Take(5).Select(x=>Stamp(x.Start)+" – "+Stamp(x.End)));
                        if(!EditorDialog("可能重复"+action,new TextBlock{Text=msg,TextWrapping=TextWrapping.Wrap},"仍然"+action)
                            ||before!=editSession||rev!=revision)return;
                    }
                }catch(Exception ex){
                    logger.Debug(ex,"无法比较历史选段");
                    if(!EditorDialog("无法比较历史选段",new TextBlock{Text="未能读取本地选段历史，请自行核对重复内容。"},"继续"))return;
                }
            }
            if(publish){
                var before=editSession;var rev=revision;
                if(!ConfirmPost(account!,options,template,ranges,receipt.Files.Count) || before!=editSession || rev!=revision)return;
                if(UserSessionStore.Load()?.Cookie!=cookie){ClipHint.Text="登录账号已变更，请重新核对。";return;}
            }
            string? destination=null;
            bool picked=false,remember=false;
            if(!publish){
                try{
                    destination=ReadExportFolder(FolderPreference);
                    ShowExportFolder(destination);
                    if(destination==null){
                        var session=editSession;
                        destination=ChooseExportFolder(out remember);
                        if(destination==null || editSession!=session || session.IsCancellationRequested)return;
                        picked=true;
                    }
                }catch(Exception ex){ClipHint.Text="无法选择导出文件夹："+ex.Message;return;}
            }
            var targetFolder=destination??(editingLocal?Path.Combine(Path.GetDirectoryName(source.Path)!,"时间轴切片"):
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),kirakiraVersion.ProfileName,"Clips"));
            try{
                if(receipt.Files.Count<outputs.Count){
                    string warning=ClipDelivery.SpaceWarning(targetFolder,outputs.Skip(receipt.Files.Count).Sum(x=>x.End-x.Start),join,Portrait.IsChecked==true);
                    if(warning.Length>0&&!EditorDialog("磁盘空间提醒",new TextBlock{Text=warning,TextWrapping=TextWrapping.Wrap},"继续导出"))return;
                }
            }catch(Exception ex){ClipHint.Text="检查输出目录失败，"+ex.Message;return;}
            if(!publish&&RunBehind.IsChecked==true){
                try{
                    if(picked){SaveExportFolder(FolderPreference,remember?destination:null);ShowExportFolder(remember?destination:null);}
                    QueueRender(destination!,title,receiptPath,cuts,join,fade,withDm);
                }catch(Exception ex){ClipHint.Text=ex.Message;}
                return;
            }
            var reviewFolder=CoverPlan.Scratch();
            bool handedOff=false;
            using var scope=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            var ct=scope.Token;
            if (!Submitting.Add(receiptPath)) { ClipHint.Text="选段正在处理";return; }
            exportCancel=scope;
            var layers=OutputLayers();
            RunBehind.IsEnabled=ProjectButton.IsEnabled=BatchTools.IsEnabled=RangeTools.IsEnabled=LayerBar.IsEnabled=Layers.IsHitTestVisible=Sessions.IsEnabled=ClipOptions.IsEnabled=false;
            RetryPost.IsChecked=false;
            var files=publish ? receipt.Files : new List<string>();
            exporting=true;Buttons();
            ClipMeter("正在准备导出",0);
            cancelled=false;
            exportedCount=files.Count;
            exportTotal=outputs.Count;
            Export.IsEnabled=PublishClip.IsEnabled=CloseEditor.IsEnabled=false;
            CancelExport.Visibility=ClipTransfer.Visibility=Visibility.Visible;
            try
            {
                if (publish)
                {
                    for(int k=0;k<files.Count;k++)
                    {
                        var existing=files[k];
                        var duration=await Task.Run(()=>MediaProbe.Probe(existing)?.DurationSec ?? 0,ct);
                        if(duration<.4 || Math.Abs(duration-(outputs[k].End-outputs[k].Start))>.5)
                        { files.RemoveRange(k,files.Count-k);break; }
                    }
                    exportedCount=files.Count;
                }
                foreach(var seg in outputs.Skip(files.Count))
                {
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                    ClipHint.Text=$"正在导出 {files.Count+1}/{exportTotal}  ·  {seg}";
                    var input=source;
                    if(source.Dvr){
                        input=server!.EditorSource();
                        if(!input.Dvr)throw new InvalidOperationException("直播来源已切换，请更新范围");
                    }
                    try{
                        var folder=targetFolder;
                        IEnumerable<string>? rows=null;
                        if(withDm){
                            ClipHint.Text=$"截取弹幕并压制 · {files.Count+1}/{exportTotal}";
                            rows=ComposedChat?DvrRows():File.ReadLines(commentFile!);
                        }
                        int index=exportedCount;
                        string stage=(join?$"正在拼接 {cuts.Length} 段":layers.Length>0?"正在合成画面":withDm?"正在导出 · 弹幕压制":ExactFrames.IsChecked==true?"正在导出 · 精确压制":"正在导出")+$"  {index+1}/{exportTotal}";
                        ClipMeter(stage,100d*index/exportTotal);
                        var progress=new Progress<double>(fraction=>{
                            if(exportCancel!=scope || ct.IsCancellationRequested || index!=exportedCount)return;
                            ClipMeter(stage,Math.Max(ClipProgress.Value,(index+Math.Min(.999,fraction))*100/exportTotal));
                        });
                        var exact=ExactFrames.IsChecked==true;
                        var file=await Task.Run(()=>join
                            ? TimelineClip.ExportSequence(input.Path,folder,title,cuts,rows,ct,progress,layers,fade)
                            : TimelineClip.ExportLayers(input.Path,folder,title,seg.Start,seg.End,rows,ct,progress,exact,layers),ct);
                        ct.ThrowIfCancellationRequested();
                        files.Add(file);
                    }finally{if(input.Dvr)RemoveSnapshot(input);}
                    if(publish){receipt.Files=files;Remember(receiptPath,receipt);}
                    exportedCount++;
                    ClipMeter($"已导出  {exportedCount}/{exportTotal}",100d*exportedCount/exportTotal);
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                }
                RememberCuts(receipt,false);
                if (!publish) {
                    ClipHint.Text=$"已保存 {files.Count} 段\n{files.Last()}";
                    if(picked){
                        try{
                            SaveExportFolder(FolderPreference,remember?destination:null);
                            ShowExportFolder(remember?destination:null);
                            ClipHint.Text+=remember?"\n下次仍导出至此文件夹":"\n下次导出时重新选择文件夹";
                        }catch(Exception ex){ClipHint.Text+="\n导出成功，但未能保存文件夹偏好："+ex.Message;}
                    }
                    return;
                }
                ct.ThrowIfCancellationRequested();
                if(cancelled) throw new OperationCanceledException("已取消导出");
                if(template){
                    ClipMeter("正在生成切片封面",null);
                    var match=ClipContext(title);
                    var plan=ProjectDesign();
                    var generated=await Task.Run(()=>plan.Generate(files[0],reviewFolder,match,ct),ct);
                    ClipMeter("等待封面确认",null);
                    options.CoverPath=await CoverReview.Choose(title,generated,reviewFolder,0,ct);
                }
                if(UserSessionStore.Load()?.Cookie!=cookie)throw new InvalidOperationException("账号已变化，请重新确认。");
                if(postAt.HasValue){
                    ct.ThrowIfCancellationRequested();
                    if(postAt.Value<=DateTime.Now)throw new InvalidOperationException("预定时间已过，请重新选择时间。");
                    if(!File.Exists(options.CoverPath))throw new IOException("已确认的封面已丢失。");
                    Directory.CreateDirectory(reviewFolder);
                    var still=Path.Combine(reviewFolder,Guid.NewGuid().ToString("N")+Path.GetExtension(options.CoverPath));
                    File.Copy(options.CoverPath!,still);options.CoverPath=still;
                    var intact=ClipDelivery.WatchFiles(files.Concat(new[]{still}).ToArray());
                    QueuePost(postAt.Value,receiptPath,receipt,options,account!,reviewFolder,intact);
                    handedOff=true;
                    SchedulePost.IsChecked=AuthorizePost.IsChecked=false;ScheduleFields.Visibility=Visibility.Collapsed;PostTime.Clear();
                    ClipHint.Text="已定时 "+postAt.Value.ToString("MM-dd HH:mm")+" 上传，可在任务中心取消。请保持软件运行。";
                    return;
                }
                CancelExport.Visibility=Visibility.Collapsed;
                string uploading="正在上传";
                ClipMeter(uploading,0);
                bool committing=false;
                var status=new Progress<string>(msg=>{
                    if(exportCancel!=scope || ct.IsCancellationRequested)return;
                    ClipHint.Text=msg;
                    committing=!msg.StartsWith("上传片段",StringComparison.Ordinal);
                    if(!committing)uploading="正在"+msg;
                    ClipMeter(committing?msg:uploading,committing?(double?)null:ClipProgress.Value);
                });
                var bytes=new Progress<double>(value=>{
                    if(exportCancel==scope && !ct.IsCancellationRequested && !committing)
                        ClipMeter(uploading,Math.Max(ClipProgress.Value,value));
                });
                var bv=await new BiliUploadOrchestrator().PublishClipsAsync(files,cookie!,options,status,ct,()=>{
                    if(UserSessionStore.Load()?.Cookie!=cookie)throw new InvalidOperationException("登录账号已变化，已停止投稿。");
                    receipt.Pending=true;
                    Remember(receiptPath,receipt);
                },bytes);
                if(string.IsNullOrWhiteSpace(bv)) throw new InvalidDataException("提交结果未知，请核对创作中心");
                receipt.Bvid=bv;
                RememberCuts(receipt,true);
                receipt.Pending=false;
                try { Remember(receiptPath,receipt); }
                catch(Exception) { if(!ct.IsCancellationRequested) ClipHint.Text="已提交 "+bv+"，本地记录保存失败，请勿重复投稿"; return; }
                if(!ct.IsCancellationRequested) ClipHint.Text="投稿已提交  "+bv;
            }
            catch(Exception ex) { if (!ct.IsCancellationRequested) {
                if(publish && receipt.Pending){RetryPost.Visibility=Visibility.Visible;ClipHint.Text="投稿结果未知，请先到创作中心核对，避免重复投稿。"+ex.Message;}
                else ClipHint.Text=(publish && files.Count>0?"已保留导出片段，重试时会核对并复用。\n":"")+ex.Message;
            } }
            finally {
                if(!handedOff){CoverPlan.Clean(reviewFolder);Submitting.Remove(receiptPath);}
                if(exportCancel==scope){
                    exportCancel=null;
                    if(editSession!=null){
                        if(ct.IsCancellationRequested)ClipHint.Text="已取消";
                        ResetExport();
                    }
                }
            }
        }
    }
}
