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
                var list=await Task.Run(()=>TimelineClip.Sessions(root,room),ct);
                if(ct.IsCancellationRequested)return;
                Sessions.ItemsSource=list.Where(c=>!active.Contains(c.PathName,StringComparer.OrdinalIgnoreCase)).ToArray();
                ClipHint.Text=Sessions.Items.Count==0?"录制目录里没有已完成的录播。":"请在上方选择一场录播。";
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
            cover=null;CoverPreview.Source=null;
            SaveMode.IsChecked=true;ExactFrames.IsChecked=false;AuthorizePost.IsChecked=RetryPost.IsChecked=WithComments.IsChecked=false;
            RetryPost.Visibility=Visibility.Collapsed;
            ClearComments();ModeClick(this,new RoutedEventArgs());
        }
        void ModeClick(object sender,RoutedEventArgs e){
            bool post=SendMode.IsChecked==true;
            PostFields.Visibility=PublishClip.Visibility=post?Visibility.Visible:Visibility.Collapsed;
            Export.Visibility=post?Visibility.Collapsed:Visibility.Visible;
            if(!post)AuthorizePost.IsChecked=false;
        }
        void SetCover(BitmapSource frame){
            Directory.CreateDirectory(EditFolder);
            var path=System.IO.Path.Combine(EditFolder,Guid.NewGuid().ToString("N")+".jpg");
            var encoder=new JpegBitmapEncoder{QualityLevel=92};
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using(var stream=File.Create(path))encoder.Save(stream);
            cover=path;CoverPreview.Source=frame;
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
            if(_selectedRoom!=null)_selectedRoom.DanmakuReceived-=LiveComment;
            lock(liveMessages)liveMessages.Clear();
            previewPlayer?.SetSpu(-1);
            CommentState.Text="弹幕已关闭 · 默认直接剪切";
            LiveCommentPreview.Text="";
        }
        void LiveComment(object? sender,kirakira.Core.RoomDanmakuEventArgs e){
            if(string.IsNullOrWhiteSpace(e.Text))return;
            lock(liveMessages)liveMessages.Add(((DateTime.UtcNow-dvrOrigin).TotalSeconds,e.Text));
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
            if(source.Dvr && _selectedRoom!=null){
                dvrOrigin=DateTime.UtcNow.AddSeconds(-source.Duration);
                _selectedRoom.DanmakuReceived+=LiveComment;
                CommentState.Text="纯回放缓存 · 只收集从现在起的弹幕";
                return;
            }
            var ct=editSession.Token;int seq=commentRevision;
            var path=source.Path;string temp=EditFolder;
            loadingComments=true;CommentState.Text="匹配同场弹幕中…";
            try{
                var file=await Task.Run(()=>TimelineClip.LoadComments(path,temp,ct),ct);
                if(seq!=commentRevision || ct.IsCancellationRequested)return;
                commentFile=file;
                bool shown=previewPlayer?.AddSlave(MediaSlaveType.Subtitle,new Uri(file).AbsoluteUri,true)==true;
                CommentState.Text=shown?"已加载 · 按选段生成 ASS 并压制":"已匹配，当前无法预览 · 导出时压制";
            }catch(Exception ex){if(seq==commentRevision)CommentState.Text=ex.Message;}
            finally{if(seq==commentRevision)loadingComments=false;}
        }
    }
}
