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
            [JsonProperty(NullValueHandling=NullValueHandling.Ignore)]
            public ClipLayer.MotionKey[]? Motion;
            public double[]? PathX,PathY;
            public double Angle,EndAngle,EndScale=1,MaskAspect=1;
            public double Gain=.65,SoundIn;
            public bool Soften,Pinned;
            [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)] public int StackMove;
            public double FadeSeconds=.4,Curve=1;
            [JsonProperty(NullValueHandling=NullValueHandling.Ignore)] public double? FadeOutSeconds;
            [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)] public bool Hidden;
            [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)]
            public bool Ease;
            public double RestoreGain=.65;
            public CaptionBook? Book;
            public Placement(){}
            public Placement(ClipLayer item){
                FadeOutSeconds=item.FadeOutSeconds;StackMove=item.StackMove;FadeSeconds=item.FadeSeconds;Curve=item.Curve;Ease=item.Ease;Motion=item.Motion.Length>0?item.Motion:null;
                PathX=item.PathX;PathY=item.PathY;Angle=item.Angle;EndAngle=item.EndAngle;EndScale=item.EndScale;if(item.Mask)MaskAspect=item.Aspect;
                Hidden=!item.Included;Pinned=item.Pinned;RestoreGain=item.RestoreGain;Book=item.Book;Gain=item.Gain;SoundIn=item.SoundIn;Soften=item.Soften;File=item.FileName;ToX=item.ToX;ToY=item.ToY;X=item.X;Y=item.Y;Width=item.Width;Start=item.Start;End=item.End;
            }
            public ClipLayer Place(Asset asset){
                var item=asset.Data.Copy();
                item.FadeOutSeconds=FadeOutSeconds;item.StackMove=Math.Sign(StackMove);item.FadeSeconds=FadeSeconds;item.Curve=Curve;item.Ease=Ease;item.Motion=Motion??Array.Empty<ClipLayer.MotionKey>();
                item.PathX=PathX;item.PathY=PathY;item.Angle=Angle;item.EndAngle=EndAngle;item.EndScale=EndScale;if(item.Mask)item.Aspect=MaskAspect;
                item.Book=Book;
                if(Book!=null)item.Ass=Book.Ass();
                item.Hidden=Hidden&&!item.Mask;item.Pinned=Pinned;item.RestoreGain=RestoreGain;item.Gain=Gain;item.SoundIn=SoundIn;item.Soften=Soften;item.ToX=ToX;item.ToY=ToY;item.X=X;item.Y=Y;item.Width=Width;item.Start=Start;item.End=End;
                return item;
            }
        }
        sealed class Edits {
            public double Left,Right;
            public bool Join,Fade,Boost,Level,Vertical,Follow;
            public CameraPath? Camera;
            public bool Duck;
            public int Channel;
            public double OriginalGain=1;
            public int OriginalDelayMs;
            public ChatOptions Chat=new();
            public string[] Library=Array.Empty<string>();
            public Placement[] Layers=Array.Empty<Placement>();
            public Segment[] Ranges=Array.Empty<Segment>();
            public System.Collections.Generic.Dictionary<int,string>? Notes;
            public int[] Markers=Array.Empty<int>();
            public int Selected=-1,Active=-1;
            [JsonIgnore] public Dictionary<string,Asset> Assets=new(StringComparer.OrdinalIgnoreCase);
            [JsonIgnore] public string Signature="";
            [JsonIgnore] public long HistoryBytes;
        }
        sealed class Project {
            public bool Portable;
            public int Version;
            public string Video="",Title="",Intro="",Tags="",Origin="";
            public long Bytes,Modified;
            public bool Exact,Comments,Pro,Template;
            public CoverPlan? Design;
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
                Left=left,Right=right,Duck=DuckMusic.IsChecked==true,Channel=SourceChannel.SelectedIndex,OriginalGain=OriginalVolume.Value/100,OriginalDelayMs=originalDelayMs,Vertical=Portrait.IsChecked==true,Follow=FollowPortrait.IsChecked==true,Camera=cameraPath,Boost=BoostSpeech.IsChecked==true,Level=LevelAudio.IsChecked==true,Chat=ChatState(),Join=Joining,Fade=Joining&&FadeParts.IsChecked==true,Active=LayerList.SelectedIndex,Selected=Segments.SelectedIndex,
                Library=Library.Items.Cast<Asset>().Select(a=>a.PathName).ToArray(),
                Layers=LayerList.Items.Cast<ClipLayer>().Select(l=>new Placement(l)).ToArray(),
                Ranges=Segments.Items.Cast<Segment>().Select(r=>new Segment{Start=r.Start,End=r.End}).ToArray(),
                Notes=moments.Where(m=>m.Manual&&m.Note!="").GroupBy(m=>m.Second).ToDictionary(g=>g.Key,g=>g.First().Note),
                Markers=moments.Where(m=>m.Manual).Select(m=>m.Second).OrderBy(s=>s).ToArray()
            };
            foreach(Asset a in Library.Items)e.Assets[a.PathName]=a;
            foreach(ClipLayer layer in LayerList.Items){
                if(e.Assets.ContainsKey(layer.FileName))continue;
                if(current!=null && current.Assets.TryGetValue(layer.FileName,out var asset))e.Assets[layer.FileName]=asset;
                else e.Assets[layer.FileName]=new Asset(layer.Copy(),false);
            }
            // Hash the serialized state as it streams out instead of holding another
            // full copy of every caption and image reference in every undo entry.
            using(var digest=System.Security.Cryptography.SHA256.Create())
            using(var pipe=new System.Security.Cryptography.CryptoStream(Stream.Null,digest,System.Security.Cryptography.CryptoStreamMode.Write))
            using(var writer=new StreamWriter(pipe,new System.Text.UTF8Encoding(false),4096,true)){
                JsonSerializer.CreateDefault().Serialize(writer,new{e.Left,e.Right,e.Join,e.Fade,e.Vertical,e.Follow,e.Camera,e.Boost,e.Level,e.Duck,e.Channel,e.OriginalGain,e.OriginalDelayMs,e.Chat,e.Library,e.Layers,e.Ranges,e.Markers,e.Notes});
                writer.Flush();pipe.FlushFinalBlock();
                e.Signature=Convert.ToBase64String(digest.Hash);
            }
            e.HistoryBytes=512L+e.Ranges.Length*48L+e.Markers.Length*8L+e.Library.Sum(x=>2L*x.Length)
                +LayerList.Items.Cast<ClipLayer>().Sum(l=>512L+l.Ass.Length*2L+(l.Book?.Lines.Sum(c=>128L+2L*c.Text.Length)??0)+(l.PathX?.Length??0)*16L+l.Motion.Length*64L);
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
                while(back.Count>50 || (back.Count>1 && back.Sum(x=>x.HistoryBytes)>16000000))back.RemoveAt(0);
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
            FollowPortrait.IsChecked=edit.Follow;Portrait.IsChecked=edit.Vertical;
            RestoreCamera(edit.Camera);
            SourceChannel.SelectedIndex=edit.Channel;DuckMusic.IsChecked=edit.Duck;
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
            foreach(var time in edit.Markers)moments.Add(new Moment{Manual=true,Second=time,Note=edit.Notes!=null&&edit.Notes.TryGetValue(time,out var value)?value:""});
            RefreshMoments();
            left=edit.Left;right=edit.Right;Bounds();RangeMessage();
        }
        void BeginProject(){
            templateText=null;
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
                Design=songEdit==null?templateDesign:null,Template=UseClipPlan.IsChecked==true};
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
            // Old v1 exports sometimes use null for optional arrays and fields.
            // Never guess the source, timeline range, or version.
            var edit=doc.Edit;
            edit.Chat??=new ChatOptions();
            edit.Library??=Array.Empty<string>();edit.Ranges??=Array.Empty<Segment>();
            edit.Layers??=Array.Empty<Placement>();edit.Markers??=Array.Empty<int>();
            doc.Intro??="";doc.Title??="";doc.Tags??="";doc.Origin??="";
            if(edit.Layers.Any(p=>p==null)||edit.Ranges.Any(r=>r==null)||edit.Library.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("工程中有损坏的图层、片段或素材，请尝试上一份草稿。");
            if(doc.Portable){
                string Local(string value){
                    string name=Path.GetFileName(value);
                    if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[0-9]{3}-[^:\\/]+\z"))throw new InvalidDataException("工程包文件名不正确。");
                    return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,name);
                }
                doc.Video=Local(doc.Video);
                doc.Edit.Library=doc.Edit.Library.Select(Local).ToArray();
                foreach(var layer in doc.Edit.Layers)
                    if(layer.File!=ClipLayer.ZoomId&&layer.File!=ClipLayer.MaskId&&layer.File!=CaptionBook.Id)layer.File=Local(layer.File);
            }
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
        static bool Fits(double d,double from,double to)=>d>=from&&d<=to;
        static void Prepare(Project doc,double duration){
            CheckDesign(doc.Design);
            var e=doc.Edit;
            e.Camera?.Validate(duration);
            (e.Chat??throw new InvalidDataException("弹幕设置缺失。")).Validate();
            if(doc.Title==null||doc.Intro==null||doc.Tags==null||doc.Origin==null||
                doc.Title.Length>80||doc.Intro.Length>2000||doc.Tags.Length>4096||doc.Origin.Length>200)
                throw new InvalidDataException("工程中的投稿资料格式异常。");
            bool Range(double a,double b)=>Fits(a,0,duration)&&Fits(b,a+.499999,duration+.000001);
            if(e.Channel<0||e.Channel>4||!Fits(e.OriginalDelayMs,-10000,10000)||!Fits(e.OriginalGain,0,1.5)||!Range(e.Left,e.Right)||!Fits(doc.Position,0,duration)||!Fits(doc.Zoom,0,1)||!Fits(doc.Offset,0,duration)
                ||e.Ranges.Length>500||e.Library.Length>500||e.Layers.Length>200||e.Markers.Length>2000||e.Notes?.Count>2000||e.Notes?.Values.Any(x=>x==null||x.Length>140)==true||
                e.Markers.Any(n=>n<0||n>duration)||e.Ranges.Any(r=>!Range(r.Start,r.End)))
                throw new InvalidDataException("工程的时间或素材数量异常。");
            foreach(var part in e.Layers){
                if((part.File==CaptionBook.Id)!=(part.Book!=null))throw new InvalidDataException("字幕轨格式异常。");
                part.Book?.Validate();
                if(!Fits(part.Curve,.25,4)||!Fits(part.FadeSeconds,.05,5)||!Fits(part.FadeOutSeconds??.4,.05,5))throw new InvalidDataException("关键帧或淡入时间超出范围。");
                if(part.Motion!=null){
                    if(part.Motion.Length>12||(!part.ToX.HasValue&&part.File!=ClipLayer.ZoomId&&!ClipLayer.IsSound(part.File))||part.PathX!=null||part.Book!=null||
                       part.File==ClipLayer.MaskId||part.End<=part.Start)
                        throw new InvalidDataException("图层关键帧轨道无效。");
                    double previous=0;
                    foreach(var key in part.Motion){
                        if(key==null||!Fits(key.When,previous+.0001,.9999)||!Fits(key.X,0,1)||!Fits(key.Y,0,1)||
                           !Fits(key.Angle,-720,720)||!Fits(key.Scale,ClipLayer.IsSound(part.File)?0:.1,ClipLayer.IsSound(part.File)?1.5:3))throw new InvalidDataException("图层关键帧参数无效。");
                        previous=key.When;
                    }
                }
                if((part.PathX==null)!=(part.PathY==null)||part.PathX!=null&&(!part.ToX.HasValue||
                    part.PathX.Length<2||part.PathX.Length>50||part.PathX.Length!=part.PathY!.Length||
                    part.PathX.Concat(part.PathY).Any(v=>!Fits(v,0,1))))throw new InvalidDataException("跟踪路径不正确。");
            }
            foreach(var p in e.Layers)
                if(!Fits(p.Angle,-720,720)||!Fits(p.EndAngle,-720,720)||!Fits(p.EndScale,.1,3)||!Fits(p.MaskAspect,.2,10)||!Fits(p.RestoreGain,0,1.5)||!Fits(p.Gain,0,1.5) || !Fits(p.SoundIn,0,TimeSpan.MaxValue.TotalSeconds) || (p.File==ClipLayer.ZoomId&&(!Fits(p.Width,.33,.95)||!Fits(p.X,0,1)||!Fits(p.Y,0,1)||p.End<=p.Start)) || (p.ToX.HasValue!=p.ToY.HasValue) || (p.ToX.HasValue && (!Fits(p.ToX.Value,0,1)||!Fits(p.ToY!.Value,0,1)||p.End<=p.Start)) || !Fits(p.Width,.000001,1)||!Fits(p.X,-1,1)||!Fits(p.Y,-1,1)||!Fits(p.Start,0,duration)||
                    !(p.End==0||Fits(p.End,p.Start,duration)))throw new InvalidDataException("图层位置或时间无效。");
            if(e.Layers.Count(p=>p.File==ClipLayer.ZoomId)>1)throw new InvalidDataException("仅支持一条放大轨道。");
            foreach(var path in e.Library.Concat(e.Layers.Select(x=>x.File)).Distinct(StringComparer.OrdinalIgnoreCase)){
                if(path==ClipLayer.MaskId||path==ClipLayer.ZoomId||path==CaptionBook.Id){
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
                templateDesign=songEdit==null?doc.Design:null;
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
                Checkpoint();WriteProject(dialog.FileName);ShowEditSuccess("已保存工程，请保留原视频和素材。");
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void OpenProject(){
            if(projectBusy||exporting||editSession==null)return;
            var dialog=new Microsoft.Win32.OpenFileDialog{Filter="KiraKira 剪辑工程|*.kkclip"};
            if(dialog.ShowDialog()!=true)return;
            LoadDocument(dialog.FileName);
        }
        sealed class WorkspaceTemplate{
            public string Host="";
            public bool Duck;public int Channel;
            public string Name="";
            public double? Side,Library;
            public double Height,Volume;
            public bool Pro,Exact,Portrait,Boost,Level,Cover;
            public CoverPlan? Design;
            public TextPreset? Text;
            public ChatOptions Chat=new();
            public override string ToString()=>Name;
        }
        TextPreset? templateText;
        CoverPlan? templateDesign;
        static void CheckDesign(CoverPlan? value){
            if(value==null)return;
            if(value.Mode<0||value.Mode>=CoverPlan.Choices.Length||value.Align<0||value.Align>3||
               value.Head==null||value.Byline==null||value.Head.Length>300||value.Byline.Length>300||
               value.Accent==null||value.Accent.Length>24||value.Asset==null||
               (value.Asset!=""&&!System.Text.RegularExpressions.Regex.IsMatch(value.Asset,@"\A[0-9a-fA-F]{32}\.png\z")))
                throw new InvalidDataException("工程封面设置无效，请重新选择模板。");
        }
        CoverPlan ProjectDesign(){
            if(songEdit!=null)return CoverPlan.Load(CoverScope.Song);
            if(templateDesign==null)return CoverPlan.Load(CoverScope.Clip);
            CheckDesign(templateDesign);
            var copy=JsonConvert.DeserializeObject<CoverPlan>(JsonConvert.SerializeObject(templateDesign))!;
            if(copy.Mode>=3&&!File.Exists(copy.Artwork))throw new InvalidDataException("封面底图已移动，请重新编辑封面模板。");
            return copy;
        }
        static void ApplyTemplateText(CaptionBook b,TextPreset p){
            b.Size=p.Size;b.Font=p.Font;b.Style=p.Style;b.BaseInk=p.Ink;b.Outline=p.Outline;
            b.Highlight=p.Highlight;b.Colors=p.Colors;b.Names=p.Names;b.Validate();
        }
        void WorkspaceTemplates(bool save){
            if(exporting||projectBusy||!CommitOpenCue())return;
            try{
                var file=Path.Combine(Path.GetDirectoryName(SettingsFile)!,"clip-templates.json");
                var items=File.Exists(file)?JsonConvert.DeserializeObject<List<WorkspaceTemplate>>(File.ReadAllText(file)):null;
                items??=new List<WorkspaceTemplate>();
                var panel=new StackPanel();
                string host=(selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString()??"").Trim();
                string nick=(selectedFile?.Anchor??_selectedRoom?.Name??"").Trim();
                if(host=="0")host="";
                if(host.Length==0&&nick!="本地"&&nick.Length>0)host="name:"+nick;
                var match=host.Length>0?items.FirstOrDefault(x=>x.Host==host):null;
                var names=new ComboBox{IsEditable=save,ItemsSource=items,SelectedIndex=save?-1:Math.Max(0,items.IndexOf(match!))};
                panel.Children.Add(names);
                var bindHost=new CheckBox{Content="用作本主播的首选模板 · "+(nick.Length>0?nick:host),IsChecked=match!=null,
                    Visibility=save&&host.Length>0?Visibility.Visible:Visibility.Collapsed,Margin=new Thickness(0,8,0,0)};
                panel.Children.Add(bindHost);
                if(save&&match!=null)names.Text=match.Name;
                if(!save&&match!=null)panel.Children.Add(new TextBlock{Text="已选中该主播的首选模板，点击应用后生效。",TextWrapping=TextWrapping.Wrap});
                var layer=LayerList.SelectedItem as ClipLayer;
                if(layer?.Book==null)layer=LayerList.Items.Cast<ClipLayer>().FirstOrDefault(l=>l.Book!=null);
                panel.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0),
                    Text=(save?"输入名称，同名会更新。":"应用到本工程。")+"包含布局、弹幕、声音、竖屏、精确剪切和自动封面设计。底图引用本机素材，不保存账号、原片、台词或投稿授权。"+(layer!=null?"字幕样式取当前或第一条对白轨。":"加载的字幕样式用于新识别的对白。")});
                if(!save&&items.Count==0){ClipHint.Text="先保存一份工程模板。";return;}
                if(!EditorDialog(save?"保存工程模板":"套用工程模板",panel,save?"保存":"应用"))return;
                if(save){
                    string key=names.Text.Trim();
                    if(key.Length<1||key.Length>40){ClipHint.Text="请输入 1～40 字的模板名。";return;}
                    var chat=ChatState();chat.Hidden=Array.Empty<string>();
                    var preset=templateText;
                    if(layer?.Book is CaptionBook b)preset=new TextPreset{Font=b.Font,Size=b.Size,Style=b.Style,Ink=b.BaseInk,Outline=b.Outline,
                        Names=b.Names,Colors=b.Colors,Highlight=b.Highlight,X=layer.X,Y=layer.Y};
                    var previous=items.FirstOrDefault(x=>x.Name==key);
                    if(previous!=null && previous.Host!="" && previous.Host!=host){
                        ClipHint.Text="该名称已绑定其他主播，请换一个模板名。";return;
                    }
                    if(bindHost.IsChecked==true&&match!=null)match.Host="";
                    items.RemoveAll(t=>t.Name==key);
                    items.Insert(0,new WorkspaceTemplate{Name=key,Host=bindHost.IsChecked==true?host:"",Side=sideWidth,Library=libraryWidth,Height=extraHeight,
                        Volume=OriginalVolume.Value,Pro=ProMode.IsChecked==true,Exact=ExactFrames.IsChecked==true,Portrait=Portrait.IsChecked==true,
                        Duck=DuckMusic.IsChecked==true,Channel=SourceChannel.SelectedIndex,Boost=BoostSpeech.IsChecked==true,Level=LevelAudio.IsChecked==true,Cover=UseClipPlan.IsChecked==true,Design=UseClipPlan.IsChecked==true?ProjectDesign():null,Chat=chat,Text=preset});
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(file,JsonConvert.SerializeObject(items));
                    ShowEditSuccess("已保存工程模板「"+key+"」。");return;
                }
                if(names.SelectedItem is not WorkspaceTemplate chosen)return;
                chosen.Chat.Validate();CheckDesign(chosen.Design);
                if(!Fits(chosen.Height,0,160)||!Fits(chosen.Volume,0,150)||!Fits(chosen.Side??300,220,500)||!Fits(chosen.Library??200,156,400))
                    throw new InvalidDataException("模板参数超出范围。");
                var next=layer?.Book?.Copy()??new CaptionBook{Lines=new[]{new CaptionBook.Cue{End=1,Text="预览"}}};
                if(chosen.Text!=null){
                    ApplyTemplateText(next,chosen.Text);
                    if(!Fits(chosen.Text.X,-1,1)||!Fits(chosen.Text.Y,-1,1))throw new InvalidDataException("模板字幕位置无效。");
                }
                Checkpoint();StopAudioSample();
                templateText=chosen.Text;templateDesign=chosen.Design;coverGeneration++;
                if(templateText!=null&&layer!=null){
                    if(!layer.Pinned){layer.X=templateText.X;layer.Y=templateText.Y;}
                    layer.Book=next;layer.Ass=next.Ass();Layers.Refresh(layer);if(layer==cueLayer)ShowCues(cueIndex);
                }
                sideWidth=chosen.Side;libraryWidth=chosen.Library;extraHeight=chosen.Height;
                ProMode.IsChecked=chosen.Pro;EasyMode.IsChecked=!chosen.Pro;
                OriginalVolume.Value=chosen.Volume;ExactFrames.IsChecked=chosen.Exact;
                FollowPortrait.IsChecked=false;Portrait.IsChecked=chosen.Portrait;RestoreCamera(null);
                DuckMusic.IsChecked=chosen.Duck;SourceChannel.SelectedIndex=Math.Max(0,Math.Min(4,chosen.Channel));BoostSpeech.IsChecked=chosen.Boost;LevelAudio.IsChecked=chosen.Level;
                UseClipPlan.IsChecked=chosen.Cover;ChangeClipCover(this,new RoutedEventArgs());
                chosen.Chat.Hidden=removedChat.ToArray();SetChatState(chosen.Chat);
                LayoutEditor();ApplyTools();SaveWorkspace();Checkpoint();
                ClipHint.Text="已套用「"+chosen.Name+"」，请核对字幕和封面。";
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void ProjectMenu(object sender,RoutedEventArgs e){
            var menu=new ContextMenu{PlacementTarget=ProjectButton,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            void Add(string label,Action action,bool enabled=true){
                var item=new MenuItem{Header=label,IsEnabled=enabled};
                item.Click+=(_,__)=>action();menu.Items.Add(item);
            }
            bool canSample=editingLocal&&current!=null&&!source.Dvr;
            var samples=new MenuItem{Header="生成效果样片",IsEnabled=canSample};
            void Sample(string label,int mode,bool enabled=true){
                var choice=new MenuItem{Header=label,IsEnabled=enabled};
                choice.Click+=(_,__)=>SampleCut(mode);samples.Items.Add(choice);
            }
            Sample("播放头附近",1);Sample("选段开头",0);Sample("选段结尾",2);
            Sample("选中段与下一段接缝",3,Joining);menu.Items.Add(samples);
            Add("批量截取原画…",SaveStillFrames,canSample);
            Add("跨视频混剪与转场…",MultiVideo);
            Add("把选段放入混剪条",()=>TakeRange(this,new RoutedEventArgs()),canSample&&songEdit==null);
            Add("打包工程及素材…",PackProject,editingLocal&&current!=null&&!source.Dvr);
            Add("跨录播搜台词…",()=>_=FindAcrossAsync(),editingLocal&&songEdit==null);
            Add("最近草稿…",()=>_=RecentDraftsAsync(),editingLocal&&songEdit==null);
            Add("打开剪辑工程…",OpenProject,editingLocal&&songEdit==null);
            Add("另存工程…    Ctrl+S",SaveProject,editingLocal&&current!=null);
            Add("保存工程模板…",()=>WorkspaceTemplates(true),editingLocal&&songEdit==null);
            Add("套用工程模板…",()=>WorkspaceTemplates(false),editingLocal&&songEdit==null);
            Add("重置导出选项",()=>{
                if(!EditorDialog("恢复本地导出",new TextBlock{Text="恢复原画幅、关闭定时投稿和后台导出。保留片段、字幕、贴纸和投稿文案。",TextWrapping=TextWrapping.Wrap},"恢复"))return;
                SaveMode.IsChecked=true;RunBehind.IsChecked=SchedulePost.IsChecked=Portrait.IsChecked=FollowPortrait.IsChecked=false;
                ScheduleFields.Visibility=Visibility.Collapsed;
                ExactFrames.IsChecked=ProMode.IsChecked!=true;PortraitChange(this,new RoutedEventArgs());ModeClick(this,new RoutedEventArgs());
            });
            LayoutOptions(menu);
            Add("恢复默认布局",()=>{hideInspector=hideLibrary=false;sideWidth=libraryWidth=null;extraHeight=0;LayoutEditor();ApplyTools();SaveWorkspace();});
            Add("设置剪辑快捷键…",CustomizeKeys);
            Add("自定义常用工具…",CustomizeTools);
            Add("直播收藏…",OpenLiveNotes,editingLocal&&source.Duration>0&&songEdit==null);
            Add("主播工作区…",ChooseLibrary,source.Duration>0);
            Add("按台词剪辑…",SelectLines,source.Duration>0&&songEdit==null);
            Add("按说话人选段…",SelectSpeakerCuts,source.Duration>0&&songEdit==null);
            Add("字幕隐私检查…",PrivacyCheck,source.Duration>0);
            Add(scanningQr==null?"检查选段二维码…":"取消二维码检查",CheckFrames,canSample||scanningQr!=null);
            var check=new MenuItem{Header="本地导出后抽查成片",IsCheckable=true,IsChecked=auditOutput,
                ToolTip="每个新导出的本地片段抽查首、中、尾。不会修改或删除成片。"};
            check.Click+=(_,__)=>{auditOutput=check.IsChecked;SaveWorkspace();};menu.Items.Add(check);
            menu.IsOpen=true;
        }
    }
}
