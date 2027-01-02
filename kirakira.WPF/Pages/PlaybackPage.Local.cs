#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        // A performance owns its ASS track and draft. It never starts the speech editor.
        internal sealed class SongSelection
        {
            internal readonly TimelineClip Entry;
            internal readonly string Original,Track,Kind,Cast,DraftKey;
            internal readonly double Begin,End;
            internal readonly ClipLayer? Lyrics;
            internal readonly bool NeedsLyrics;
            internal SongSelection(SongCut cut,double begin,double end,string track,string kind,string cast,bool original){
                Original=cut.Source;Track=track;Kind=kind;Cast=cast;
                bool full=File.Exists(cut.Source)&&!cut.Source.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase);
                string path=full?cut.Source:cut.Saved;
                if(!File.Exists(path))throw new IOException("找不到原片或已提取片段。");
                if(!full&&(begin<cut.Start||end>cut.End))throw new IOException("仅有已提取片段，时间范围不能超过原选段。");
                int offset=full?0:cut.Start;
                Begin=begin-offset;End=end-offset;
                Entry=new TimelineClip{PathName=path,Room=SongCut.Room(Original),Anchor=cast,
                    Title=track.Length==0?"待确认曲名":track,Date=File.GetLastWriteTime(path)};
                DraftKey=path+".song-"+cut.Start+"-"+cut.End;
                NeedsLyrics=!original&&kind!="翻跳"&&kind!="舞蹈";
                if(NeedsLyrics && File.Exists(cut.PreparedAss)){
                    if(track!=cut.Track)throw new IOException("曲名已改变，请先重新识别歌词。");
                    Lyrics=cut.LoadCaption().Copy();
                    // The prepared ASS clock starts at the detected cut, not the adjusted in-point.
                    Lyrics.Start=cut.Start-offset;Lyrics.End=cut.End-offset;
                }
            }
        }
        SongSelection? songEdit;
        internal static void EditSong(Window owner,SongSelection selection){
            var page=new PlaybackPage{songEdit=selection};
            var window=new Window{Title="歌舞微调 · "+selection.Entry.Title,Owner=owner,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
                Width=Math.Min(1340,SystemParameters.WorkArea.Width),Height=Math.Min(840,SystemParameters.WorkArea.Height),
                MinWidth=760,MinHeight=540,Content=page};
            window.SetResourceReference(BackgroundProperty,"MacCardBrush");
            window.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            window.Closing+=(_,e)=>{if(page.exporting){
                e.Cancel=true;page.ClipHint.Text="正在处理，请等待完成或先取消任务。";
            }};
            try{window.ShowDialog();}finally{page.CloseClip();}
        }
        void ApplySongSelection(){
            var song=songEdit!;
            if(song.Lyrics!=null){
                var layer=song.Lyrics.Copy();
                Layers.Add(layer);LayerList.Items.Add(layer);LayerList.SelectedItem=layer;
            }
            double span=Math.Max(4,right-left+12);
            if(span<source.Duration){
                Zoom.Value=Math.Log(source.Duration/span)/Math.Log(source.Duration/2);
                DrawScale();Pan.Value=Math.Max(0,left-6);
            }
            DrawTrack();RequestWave();
            ClipHint.Text=song.Lyrics!=null?"已带入歌舞字幕 · 拖动两端微调，导出时压入字幕。":
                song.NeedsLyrics?"暂无歌词 · 可先剪辑，请回歌舞页核对歌词后再投稿。":"保留原画 · 不叠加歌词";
        }
        static bool timelineRequested;
        internal static void RequestTimeline()=>timelineRequested=true;
        bool editingLocal,fromTools,loadingComments;
        TimelineClip? selectedFile;
        string? cover,commentFile;
        CancellationTokenSource? exportCancel;
        int commentRevision;
        readonly List<ClipMessage> liveMessages=new();
        DateTime dvrOrigin;
        kirakira.Core.IRoom? commentRoom;
        bool LiveComments => !editingLocal && commentRoom!=null;
        LiveClipComments? chat;
        int consumed;
        readonly Dictionary<LiveClipComments.Line,TextBlock> labels=new();
        int layoutGeneration;
        bool preparingLayout;
        void InvalidateChat(){layoutGeneration++;chat=null;}
        // Reflow large recordings off the dispatcher. Ignore stale work after a slider
        // change, source switch or export. Live messages received during the build
        // are appended by LayoutChat after the snapshot.
        async Task PrepareChatAsync(){
            int version=layoutGeneration;
            preparingLayout=true;
            try{
                await Task.Delay(130);
                if(version!=layoutGeneration||chat!=null||editSession==null)return;
                var token=editSession.Token;
                var style=ChatState();double aspect=Layers.Aspect;
                ClipMessage[] snapshot;
                lock(liveMessages)snapshot=liveMessages.ToArray();
                var prepared=await Task.Run(()=>{
                    var layout=new LiveClipComments(style,aspect);
                    foreach(var entry in snapshot){
                        token.ThrowIfCancellationRequested();
                        if(version!=Volatile.Read(ref layoutGeneration))return null;
                        layout.Append(entry);
                    }
                    return layout;
                },token);
                if(prepared!=null&&version==layoutGeneration&&chat==null&&!token.IsCancellationRequested){
                    chat=prepared;consumed=snapshot.Length;
                }
            }catch(OperationCanceledException){}
            catch(Exception ex){if(version==layoutGeneration)CommentState.Text="弹幕排版失败 · "+ex.Message;}
            finally{preparingLayout=false;}
        }
        LiveClipComments LayoutChat(){
            if(chat==null || chat.Aspect!=Layers.Aspect){
                chat=new LiveClipComments(ChatState(),Layers.Aspect);consumed=0;
            }
            lock(liveMessages){
                while(consumed<liveMessages.Count){
                    var m=liveMessages[consumed++];
                    chat.Append(m);
                }
            }
            return chat;
        }
        void DrawLiveComments(double time){
            if(chat!=null&&chat.Aspect!=Layers.Aspect)InvalidateChat();
            if(chat==null&&indexed>=4000){
                if(labels.Count>0){LiveCommentPreview.Children.Clear();labels.Clear();}
                if(!preparingLayout)_=PrepareChatAsync();
                return;
            }
            var layout=LayoutChat();
            double width=Math.Min(PreviewArea.ActualWidth,PreviewArea.ActualHeight*Layers.Aspect);
            if(width<1)return;
            double height=width/Layers.Aspect,scale=height/LiveClipComments.Height;
            LiveCommentPreview.Width=width;
            LiveCommentPreview.Height=layout.Bottom*scale;
            LiveCommentPreview.Margin=new Thickness(0,Math.Max(0,(PreviewArea.ActualHeight-height)/2),0,0);
            var active=layout.At(time).ToArray();
            foreach(var line in labels.Keys.Where(line=>!active.Contains(line)).ToList()){
                LiveCommentPreview.Children.Remove(labels[line]);labels.Remove(line);
            }
            foreach(var line in active){
                if(!labels.TryGetValue(line,out var label)){
                    label=new TextBlock{Text=line.Text,FontFamily=new FontFamily("Microsoft YaHei"),
                        FontWeight=FontWeights.Bold,Foreground=line.Color=="FFFFFF"?Brushes.White:new SolidColorBrush((Color)ColorConverter.ConvertFromString("#"+line.Color)),Opacity=layout.Opacity/100d,TextWrapping=TextWrapping.NoWrap,
                        Effect=new System.Windows.Media.Effects.DropShadowEffect{BlurRadius=3,ShadowDepth=1,Color=Colors.Black}};
                    labels.Add(line,label);LiveCommentPreview.Children.Add(label);
                }
                label.FontSize=layout.Font*scale;
                Canvas.SetLeft(label,line.X(time)*width/LiveClipComments.Width);
                Canvas.SetTop(label,line.Y*scale);
            }
        }
        string EditFolder=>System.IO.Path.Combine(System.IO.Path.GetTempPath(),"kirakira-edit-"+editSessionId);

        void ShowEditorStart(bool show){
            if(show)ClearExportLink();
            IndicateStep(show?"source":"range");
            ResumeLast.Visibility=Visibility.Collapsed;
            if(show&&songEdit==null)_=FindLastProject();
            StartEditing.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            PreviewHost.Visibility=show?Visibility.Collapsed:Visibility.Visible;
        }
        async Task FindLastProject(){
            var session=editSession;
            try{
                var root=DraftDirectory;
                var last=await Task.Run(()=>Recent(root).FirstOrDefault(d=>d.File.EndsWith(".kkclip",StringComparison.OrdinalIgnoreCase)));
                if(last==null||editSession!=session||StartEditing.Visibility!=Visibility.Visible)return;
                ResumeLast.Tag=last.File;ResumeLast.ToolTip=last.Summary;ResumeLast.Visibility=Visibility.Visible;
            }catch(Exception ex){logger.Debug(ex,"未能读取上次草稿");}
        }
        void ContinueLast(object sender,RoutedEventArgs e){
            if(!projectBusy&&!exporting&&editingLocal&&songEdit==null&&ResumeLast.Tag is string file)LoadDocument(file);
        }
        async void OpenRecent(object sender,RoutedEventArgs e)=>await RecentDraftsAsync();

        async Task OpenTimeline(int? room)
        {
            if(editSession!=null)return;
            editingLocal=true;fromTools=!room.HasValue;
            editSessionId=Guid.NewGuid().ToString("N");
            editSession=new CancellationTokenSource();
            var ct=editSession.Token;
            monitoring=false;
            Wall.Visibility=WallPager.Visibility=PlayerHost.Visibility=Visibility.Collapsed;
            Clips.Visibility=Sessions.Visibility=Visibility.Visible;
            ShowEditorStart(true);
            EditorTitle.Text="时间轴剪辑";
            CloseEditor.Content=fromTools?"返回工具箱":"返回房间";
            LiveName.Text="选择录播场次";
            PublishClip.IsEnabled=Export.IsEnabled=WithComments.IsEnabled=false;
            CleanOptions();
            LayoutEditor();
            if(songEdit!=null){
                try{
                    var song=songEdit;
                    Sessions.Visibility=PickVideo.Visibility=SpeechEditorButton.Visibility=Visibility.Collapsed;
                    CoverTemplateButton.Content="编辑歌舞切片封面模板";
                    EditorTitle.Text="歌舞微调";
                    CloseEditor.Content="返回歌舞";
                    selectedFile=song.Entry;
                    LiveName.Text=song.Entry.Title;
                    ProMode.IsChecked=true;EasyMode.IsChecked=false;ApplyTools();
                    ExactFrames.IsChecked=true;
                    var meta=SongCut.Metadata(song.Original,song.Track,song.Kind,song.Cast);
                    ClipTitle.Text=meta.Title;ClipTags.Text=meta.Tags;ClipDescription.Text=meta.Desc;
                    ModeClick(this,new RoutedEventArgs());
                    ShowEditorStart(false);
                    await LoadSource();
                }catch(Exception ex){ClipHint.Text="打开歌舞片段失败 · "+ex.Message;}
                return;
            }
            try{
                string root=RecordingModeSettings.RecordingDirectory??Recorder?.Config.Global.WorkDirectory??"";
                var active=Recorder?.Rooms.Where(r=>r.Recording).Select(r=>r.CurrentRecordFilePath).ToArray()??Array.Empty<string>();
                string? anchor=Recorder?.Rooms.FirstOrDefault(r=>r.RoomConfig.RoomId==room)?.Name;
                var list=await Task.Run(()=>TimelineClip.Sessions(root,room)
                    .Concat(TimelineClip.Archived(MaterialSettings.ArchiveRoot,anchor,room))
                    .OrderByDescending(c=>c.Date).ToList(),ct);
                if(ct.IsCancellationRequested || selectedFile!=null)return;
                Sessions.ItemsSource=list.Where(c=>!active.Contains(c.PathName,StringComparer.OrdinalIgnoreCase)).ToArray();
                ClipHint.Text=Sessions.Items.Count==0?"没有录播也可点左上角「打开视频」。":"请在上方选择一场录播。";
                if(Sessions.Items.Count==1)Sessions.SelectedIndex=0;
            }catch(Exception ex){if(!ct.IsCancellationRequested)ClipHint.Text=ex.Message;}
        }
        async void SelectSession(object sender,SelectionChangedEventArgs e)
        {
            if(!(Sessions.SelectedItem is TimelineClip entry)||exporting||!editingLocal)return;
            FinishProject();ResetProxy();
            selectedFile=entry;
            LiveName.Text=entry.Anchor+" · "+entry.Title;
            if(requested?.Video!=entry.PathName)requested=null;
            ReleasePreview();Segments.Items.Clear();CleanOptions();
            ClipTitle.Text=("【"+entry.Anchor+"】"+entry.Title).Substring(0,Math.Min(80,entry.Anchor.Length+entry.Title.Length+2));
            ClipTags.Text=entry.Anchor+",直播切片";ClipDescription.Clear();
            ApplyClipTemplate(entry.Anchor,entry.Title);
            await LoadSource();
        }
        void CleanOptions(){
            ClearExportLink();
            ApplyTools();
            HideCaptionPane();
            SourceChannel.SelectedIndex=0;DuckMusic.IsChecked=false;
            lastOriginal=OriginalVolume.Value=100;SetAudioOffset(0,false);
            BoostSpeech.IsChecked=LevelAudio.IsChecked=FollowPortrait.IsChecked=Portrait.IsChecked=false;
            RestoreCamera(null);ScheduleFields.Visibility=Visibility.Collapsed;
            SchedulePost.IsChecked=false;PostTime.Clear();
            JoinParts.IsChecked=FadeParts.IsChecked=false;
            ResetLayers();
            OptionsScroll.ScrollToHome();
            ClipSource.Clear();templateDesign=null;templateText=null;UseClipPlan.IsChecked=true;cover=null;CoverPreview.Source=null;
            SaveMode.IsChecked=true;ExactFrames.IsChecked=ProMode.IsChecked!=true;AuthorizePost.IsChecked=RetryPost.IsChecked=WithComments.IsChecked=false;
            RetryPost.Visibility=Visibility.Collapsed;
            ChatSearch.IsExpanded=false;QueryChat.Clear();SearchRemoved.IsChecked=SearchSC.IsChecked=false;
            ClearComments();SetChatState(new ChatOptions());ModeClick(this,new RoutedEventArgs());
        }
        void ModeClick(object sender,RoutedEventArgs e){
            bool post=SendMode.IsChecked==true;
            ClipOrigin.Visibility=string.IsNullOrWhiteSpace(selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString())?Visibility.Visible:Visibility.Collapsed;
            PostFields.Visibility=PublishClip.Visibility=post?Visibility.Visible:Visibility.Collapsed;
            Export.Visibility=post?Visibility.Collapsed:Visibility.Visible;
            if(!post)AuthorizePost.IsChecked=false;
            else {
                var account=UserSessionStore.Load();
                AccountHint.Text=string.IsNullOrWhiteSpace(account?.Cookie)?"未登录 · 请先在「我的」登录":"投稿账号  "+account!.Username;
            }
            UpdateOutput();
        }
        CoverMatch ClipContext(string title){
            string room=selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString()??"";
            if(songEdit!=null)return CoverMatch.Song(songEdit.Original,songEdit.Track,songEdit.Cast);
            var match=CoverMatch.For(source.Path,title,selectedFile?.Anchor??_selectedRoom?.Name??"",selectedFile?.Date??DateTime.Now,room);
            match.Title=title;match.Scope=CoverScope.Clip;
            return match;
        }
        void ChangeClipCover(object sender,RoutedEventArgs e){
            CoverPreview.Visibility=UseClipPlan.IsChecked==true?Visibility.Collapsed:Visibility.Visible;
        }
        async void EditClipCover(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0)return;
            var ct=editSession.Token;var req=revision;var video=source.Path;var pos=cursor;
            var dir=CoverPlan.Scratch();
            try{
                var frame=await Task.Run(()=>ClipFrame(video,pos,ct,1280,720),ct);
                if(req!=revision||ct.IsCancellationRequested||frame==null)return;
                Directory.CreateDirectory(dir);
                var path=System.IO.Path.Combine(dir,"preview.jpg");
                var encoder=new JpegBitmapEncoder{QualityLevel=92};
                encoder.Frames.Add(BitmapFrame.Create(frame));
                using(var fs=File.Create(path))encoder.Save(fs);
                if(CoverDesigner.ShowEditor(this,ClipContext(ClipTitle.Text.Trim()),video,path,
                    songEdit==null&&templateDesign!=null?Newtonsoft.Json.JsonConvert.DeserializeObject<CoverPlan>(Newtonsoft.Json.JsonConvert.SerializeObject(templateDesign)):null)){
                    if(templateDesign!=null&&songEdit==null){templateDesign=CoverPlan.Load(CoverScope.Clip);coverGeneration++;}
                    UseClipPlan.IsChecked=true;ChangeClipCover(this,e);
                    ClipHint.Text="已保存。导出后按成片选帧，投稿前可确认或更换。";
                }
            }catch(Exception ex){if(!ct.IsCancellationRequested)ClipHint.Text=ex.Message;}
            finally{CoverPlan.Clean(dir);}
        }
        void SetCover(BitmapSource frame){
            Directory.CreateDirectory(EditFolder);
            var path=System.IO.Path.Combine(EditFolder,Core.FolderCover.Clip+".jpg");
            var encoder=new JpegBitmapEncoder{QualityLevel=92};
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using(var stream=File.Create(path))encoder.Save(stream);
            coverGeneration++;
            UseClipPlan.IsChecked=false;CoverPreview.Visibility=Visibility.Visible;cover=path;CoverPreview.Source=frame;
        }
        async void FrameCover(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0)return;
            var ct=editSession.Token;var req=revision;var file=source.Path;var pos=cursor;
            try{
                var image=await Task.Run(()=>ClipFrame(file,pos,ct,1280,720),ct);
                if(req==revision && !ct.IsCancellationRequested && !exporting)SetCover(image??throw new IOException("取帧失败，请换个时间点"));
            }catch(Exception ex){if(!ct.IsCancellationRequested)ClipHint.Text=ex.Message;}
        }
        void PickCover(object sender,RoutedEventArgs e){
            var dialog=new Microsoft.Win32.OpenFileDialog{Filter="图片|*.jpg;*.jpeg;*.png"};
            if(dialog.ShowDialog()!=true)return;
            try{
                var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                image.DecodePixelWidth=1280;image.UriSource=new Uri(dialog.FileName);image.EndInit();SetCover(image);
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void ClearComments(){
            commentRevision++;loadingComments=false;commentFile=null;
            if(commentRoom!=null)commentRoom.DanmakuReceived-=LiveComment;
            commentRoom=null;
            lock(liveMessages)liveMessages.Clear();
            previewPlayer?.SetSpu(-1);
            CommentState.Text="弹幕已关闭 · 默认直接剪切";
            LiveChatOptions.Visibility=Visibility.Collapsed;
            LiveCommentPreview.Children.Clear();labels.Clear();InvalidateChat();consumed=0;ResetIndex();
        }
        void LiveComment(object? sender,kirakira.Core.RoomDanmakuEventArgs e){
            if(string.IsNullOrWhiteSpace(e.Text))return;
            lock(liveMessages)
            {
                if(commentRoom==null || sender!=commentRoom)return;
                var t=(DateTime.UtcNow-dvrOrigin).TotalSeconds;
                if(t>=0)AppendMessage(new ClipMessage(liveMessages.Count==0?t:Math.Max(t,liveMessages[liveMessages.Count-1].Time),e.Text,e.IsSuperChat,e.Price));
            }
        }
        IEnumerable<string> DvrRows(){
            var layout=LayoutChat();
            return layout.Rows(layout.Lines.ToArray());
        }
        async void CommentsClick(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0){MatchInfo.Text="请先打开视频。";return;}
            if(chatReady||loadingComments){
                if(chatReady){
                    if(WithComments.IsChecked==true&&commentFile!=null&&Layers.Snapshot().Any(x=>x.Caption&&commentFile.Equals(x.FileName,StringComparison.OrdinalIgnoreCase))){
                        WithComments.IsChecked=false;CommentState.Text="该文件已作为字幕加载，请先移除对应字幕。";return;
                    }
                    RefreshChatView();
                }
                return;
            }
            if(WithComments.IsChecked!=true&&!ChatSearch.IsExpanded)return;
            ClearComments();MatchInfo.Text="正在读取弹幕…";
            if(!editingLocal && _selectedRoom!=null){
                var token=editSession.Token;
                var generation=commentRevision;
                var filePath=source.Path;
                var edge=_selectedRoom.Stats?.FileMaxTimestamp.TotalSeconds??0;
                dvrOrigin=source.Dvr ? _playbackServer!.EditorOrigin(filePath,loadedDuration) :
                    DateTime.UtcNow.AddSeconds(-(edge>0 ? edge : source.Duration));
                commentRoom=_selectedRoom;
                commentRoom.DanmakuReceived+=LiveComment;
                if(source.Dvr){
                    chatReady=true;RefreshChatView();IndexChat(true);
                    return;
                }
                loadingComments=true;
                CommentState.Text="正在读取录制中的弹幕…";
                try{
                    var history=await Task.Run(()=>TimelineClip.RecordedChat(filePath,token),token);
                    if(generation!=commentRevision || token.IsCancellationRequested)return;
                    lock(liveMessages){
                        var boundary=liveMessages.Count==0?double.PositiveInfinity:liveMessages[0].Time;
                        InvalidateChat();
                        liveMessages.InsertRange(0,history.Where(m=>m.Time<boundary).OrderBy(m=>m.Time));
                        for(int i=0;i<liveMessages.Count;i++)liveMessages[i].Identify(i);
                    }
                    CommentState.Text="录制弹幕 · 跟随预览时间，按选段压制";
                }catch(Exception ex){
                    if(generation==commentRevision)CommentState.Text="历史弹幕读取失败，继续收集实时弹幕。"+ex.Message;
                }finally{if(generation==commentRevision){loadingComments=false;chatReady=true;RefreshChatView();IndexChat(true);}}
                return;
            }
            var ct=editSession.Token;int seq=commentRevision;
            var path=source.Path;
            loadingComments=true;CommentState.Text="匹配同场弹幕中…";
            try{
                var result=await Task.Run(()=>{
                    var xml=Path.ChangeExtension(path,".xml");
                    string? ass=Path.ChangeExtension(path,".ass");
                    if(!File.Exists(ass)||new FileInfo(ass).Length==0)
                        ass=Path.GetFileName(path)=="直播录像.mp4"?Path.Combine(Path.GetDirectoryName(path)!,"直播弹幕.ass"):null;
                    if(!File.Exists(ass))ass=null;
                    var entries=TimelineClip.RecordedChat(path,ct);
                    if(entries.Count==0){
                        if(ass==null)throw new FileNotFoundException("没有找到同场的 ASS 或 XML 弹幕。");
                        entries=ClipMessage.FromAss(ass,ct);
                    }else entries=entries.OrderBy(m=>m.Time).ToList();
                    for(int i=0;i<entries.Count;i++)entries[i].Identify(i);
                    return (file:ass??xml,entries);
                },ct);
                if(seq!=commentRevision || ct.IsCancellationRequested)return;
                if(WithComments.IsChecked==true && Layers.Snapshot().Any(x=>x.Caption && result.file.Equals(x.FileName,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("该文件已作为字幕加载，请先移除对应字幕。");
                commentFile=result.file;
                lock(liveMessages)liveMessages.AddRange(result.entries);
                chatReady=true;RefreshChatView();IndexChat(true);
            }catch(Exception ex){if(seq==commentRevision)CommentState.Text=MatchInfo.Text=ex.Message;}
            finally{if(seq==commentRevision)loadingComments=false;}
        }
    }
}
