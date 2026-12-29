#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        static bool timelineRequested;
        internal static void RequestTimeline()=>timelineRequested=true;
        bool editingLocal,fromTools,loadingComments;
        TimelineClip? selectedFile;
        string? cover,commentFile;
        CancellationTokenSource? exportCancel;
        int commentRevision;
        readonly List<(double Time,string Text)> liveMessages=new();
        DateTime dvrOrigin;
        kirakira.Core.IRoom? commentRoom;
        bool LiveComments => !editingLocal && commentRoom!=null;
        string CommentsAt(double time)
        {
            lock(liveMessages)
            {
                int low=0, high=liveMessages.Count;
                while(low<high){
                    int mid=low+(high-low)/2;
                    if(liveMessages[mid].Time<=time)low=mid+1;else high=mid;
                }
                var visible=new List<string>();
                for(int i=low-1;i>=0 && visible.Count<6 && time-liveMessages[i].Time<8;i--)
                    visible.Add(liveMessages[i].Text);
                return string.Join("\n",visible);
            }
        }
        string EditFolder=>System.IO.Path.Combine(System.IO.Path.GetTempPath(),"kirakira-edit-"+editSessionId);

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
            EditorTitle.Text="时间轴剪辑";
            CloseEditor.Content=fromTools?"返回工具箱":"返回房间";
            LiveName.Text="选择录播场次";
            PublishClip.IsEnabled=Export.IsEnabled=WithComments.IsEnabled=false;
            CleanOptions();
            LayoutEditor();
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
            selectedFile=entry;
            ReleasePreview();Segments.Items.Clear();CleanOptions();
            ClipTitle.Text=("【"+entry.Anchor+"】"+entry.Title).Substring(0,Math.Min(80,entry.Anchor.Length+entry.Title.Length+2));
            ClipTags.Text=entry.Anchor+",直播切片";ClipDescription.Clear();
            await LoadSource();
        }
        void CleanOptions(){
            ResetLayers();
            ClipSource.Clear();UseClipPlan.IsChecked=true;cover=null;CoverPreview.Source=null;
            SaveMode.IsChecked=true;ExactFrames.IsChecked=false;AuthorizePost.IsChecked=RetryPost.IsChecked=WithComments.IsChecked=false;
            RetryPost.Visibility=Visibility.Collapsed;
            ClearComments();ModeClick(this,new RoutedEventArgs());
        }
        void ModeClick(object sender,RoutedEventArgs e){
            bool post=SendMode.IsChecked==true;
            ClipOrigin.Visibility=string.IsNullOrWhiteSpace(selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString())?Visibility.Visible:Visibility.Collapsed;
            PostFields.Visibility=PublishClip.Visibility=post?Visibility.Visible:Visibility.Collapsed;
            Export.Visibility=post?Visibility.Collapsed:Visibility.Visible;
            if(!post)AuthorizePost.IsChecked=false;
        }
        CoverMatch ClipContext(string title){
            string room=selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString()??"";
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
                if(CoverDesigner.ShowEditor(this,ClipContext(ClipTitle.Text.Trim()),video,path)){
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
            UseClipPlan.IsChecked=false;CoverPreview.Visibility=Visibility.Visible;cover=path;CoverPreview.Source=frame;
        }
        async void FrameCover(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0)return;
            var ct=editSession.Token;var req=revision;var file=source.Path;var pos=cursor;
            try{
                var image=await Task.Run(()=>ClipFrame(file,pos,ct,1280,720),ct);
                if(req==revision && !ct.IsCancellationRequested)SetCover(image??throw new IOException("取帧失败，请换个时间点"));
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
            LiveCommentPreview.Text="";
        }
        void LiveComment(object? sender,kirakira.Core.RoomDanmakuEventArgs e){
            if(string.IsNullOrWhiteSpace(e.Text))return;
            lock(liveMessages)
            {
                if(commentRoom==null || sender!=commentRoom)return;
                var t=(DateTime.UtcNow-dvrOrigin).TotalSeconds;
                if(t>=0) liveMessages.Add((t,e.Text));
            }
        }
        IEnumerable<string> DvrRows(){
            yield return "[Script Info]\nScriptType: v4.00+\nPlayResX: 1920\nPlayResY: 1080\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\nStyle: Chat,Microsoft YaHei,40,&H00FFFFFF,&H00FFFFFF,&H00202020,&H00000000,-1,0,0,0,100,100,0,0,1,2,0,7,0,0,0,1\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text";
            (double Time,string Text)[] messages;
            lock(liveMessages)messages=liveMessages.ToArray();
            int lane=0;
            foreach(var m in messages){
                int y=32+(lane++%13)*49;
                var text=m.Text.Replace("{","（").Replace("}","）").Replace("\\","＼").Replace("\n"," ").Replace("\r","");
                yield return $@"Dialogue: 0,{TimeSpan.FromSeconds(m.Time):h\:mm\:ss\.ff},{TimeSpan.FromSeconds(m.Time+8):h\:mm\:ss\.ff},Chat,,0,0,0,,{{\move(1920,{y},{-text.Length*44},{y})}}{text}";
            }
        }
        async void CommentsClick(object sender,RoutedEventArgs e){
            ClearComments();
            if(WithComments.IsChecked!=true||editSession==null)return;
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
                    CommentState.Text="回放缓存 · 从勾选时开始收集，按视频时间显示";
                    return;
                }
                loadingComments=true;
                CommentState.Text="正在读取录制中的弹幕…";
                try{
                    var history=await Task.Run(()=>TimelineClip.RecordedChat(filePath,token),token);
                    if(generation!=commentRevision || token.IsCancellationRequested)return;
                    lock(liveMessages){
                        var boundary=liveMessages.Count==0?double.PositiveInfinity:liveMessages[0].Time;
                        liveMessages.InsertRange(0,history.Where(m=>m.Time<boundary).OrderBy(m=>m.Time));
                    }
                    CommentState.Text="录制弹幕 · 跟随预览时间，按选段压制";
                }catch(Exception ex){
                    if(generation==commentRevision)CommentState.Text="历史弹幕读取失败，继续收集实时弹幕。"+ex.Message;
                }finally{if(generation==commentRevision)loadingComments=false;}
                return;
            }
            var ct=editSession.Token;int seq=commentRevision;
            var path=source.Path;string temp=EditFolder;
            loadingComments=true;CommentState.Text="匹配同场弹幕中…";
            try{
                var file=await Task.Run(()=>TimelineClip.LoadComments(path,temp,ct),ct);
                if(seq!=commentRevision || ct.IsCancellationRequested)return;
                if(Layers.Snapshot().Any(x=>x.Caption && file.Equals(x.FileName,StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException("该文件已作为字幕加载，请先移除对应字幕。");
                commentFile=file;
                bool shown=previewPlayer?.AddSlave(MediaSlaveType.Subtitle,new Uri(file).AbsoluteUri,true)==true;
                CommentState.Text=shown?"已加载 · 按选段生成 ASS 并压制":"已匹配，当前无法预览 · 导出时压制";
            }catch(Exception ex){if(seq==commentRevision)CommentState.Text=ex.Message;}
            finally{if(seq==commentRevision)loadingComments=false;}
        }
    }
}
