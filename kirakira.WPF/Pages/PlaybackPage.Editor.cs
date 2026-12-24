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
        private int editVolume=60;
        private CancellationTokenSource? frameJob;
        private double stripSpan;
        private static string FineTime(double value)=>TimeSpan.FromSeconds(Math.Max(0,value)).ToString(@"hh\:mm\:ss\.f");
        private void SetEditVolume(int value)
        {
            editVolume=Math.Max(0,Math.Min(100,value));
            if(previewPlayer!=null)previewPlayer.Volume=editVolume;
            EditSound.Content=editVolume==0?"已静音":$"音量 {editVolume}%";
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
            frameJob?.Cancel();
            frameJob?.Dispose();
            frameJob=null;
            stripSpan=0;
            Filmstrip.Children.Clear();
        }

        // Read one small frame at a time, never decode the full recording into memory.
        private async Task FillFilmstrip(string path,double duration,int count,CancellationToken ct)
        {
            var cells=new Image[count];
            for(int i=0;i<count;i++){
                cells[i]=new Image {Stretch=System.Windows.Media.Stretch.UniformToFill,Margin=new Thickness(0,0,1,0)};
                Filmstrip.Children.Add(cells[i]);
            }
            try {
                int failures=0;
                foreach(int i in Enumerable.Range(0,count).OrderBy(i=>Math.Abs((i+.5)*duration/count-cursor))){
                    ct.ThrowIfCancellationRequested();
                    var pos=(i+.5)*duration/count;
                    var frame=await Task.Run(()=>ClipFrame(path,pos,ct),ct);
                    ct.ThrowIfCancellationRequested();
                    if(frame!=null)cells[i].Source=frame;
                    else if(++failures>=3)break;
                }
            }
            catch(OperationCanceledException) { }
            catch(Exception ex){logger.Debug(ex,"时间轴缩略图读取失败");}
        }

        private static System.Windows.Media.Imaging.BitmapSource? ClipFrame(string path,double time,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            const int width=160,height=90,stride=width*3;
            using var process=new System.Diagnostics.Process();
            process.StartInfo=new System.Diagnostics.ProcessStartInfo {
                FileName=File.Exists(VideoCompressService.FfmpegPath)?VideoCompressService.FfmpegPath:"ffmpeg",
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                Arguments="-hide_banner -loglevel error -nostdin -threads 1 -ss "+time.ToString("0.000",CultureInfo.InvariantCulture)+
                    " -i \""+path+"\" -map 0:v:0 -an -sn -dn -frames:v 1 -filter_threads 1 -vf scale=160:90:force_original_aspect_ratio=increase,crop=160:90 -threads 1 -pix_fmt bgr24 -f rawvideo pipe:1"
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
            private int version;
            public async void UpdateImage(string path,CancellationToken token)
            {
                int job=++version;
                PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Label)));
                try {
                    await Task.Delay(240,token);
                    if(job!=version)return;
                    var pos=(Start+End)/2;
                    var image=await Task.Run(()=>ClipFrame(path,pos,token),token);
                    if(job!=version || token.IsCancellationRequested)return;
                    Thumbnail=image;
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
            var w = Math.Min(340, Math.Max(238, ActualWidth * .275));
            DetailWidth.Width = EditWidth.Width = new GridLength(w);
            DetailHeight.Height = MiniHeight.Height = new GridLength(Math.Min(w*9/16, ActualHeight*.32));
        }
        private async void ShowClip(object sender, RoutedEventArgs e)
        {
            if (_selectedRoom == null || _playbackServer == null || editSession != null) return;
            editSessionId=Guid.NewGuid().ToString("N");
            editSession = new CancellationTokenSource();
            ClipTitle.Text = ("【"+_selectedRoom.Name+"】"+_selectedRoom.Title).Trim();
            if (ClipTitle.Text.Length>80) ClipTitle.Text=ClipTitle.Text.Substring(0,80);
            ClipDescription.Text = "";
            ClipTags.Text = _selectedRoom.Name + ",直播切片";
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
            if (Clips.IsVisible && editSession != null) previewTimer.Start();
            else
            {
                previewTimer.Stop();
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
            rangePlaying=false;
            _ = Task.Run(() => {
                try { old?.Stop(); }
                finally { old?.Dispose(); engine?.Dispose(); RemoveSnapshot(input); }
            });
        }
        private void CloseClip()
        {
            if (editSession == null) return;
            _playbackServer?.CancelClip(exportId);
            ResetExport();
            revision++;
            grip=0;
            if (Track.IsMouseCaptured) Track.ReleaseMouseCapture();
            editSession.Cancel();
            editSession.Dispose();
            editSession = null;
            previewTimer.Stop();
            ReleasePreview();
            Segments.Items.Clear();
            exporting=false;
            Clips.IsEnabled=true;
            Clips.Visibility=Visibility.Collapsed;
            Grid.SetColumn(PlayerHost,0);
            Grid.SetRowSpan(PlayerHost,2);
            EditWidth.Width=MiniHeight.Height=new GridLength(0);
            Live?.EditMode(false);
        }
        private void HideClips(object sender,RoutedEventArgs e) => CloseClip();
        private async Task LoadSource()
        {
            var server=_playbackServer;
            if (server==null || editSession==null) return;
            int req=++revision;
            grip=0;
            if(Track.IsMouseCaptured)Track.ReleaseMouseCapture();
            ScrubBadge.Visibility=Visibility.Collapsed;
            ClipHint.Text="读取可剪辑范围…";
            PublishClip.IsEnabled=Export.IsEnabled=false;
            try
            {
                var next=await Task.Run(server.EditorSource);
                if (revision!=req) { RemoveSnapshot(next); return; }
                if (next.Duration < 1) { RemoveSnapshot(next); throw new InvalidOperationException("缓存不足，请稍后更新范围"); }
                bool keep=source.Duration>0 && next.Dvr==source.Dvr && (next.Dvr || source.Path==next.Path) && next.Duration>=right;
                ReleasePreview();
                source=next;
                loadedDuration=source.Duration;
                if (!keep)
                {
                    Segments.Items.Clear();
                    right=Math.Floor(source.Duration);
                    left=Math.Max(0,right-30);
                    cursor=left;
                }
                DrawScale();
                Bounds();
                LibVLCSharp.Shared.Core.Initialize();
                editEngine=new LibVLC("--no-video-title-show","--quiet","--avcodec-threads=2","--avcodec-hw=any");
                previewPlayer=new MediaPlayer(editEngine);
                EditSurface.MediaPlayer=previewPlayer;
                using var media=new Media(editEngine,source.Path,FromType.FromPath);
                media.AddOption(":start-time="+cursor.ToString(CultureInfo.InvariantCulture));
                if (!previewPlayer.Play(media)) throw new InvalidOperationException("无法打开预览");
                SetEditVolume(editVolume);
                PreviewPlay.Content="暂停";
                previewTimer.Start();
                ClipHint.Text=(source.Dvr ? "回放缓存" : "当前录制文件")+"  ·  "+Stamp(source.Duration)+"\n拖动手柄调整选段，拖动画面条定位。拖动时静音，松开后恢复。";
                PublishClip.IsEnabled=Export.IsEnabled=true;
            }
            catch(Exception ex)
            {
                if (revision!=req) return;
                ClipHint.Text=ex.Message;
                PublishClip.IsEnabled=Export.IsEnabled=source.Duration>0;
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
            if (exporting && _playbackServer!=null && CancelExport.IsVisible)
            {
                var percent=(100*exportedCount+_playbackServer.ClipPercent)/Math.Max(1,exportTotal);
                ClipProgress.Value=percent;
                CancelExport.Content=$"取消导出  ·  {percent}%";
            }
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
                if(grip!=0 && p.IsPlaying)p.SetPause(true);
                return;
            }
            if (grip!=0) return;
            if (p.State==VLCState.Error) { ClipHint.Text="预览读取失败，请更新范围"; previewTimer.Stop(); return; }
            if (p.State==VLCState.Ended) cursor=loadedDuration;
            else if (p.Time>=0) cursor=Math.Min(source.Duration,p.Time/1000d);
            if (p.IsPlaying && cursor >= (rangePlaying ? right : source.Duration))
            {
                p.SetPause(true); rangePlaying=false;
            }
            PreviewPlay.Content=p.IsPlaying ? "暂停" : "播放";
            DrawTrack();
        }
        private void TogglePreview(object sender,RoutedEventArgs e)
        {
            var p=previewPlayer;
            if (p==null) return;
            rangePlaying=false;
            if (p.IsPlaying) p.SetPause(true);
            else { if (cursor>=source.Duration-.2 || p.State==VLCState.Ended) Seek(0); p.Play(); }
        }
        private void PlayRange(object sender,RoutedEventArgs e)
        {
            if (previewPlayer==null || !ValidRange()) return;
            Seek(left); rangePlaying=true;
            if (!previewPlayer.IsPlaying) previewPlayer.Play();
        }
        private void Seek(double t)
        {
            rangePlaying=false;
            cursor=Math.Max(0,Math.Min(source.Duration,t));
            seekPending=cursor;
            // Keep the latest target; pointer events must not push the next seek into the future.
            if(grip==0)seekAfter=DateTime.MinValue;
            DrawTrack();
        }
        private void TimelineResize(object sender,SizeChangedEventArgs e) { DrawScale(); DrawTrack(); }
        private void DrawScale()
        {
            if (source.Duration<=0 || Track.ActualWidth<=0) return;
            double w=Rail.Width=Track.ActualWidth;
            int count=Math.Max(4,Math.Min(22,(int)Math.Round(w/82)));
            var span=source.Dvr?Math.Min(source.Duration,loadedDuration):source.Duration;
            if(editSession!=null && span>0 && (frameJob==null || span>stripSpan*1.12)){
                StopFilmstrip();
                stripSpan=span;
                frameJob=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
                _=FillFilmstrip(source.Path,span,count,frameJob.Token);
            }
            Marks.Children.Clear();
            // Do not stretch older samples over newly recorded time.
            Rail.Width=w*stripSpan/source.Duration;
            int n=Math.Max(1,(int)(w/90));
            for(int i=0;i<=n;i++)
            {
                var label=new TextBlock {Text=Stamp(source.Duration*i/n),FontSize=11};
                label.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                Canvas.SetTop(label,61); Canvas.SetLeft(label,(w-50)*i/n);
                Marks.Children.Add(label);
            }
        }
        private void DrawTrack()
        {
            if(source.Duration<=0) return;
            double scale=Track.ActualWidth/source.Duration;
            BeforeBand.Width=left*scale;
            Canvas.SetLeft(AfterBand,right*scale);
            AfterBand.Width=Math.Max(0,Track.ActualWidth-right*scale);
            Canvas.SetLeft(SelectionBand,left*scale);
            SelectionBand.Width=Math.Max(1,(right-left)*scale);
            Canvas.SetLeft(InGrip,left*scale-14);
            Canvas.SetLeft(OutGrip,right*scale);
            Canvas.SetLeft(Head,cursor*scale-1);
            if(grip!=0)ScrubTime.Text=(grip==1?"起点  ":grip==2?"终点  ":"")+FineTime(cursor);
            ClockLabel.Text=FineTime(cursor)+"  /  "+Stamp(source.Duration);
            LengthLabel.Text=$"{right-left:0.#} 秒";
        }
        private void Bounds()
        {
            updatingBounds=true;
            StartSec.Text=left.ToString("0.#");
            EndSec.Text=right.ToString("0.#");
            updatingBounds=false;
            UpdateSelection();
            DrawTrack();
        }
        private void EndDrag(object sender,MouseEventArgs e)
        {
            if(grip==0)return;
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
            if(source.Duration<=0) return;
            grip=InGrip.IsMouseOver ? 1 : OutGrip.IsMouseOver ? 2 : 3;
            var x=e.GetPosition(Track).X;
            grabOffset=grip==3 ? 0 : x-(grip==1 ? left : right)*Track.ActualWidth/source.Duration;
            if(!Track.CaptureMouse()){grip=0;return;}
            resumeAfterDrag=previewPlayer?.IsPlaying==true;
            if(previewPlayer!=null){
                previewPlayer.Mute=true;
                previewPlayer.SetPause(true);
            }
            ScrubBadge.Visibility=Visibility.Visible;
            seekAfter=DateTime.MinValue;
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
            double t=Math.Round(Math.Max(0,Math.Min(1,(e.GetPosition(Track).X-grabOffset)/Math.Max(1,Track.ActualWidth)))*source.Duration,1);
            if(grip==1) t=left=Math.Min(t,right-.5);
            if(grip==2) t=right=Math.Min(Math.Floor(source.Duration*10)/10,Math.Max(t,left+.5));
            Bounds(); Seek(t);
        }
        private void MarkIn(object sender,RoutedEventArgs e) { if(cursor<=right-.5) { left=Math.Round(cursor,1); Bounds(); } }
        private void MarkOut(object sender,RoutedEventArgs e) { if(cursor>=left+.5) { right=Math.Floor(cursor*10)/10; Bounds(); } }
        private void BoundChanged(object sender,TextChangedEventArgs e)
        {
            if (!updatingBounds && source.Duration>0 && ValidRange()) Seek(sender==StartSec?left:right);
        }
        private bool ValidRange()
        {
            if (!double.TryParse(StartSec.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var a) ||
                !double.TryParse(EndSec.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var b) ||
                !(a>=0 && b-a>=.5 && b<=source.Duration)) return false;
            left=a;right=b;UpdateSelection();DrawTrack();return true;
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
            ClipHint.Text=$"已加入 {Segments.Items.Count} 段 · 选择已有片段可修改";
        }
        private void RemoveClip(object sender,RoutedEventArgs e)
        {
            if(Segments.SelectedIndex>=0) Segments.Items.RemoveAt(Segments.SelectedIndex);
        }
        private void ChooseSegment(object sender,SelectionChangedEventArgs e)
        {
            if (Segments.SelectedItem is Segment seg) { left=seg.Start; right=seg.End; Bounds(); Seek(left); }
        }
        private sealed class ClipReceipt
        {
            public List<string> Files { get; set; } = new();
            public bool Pending { get; set; }
            public string? Bvid { get; set; }
        }
        private static readonly HashSet<string> Submitting = new(StringComparer.Ordinal);
        private string ReceiptPath(IEnumerable<Segment> ranges)
        {
            var identity=source.Dvr ? $"dvr-{_selectedRoom?.RoomConfig.RoomId}-{editSessionId}" :
                source.Path + "|" + File.GetCreationTimeUtc(source.Path).Ticks;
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
        private string? exportId;
        private void CancelClipExport(object sender,RoutedEventArgs e)
        {
            cancelled=true;
            _playbackServer?.CancelClip(exportId);
            CancelExport.IsEnabled=false;
        }
        private void ResetExport()
        {
            exporting=false;
            Export.IsEnabled=PublishClip.IsEnabled=CancelExport.IsEnabled=true;
            CancelExport.Visibility=ClipProgress.Visibility=Visibility.Collapsed;
            CloseEditor.IsEnabled=true;
        }
        private async void ExportClips(object sender,RoutedEventArgs e)
        {
            var server=_playbackServer;
            if (server==null || _selectedRoom==null || editSession==null || exporting) return;
            if (Segments.SelectedIndex>=0 && !ValidRange()) {ClipHint.Text="请检查选中片段起止时间";return;}
            var ranges=Segments.Items.Cast<Segment>().Select(x=>new Segment{Start=x.Start,End=x.End}).ToList();
            if (ranges.Count==0)
            {
                if (!ValidRange()) { ClipHint.Text="请检查起止时间"; return; }
                ranges.Add(new Segment{Start=left,End=right});
            }
            var title=ClipTitle.Text.Trim();
            if (title.Length==0) { ClipHint.Text="请填写视频标题"; return; }
            bool publish=sender==PublishClip;
            var options=new UploadOverrides { Title=title, Desc=ClipDescription.Text, Tags=ClipTags.Text,
                Source="https://live.bilibili.com/"+_selectedRoom.RoomConfig.RoomId };
            var cookie=publish ? UserSessionStore.Load()?.Cookie : null;
            if (publish && string.IsNullOrWhiteSpace(cookie)) { ClipHint.Text="请先登录后投稿"; return; }
            string receiptPath;
            ClipReceipt receipt;
            try
            {
                receiptPath=ReceiptPath(ranges);
                receipt=File.Exists(receiptPath)
                    ? Newtonsoft.Json.JsonConvert.DeserializeObject<ClipReceipt>(File.ReadAllText(receiptPath)) ?? throw new InvalidDataException()
                    : new ClipReceipt();
                if (publish && !string.IsNullOrWhiteSpace(receipt.Bvid)) { ClipHint.Text="这组选段已投稿："+receipt.Bvid; return; }
                if (publish && receipt.Pending && MessageBox.Show("上次提交结果未知，请先到创作中心核对。已确认没有该稿件，仍要重新提交吗？","防止重复投稿",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                if (receipt.Files==null || receipt.Files.Count>ranges.Count || receipt.Files.Any(f=>!File.Exists(f))) receipt.Files=new List<string>();
            }
            catch(Exception ex) { ClipHint.Text="无法核对投稿记录："+ex.Message;return; }
            if (publish && MessageBox.Show($"将以转载形式提交《{title}》共 {ranges.Count} 段，审核通过后公开。确认已取得授权并投稿？",
                "确认投稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            var ct=editSession.Token;
            if (!Submitting.Add(receiptPath)) { ClipHint.Text="选段正在处理";return; }
            var files=publish ? receipt.Files : new List<string>();
            exporting=true;
            exportId=Guid.NewGuid().ToString("N");
            cancelled=false;
            exportedCount=files.Count;
            exportTotal=ranges.Count;
            Export.IsEnabled=PublishClip.IsEnabled=CloseEditor.IsEnabled=false;
            CancelExport.Visibility=ClipProgress.Visibility=Visibility.Visible;
            try
            {
                if (publish)
                {
                    for(int k=0;k<files.Count;k++)
                    {
                        var existing=files[k];
                        var duration=await Task.Run(()=>MediaProbe.Probe(existing)?.DurationSec ?? 0,ct);
                        if(duration<.4 || Math.Abs(duration-(ranges[k].End-ranges[k].Start))>.5)
                        { files.RemoveRange(k,files.Count-k);break; }
                    }
                    exportedCount=files.Count;
                }
                foreach(var seg in ranges.Skip(files.Count))
                {
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                    ClipHint.Text=$"正在导出 {files.Count+1}/{ranges.Count}  ·  {seg}";
                    var payload=new { start=seg.Start,end=seg.End,source=source.Dvr?"dvr":"recording",
                        expectedFile=source.Path,title,job=exportId };
                    using var content=new StringContent(JObject.FromObject(payload).ToString(),System.Text.Encoding.UTF8,"application/json");
                    using var response=await local.PostAsync(server.BaseUrl+"/api/clip",content,ct);
                    var result=JObject.Parse(await response.Content.ReadAsStringAsync());
                    ct.ThrowIfCancellationRequested();
                    if ((bool?)result["ok"]!=true) throw new InvalidOperationException((string?)result["message"]??"导出失败");
                    var file=(string)result["path"]!;
                    var duration=await Task.Run(()=>MediaProbe.Probe(file)?.DurationSec ?? 0,ct);
                    ct.ThrowIfCancellationRequested();
                    if (duration<.4 || Math.Abs(duration-(seg.End-seg.Start))>.5)
                        throw new InvalidDataException("导出时长异常，已停止后续操作，请更新范围。");
                    files.Add(file);
                    receipt.Files=files;
                    Remember(receiptPath,receipt);
                    exportedCount++;
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                }
                if (!publish) { ClipHint.Text=$"已保存 {files.Count} 段\n{files.Last()}"; return; }
                ct.ThrowIfCancellationRequested();
                if(cancelled) throw new OperationCanceledException("已取消导出");
                CancelExport.Visibility=Visibility.Collapsed;
                ClipProgress.Value=100;
                var status=new Progress<string>(msg=> { if(!ct.IsCancellationRequested && exporting) ClipHint.Text=msg; });
                var bv=await new BiliUploadOrchestrator().PublishClipsAsync(files,cookie!,options,status,ct,()=>{
                    receipt.Pending=true;
                    Remember(receiptPath,receipt);
                });
                if(string.IsNullOrWhiteSpace(bv)) throw new InvalidDataException("提交结果未知，请核对创作中心");
                receipt.Bvid=bv;
                receipt.Pending=false;
                try { Remember(receiptPath,receipt); }
                catch(Exception) { if(!ct.IsCancellationRequested) ClipHint.Text="已提交 "+bv+"，本地记录保存失败，请勿重复投稿"; return; }
                if(!ct.IsCancellationRequested) ClipHint.Text="投稿已提交  "+bv;
            }
            catch(Exception ex) { if (!ct.IsCancellationRequested) ClipHint.Text=ex.Message; }
            finally { Submitting.Remove(receiptPath); if (!ct.IsCancellationRequested) ResetExport(); }
        }
    }
}
