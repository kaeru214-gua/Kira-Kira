#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using kirakira.WPF.Services;
using Newtonsoft.Json;
using System.Windows.Media.Imaging;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        // Save references and transforms only. Never serialize credentials, upload consent or executable filters.
        sealed class Placement {
            public string File="";
            public double X,Y,Width,Start,End;
            public double? ToX,ToY;
            public double Gain=.65,SoundIn;
            public bool Soften;
            public CaptionBook? Book;
            public Placement(){}
            public Placement(ClipLayer item){
                Book=item.Book;Gain=item.Gain;SoundIn=item.SoundIn;Soften=item.Soften;File=item.FileName;ToX=item.ToX;ToY=item.ToY;X=item.X;Y=item.Y;Width=item.Width;Start=item.Start;End=item.End;
            }
            public ClipLayer Place(Asset asset){
                var item=asset.Data.Copy();
                item.Book=Book;
                if(Book!=null)item.Ass=Book.Ass();
                item.Gain=Gain;item.SoundIn=SoundIn;item.Soften=Soften;item.ToX=ToX;item.ToY=ToY;item.X=X;item.Y=Y;item.Width=Width;item.Start=Start;item.End=End;
                return item;
            }
        }
        sealed class Edits {
            public double Left,Right;
            public bool Join,Fade,Boost,Level,Vertical;
            public double OriginalGain=1;
            public int OriginalDelayMs;
            public ChatOptions Chat=new();
            public string[] Library=Array.Empty<string>();
            public Placement[] Layers=Array.Empty<Placement>();
            public Segment[] Ranges=Array.Empty<Segment>();
            public int[] Markers=Array.Empty<int>();
            public int Selected=-1,Active=-1;
            [JsonIgnore] public Dictionary<string,Asset> Assets=new(StringComparer.OrdinalIgnoreCase);
            [JsonIgnore] public string Signature="";
        }
        sealed class Project {
            public int Version;
            public string Video="",Title="",Intro="",Tags="",Origin="";
            public long Bytes,Modified;
            public bool Exact,Comments,Pro,Template;
            public double Position,Zoom,Offset;
            public Edits Edit=new();
            public string? Cover;
        }
        readonly DispatcherTimer projectTimer=new(){Interval=TimeSpan.FromMilliseconds(400)};
        readonly List<Edits> back=new(),forward=new();
        Edits? current;
        string? draftFile;
        bool verifyPrevious;
        string savedFields="";
        bool dirty;
        DateTime nextWrite;
        Project? requested;
        bool projectBusy;
        static string DraftDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"ClipDrafts");
        static string DraftPath(string path){
            using var sha=System.Security.Cryptography.SHA256.Create();
            var id=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant()))).Replace("-","");
            return Path.Combine(DraftDirectory,id+".kkclip");
        }
        Edits Capture(){
            var e=new Edits {
                Left=left,Right=right,OriginalGain=OriginalVolume.Value/100,OriginalDelayMs=originalDelayMs,Vertical=Portrait.IsChecked==true,Boost=BoostSpeech.IsChecked==true,Level=LevelAudio.IsChecked==true,Chat=ChatState(),Join=Joining,Fade=Joining&&FadeParts.IsChecked==true,Active=LayerList.SelectedIndex,Selected=Segments.SelectedIndex,
                Library=Library.Items.Cast<Asset>().Select(a=>a.PathName).ToArray(),
                Layers=LayerList.Items.Cast<ClipLayer>().Select(l=>new Placement(l)).ToArray(),
                Ranges=Segments.Items.Cast<Segment>().Select(r=>new Segment{Start=r.Start,End=r.End}).ToArray(),
                Markers=moments.Where(m=>m.Manual).Select(m=>m.Second).OrderBy(s=>s).ToArray()
            };
            foreach(Asset a in Library.Items)e.Assets[a.PathName]=a;
            foreach(ClipLayer layer in LayerList.Items){
                if(e.Assets.ContainsKey(layer.FileName))continue;
                if(current!=null && current.Assets.TryGetValue(layer.FileName,out var asset))e.Assets[layer.FileName]=asset;
                else e.Assets[layer.FileName]=new Asset(layer.Copy(),false);
            }
            e.Signature=JsonConvert.SerializeObject(new{e.Left,e.Right,e.Join,e.Fade,e.Vertical,e.Boost,e.Level,e.OriginalGain,e.OriginalDelayMs,e.Chat,e.Library,e.Layers,e.Ranges,e.Markers});
            return e;
        }
        string Fields()=>JsonConvert.SerializeObject(new[]{ClipTitle.Text,ClipTags.Text,ClipSource.Text,ClipDescription.Text,
            WithComments.IsChecked.ToString(),ExactFrames.IsChecked.ToString(),UseClipPlan.IsChecked.ToString(),coverGeneration.ToString()});
        int coverGeneration;
        void Buttons(){
            UndoEdit.IsEnabled=!exporting&&back.Count>0;
            RedoEdit.IsEnabled=!exporting&&forward.Count>0;
        }
        void Changed(){
            if(draftFile==null)return;
            if(!dirty)nextWrite=DateTime.UtcNow.AddSeconds(1.4);
            dirty=true;SaveState.Text="待保存";
        }
        void Checkpoint(){
            if(current==null || projectBusy || grip!=0 || laneItem!=null || exporting || source.Duration<=0)return;
            var fresh=Capture();
            if(fresh.Signature!=current.Signature){
                back.Add(current);
                if(back.Count>50)back.RemoveAt(0);
                forward.Clear();Changed();
            }
            current=fresh;
            var fields=Fields();
            if(savedFields!=fields){savedFields=fields;Changed();}
            Buttons();
        }
        void ProjectTick(){
            try{
                if(CaptionPane.Visibility==Visibility.Visible)CheckOcclusion();
                if(System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Released)Checkpoint();
                if(dirty && DateTime.UtcNow>=nextWrite && grip==0 && !projectBusy)FlushDraft();
            }catch(Exception ex){SaveState.Text="草稿异常";logger.Debug(ex,"检查剪辑状态失败");}
        }
        void UndoClick(object sender,RoutedEventArgs e)=>Travel(back,forward);
        void RedoClick(object sender,RoutedEventArgs e)=>Travel(forward,back);
        void Travel(List<Edits> from,List<Edits> to){
            if(exporting||projectBusy||current==null||grip!=0||!CommitOpenCue())return;
            Checkpoint();
            if(from.Count==0)return;
            to.Add(current);
            var target=from.Last();from.RemoveAt(from.Count-1);
            ApplyEdits(target);
            Seek(left);CenterOn(left);Layers.ShowTime(left);
            current=Capture();Changed();Buttons();
        }
        void ApplyEdits(Edits edit){
            ClearCueSelection();StopAudioSample();
            Portrait.IsChecked=edit.Vertical;PortraitHint.Visibility=edit.Vertical?Visibility.Visible:Visibility.Collapsed;
            OriginalVolume.Value=edit.OriginalGain*100;
            SetAudioOffset(edit.OriginalDelayMs,true);
            BoostSpeech.IsChecked=edit.Boost;LevelAudio.IsChecked=edit.Level;
            ResetLayers();Library.Items.Clear();SetChatState(edit.Chat);
            foreach(var path in edit.Library)Library.Items.Add(edit.Assets[path]);
            LibraryTip.Text=edit.Library.Length>0?"拖到画面，或点 ＋ 添加":"拖入文件，或点上方导入";
            foreach(var p in edit.Layers){
                var data=p.Place(edit.Assets[p.File]);
                Layers.Add(data);LayerList.Items.Add(data);
            }
            LayerList.SelectedIndex=edit.Active;
            Segments.Items.Clear();
            foreach(var r in edit.Ranges){
                var item=new Segment{Start=r.Start,End=r.End};
                Segments.Items.Add(item);
                if(editSession!=null)item.UpdateImage(source.Path,editSession.Token);
            }
            JoinParts.IsChecked=edit.Join;FadeParts.IsChecked=edit.Fade;
            if(edit.Selected>=0 && edit.Selected<edit.Ranges.Length &&
                edit.Left==edit.Ranges[edit.Selected].Start && edit.Right==edit.Ranges[edit.Selected].End)
                Segments.SelectedIndex=edit.Selected;
            moments.RemoveAll(m=>m.Manual);
            foreach(var time in edit.Markers)moments.Add(new Moment{Manual=true,Second=time});
            RefreshMoments();
            left=edit.Left;right=edit.Right;Bounds();RangeMessage();
        }
        void BeginProject(){
            current=Capture();savedFields=Fields();
            Clips.Focus();
            SaveState.Text=editingLocal?"":"直播剪辑";
            if(editingLocal){
                draftFile=DraftPath(songEdit?.DraftKey??source.Path);verifyPrevious=true;
                var pending=requested;requested=null;
                if(pending!=null && pending.Video==source.Path)Restore(pending);
                else if(File.Exists(draftFile)){
                    SaveState.Text="有草稿";
                    if(MessageBox.Show(Window.GetWindow(this),"这段视频有本地草稿，继续上次的剪辑吗？\n选择「否」后开始新剪辑，首次编辑会覆盖旧草稿。",
                        "恢复草稿",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){
                        try{
                            var doc=ReadProject(draftFile);
                            if(LocateFiles(doc,false))Restore(doc);
                            else{draftFile=null;SaveState.Text="原草稿保留";ClipHint.Text="已取消恢复。新修改可用 Ctrl+S 另存工程。";}
                        }
                        catch(Exception ex){ClipHint.Text="草稿读取失败，"+ex.Message+" 可从「工程 → 最近草稿」找上一次保存。";draftFile=null;SaveState.Text="草稿未载入";}
                    }
                }
            }
            if(editSession!=null)projectTimer.Start();Buttons();
        }
        void FinishProject(){
            projectTimer.Stop();
            captionJob?.Cancel();StopAudioSample();
            if(!projectBusy)CommitOpenCue();
            HideCaptionPane();
            if(current!=null && !projectBusy){
                Checkpoint();FlushDraft();
            }
            back.Clear();forward.Clear();current=null;draftFile=null;dirty=false;
            projectBusy=false;Clips.IsEnabled=true;
            SaveState.Text="";Buttons();
        }
        void FlushDraft(){
            if(!dirty||draftFile==null||current==null||projectBusy)return;
            try{WriteProject(draftFile);dirty=false;SaveState.Text="草稿已存";}
            catch(Exception ex){SaveState.Text="保存失败";ClipHint.Text=ex.Message;nextWrite=DateTime.UtcNow.AddSeconds(20);}
        }
        bool CurrentTooLarge()=>Segments.Items.Count>500||Library.Items.Count>500||LayerList.Items.Count>200||
            moments.Count(m=>m.Manual)>2000;
        void WriteProject(string file){
            if(current==null||!editingLocal||source.Dvr)throw new InvalidOperationException("请先打开本地视频。");
            var video=new FileInfo(source.Path);
            ValidatePath(video.FullName);
            if(CurrentTooLarge())throw new InvalidDataException("工程超出容量，请减少图层、标记或选段。");
            var project=new Project{Version=1,Video=video.FullName,Bytes=video.Length,Modified=video.LastWriteTimeUtc.Ticks,
                Edit=current,Position=cursor,Zoom=Zoom.Value,Offset=Pan.Value,
                Title=ClipTitle.Text,Intro=ClipDescription.Text,Tags=ClipTags.Text,
                Origin=string.IsNullOrWhiteSpace(selectedFile?.Room)?ClipSource.Text:"https://live.bilibili.com/"+selectedFile!.Room,
                Pro=ProMode.IsChecked==true,Exact=ExactFrames.IsChecked==true,Comments=WithComments.IsChecked==true,
                Template=UseClipPlan.IsChecked==true};
            if(!project.Template && cover!=null && File.Exists(cover))
                project.Cover=Convert.ToBase64String(File.ReadAllBytes(cover));
            var json=JsonConvert.SerializeObject(project);
            if(System.Text.Encoding.UTF8.GetByteCount(json)>12*1024*1024)throw new IOException("工程文件过大，请缩小封面。");
            bool automatic=file==draftFile,backup=automatic;
            if(automatic&&verifyPrevious&&File.Exists(file)){
                try{ReadDocument(file);}
                catch(Exception){backup=false;}
            }
            AtomicSave(file,json,backup);
            if(automatic)verifyPrevious=false;
        }
        static Project ReadProject(string path){
            var doc=ReadDocument(path);
            if(!MatchesVideo(doc,doc.Video))throw new InvalidDataException("原视频丢失或已改变，请检查文件位置。");
            return doc;
        }
        static Project ReadDocument(string path){
            if(new FileInfo(path).Length>12*1024*1024)throw new InvalidDataException("工程文件过大。");
            var doc=JsonConvert.DeserializeObject<Project>(File.ReadAllText(path),new JsonSerializerSettings {
                TypeNameHandling=TypeNameHandling.None,MaxDepth=12,CheckAdditionalContent=true
            });
            if(doc==null || doc.Version!=1 || doc.Edit==null)throw new InvalidDataException("工程版本不支持。");
            ValidatePath(doc.Video);
            if(!new[]{".mp4",".flv",".mkv",".mov",".webm",".ts",".m4v",".avi"}.Contains(Path.GetExtension(doc.Video).ToLowerInvariant()))
                throw new InvalidDataException("不支持该视频格式。");

            return doc;
        }
        static void ValidatePath(string path){
            if(string.IsNullOrWhiteSpace(path)||path.Length<4||path[1]!=':'||path[2]!='\\'||
                path.IndexOfAny(Path.GetInvalidPathChars())>=0||path.IndexOf(':',2)>=0||Path.GetFullPath(path)!=path)
                throw new InvalidDataException("工程仅支持本机文件。");
        }
        static void Prepare(Project doc,double duration){
            var e=doc.Edit;
            (e.Chat??throw new InvalidDataException("弹幕设置缺失。")).Validate();
            if(doc.Title==null||doc.Intro==null||doc.Tags==null||doc.Origin==null||
                doc.Title.Length>80||doc.Intro.Length>2000||doc.Tags.Length>4096||doc.Origin.Length>200)
                throw new InvalidDataException("工程中的投稿资料格式异常。");
            bool Fits(double d,double from,double to)=>d>=from&&d<=to;
            bool Range(double a,double b)=>Fits(a,0,duration)&&Fits(b,a+.499999,duration+.000001);
            if(!Fits(e.OriginalDelayMs,-10000,10000)||!Fits(e.OriginalGain,0,1.5)||!Range(e.Left,e.Right)||!Fits(doc.Position,0,duration)||!Fits(doc.Zoom,0,1)||!Fits(doc.Offset,0,duration)
                ||e.Ranges.Length>500||e.Library.Length>500||e.Layers.Length>200||e.Markers.Length>2000||
                e.Markers.Any(n=>n<0||n>duration)||e.Ranges.Any(r=>!Range(r.Start,r.End)))
                throw new InvalidDataException("工程的时间或素材数量异常。");
            foreach(var part in e.Layers){
                if((part.File==CaptionBook.Id)!=(part.Book!=null))throw new InvalidDataException("字幕轨格式异常。");
                part.Book?.Validate();
            }
            foreach(var p in e.Layers)
                if(!Fits(p.Gain,0,1.5) || !Fits(p.SoundIn,0,TimeSpan.MaxValue.TotalSeconds) || (p.File==ClipLayer.ZoomId&&(!Fits(p.Width,.33,.95)||!Fits(p.X,0,1)||!Fits(p.Y,0,1)||p.End<=p.Start)) || (p.ToX.HasValue!=p.ToY.HasValue) || (p.ToX.HasValue && (!Fits(p.ToX.Value,0,1)||!Fits(p.ToY!.Value,0,1)||p.End<=p.Start)) || !Fits(p.Width,.000001,1)||!Fits(p.X,-1,1)||!Fits(p.Y,-1,1)||!Fits(p.Start,0,duration)||
                    !(p.End==0||Fits(p.End,p.Start,duration)))throw new InvalidDataException("图层位置或时间无效。");
            if(e.Layers.Count(p=>p.File==ClipLayer.ZoomId)>1)throw new InvalidDataException("仅支持一条放大轨道。");
            foreach(var path in e.Library.Concat(e.Layers.Select(x=>x.File)).Distinct(StringComparer.OrdinalIgnoreCase)){
                if(path==ClipLayer.ZoomId||path==CaptionBook.Id){
                    if(e.Library.Contains(path))throw new InvalidDataException("内置效果不能作为文件导入。");
                    e.Assets[path]=new Asset(new ClipLayer{FileName=path},false);continue;
                }
                ValidatePath(path);
                if(!File.Exists(path))throw new FileNotFoundException("找不到素材 "+path);
                e.Assets[path]=new Asset(ClipLayer.Read(path));
            }
            foreach(var p in e.Layers)
                if(p.SoundIn>0 && p.SoundIn>=e.Assets[p.File].Data.SoundLength)
                    throw new InvalidDataException("音频起点超出文件时长。");
        }
        async void Restore(Project doc){
            int req=revision;var duration=source.Duration;
            projectBusy=true;Clips.IsEnabled=false;
            try{
                if(source.Path!=doc.Video)throw new InvalidDataException("工程与视频不符。");
                await Task.Run(()=>Prepare(doc,duration));
                if(req!=revision||editSession==null)return;
                if(!doc.Template && !string.IsNullOrEmpty(doc.Cover)){
                    using var stream=new MemoryStream(Convert.FromBase64String(doc.Cover));
                    var image=new BitmapImage();image.BeginInit();image.StreamSource=stream;image.CacheOption=BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth=1280;image.EndInit();SetCover(image);
                }
                ProMode.IsChecked=doc.Pro;EasyMode.IsChecked=!doc.Pro;ApplyTools();
                ApplyEdits(doc.Edit);
                ClipTitle.Text=doc.Title;ClipDescription.Text=doc.Intro;ClipTags.Text=doc.Tags;ClipSource.Text=doc.Origin;
                ExactFrames.IsChecked=doc.Exact;WithComments.IsChecked=doc.Comments;
                UseClipPlan.IsChecked=doc.Template;ChangeClipCover(this,new RoutedEventArgs());
                AuthorizePost.IsChecked=false;RetryPost.IsChecked=false;SaveMode.IsChecked=true;ModeClick(this,new RoutedEventArgs());
                if(doc.Comments)CommentsClick(this,new RoutedEventArgs());
                Zoom.Value=doc.Zoom;Pan.Value=doc.Offset;previewPlayer?.SetPause(true);Seek(doc.Position);
                current=Capture();savedFields=Fields();Changed();
                SaveState.Text="已恢复";ClipHint.Text="已恢复剪辑。投稿前请重新核对并授权。";
            }catch(Exception ex){
                if(req==revision){draftFile=null;SaveState.Text="恢复失败";ClipHint.Text=ex.Message+" 原草稿保留，请用工程另存。";}
            }finally{if(req==revision){projectBusy=false;Clips.IsEnabled=true;}}
        }
        void SaveProject(){
            if(!CommitOpenCue())return;
            if(projectBusy||exporting)return;
            if(!editingLocal||current==null){ClipHint.Text="工程保存需要本地原视频，直播请先保存录播。";return;}
            var dialog=new Microsoft.Win32.SaveFileDialog{Filter="KiraKira 剪辑工程|*.kkclip",DefaultExt=".kkclip",FileName=Path.GetFileNameWithoutExtension(source.Path)+".kkclip"};
            if(dialog.ShowDialog()!=true)return;
            try{
                if(!dialog.FileName.EndsWith(".kkclip",StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 .kkclip 扩展名。");
                Checkpoint();WriteProject(dialog.FileName);ClipHint.Text="已保存工程，请保留原视频和素材。";
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void OpenProject(){
            if(projectBusy||exporting||editSession==null)return;
            var dialog=new Microsoft.Win32.OpenFileDialog{Filter="KiraKira 剪辑工程|*.kkclip"};
            if(dialog.ShowDialog()!=true)return;
            LoadDocument(dialog.FileName);
        }
        void ProjectMenu(object sender,RoutedEventArgs e){
            var menu=new ContextMenu{PlacementTarget=ProjectButton,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            void Add(string label,Action action,bool enabled=true){
                var item=new MenuItem{Header=label,IsEnabled=enabled};
                item.Click+=(_,__)=>action();menu.Items.Add(item);
            }
            Add("最近草稿…",()=>_=RecentDraftsAsync(),editingLocal&&songEdit==null);
            Add("打开剪辑工程…",OpenProject,editingLocal&&songEdit==null);
            Add("另存工程…    Ctrl+S",SaveProject,editingLocal&&current!=null);
            Add("恢复默认布局",()=>{sideWidth=libraryWidth=null;extraHeight=0;LayoutEditor();ApplyTools();SaveWorkspace();});
            Add("设置剪辑快捷键…",CustomizeKeys);
            menu.IsOpen=true;
        }
    }
}
