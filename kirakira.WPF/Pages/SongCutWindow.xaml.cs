using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using kirakira.WPF.Services;
using kirakira.Core;
using Microsoft.Win32;

namespace kirakira.WPF.Pages
{
    public sealed class ToolboxSongsPage : Page
    {
        public ToolboxSongsPage(){Content=new SongCutPanel();}
    }
    public partial class SongCutPanel : UserControl
    {
        readonly DispatcherTimer pulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(650)};
        CancellationTokenSource work,watch,scanWork;
        PreviewStream stream;
        LibVLCSharp.Shared.MediaPlayer preview=>stream?.Player;
        int rate=1;
        readonly DispatcherTimer seekDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(220)};
        double previewStart;
        string scanSource="";
        string room="",stamp="",key="",confirmed="";
        bool playing,setting;
        SongCut selected;
        int shown=-1;
        internal event Action ReturnRequested;
        public SongCutPanel(){
            InitializeComponent();
            subtitlePulse.Tick+=CaptionTick;
            draftDelay.Tick+=(_,__)=>{draftDelay.Stop();SaveInputs();};
            foreach(var box in new[]{Track,Performers,Begin,Finish,RoleText})box.TextChanged+=DraftChanged;
            KeepCaptions.Click+=DraftChanged;Kind.SelectionChanged+=DraftChanged;
            SongLayers.Error=message=>Status.Text=message;
            seekDelay.Tick+=(s,e)=>{seekDelay.Stop();RestartPreview();};
            Loaded+=(s,e)=>SyncSongs();
            Kind.ItemsSource=new[]{"待确认","翻唱","翻跳","唱跳","演唱","舞蹈"};
            Online.IsChecked=VideoCompressSettings.Current.PerformancesOnline;
            Loaded+=(s,e)=>{Tick();pulse.Start();};
            Unloaded+=(s,e)=>{SaveInputs();seekDelay.Stop();pulse.Stop();ClosePreview();playing=false;Play.Content="播放";if(room!="")watch?.Cancel();};
            SizeChanged+=(s,e)=>ArrangeView();
            pulse.Tick+=(s,e)=>{if(IsVisible&&Window.GetWindow(this)?.WindowState!=WindowState.Minimized)Tick();};
            Performers.TextChanged+=(s,e)=>InvalidateReview();
            RoleText.TextChanged+=(s,e)=>InvalidateReview();
            KeepCaptions.Click+=(s,e)=>{InvalidateReview();UpdateCaptions();RestartPreview();};
            Track.TextChanged+=(s,e)=>{InvalidateReview();if(!binding && selected!=null)DraftFor(selected).Candidate=null;};
            Kind.SelectionChanged+=(s,e)=>{InvalidateReview();if(!binding)UpdateCaptions();};
            Begin.TextChanged+=(s,e)=>RangeChanged();
            Finish.TextChanged+=(s,e)=>RangeChanged();
            AcoustBox.Password=SongCut.ReadAppKey();
            LiveState.Text="选择录播开始识别，也可以在这里复核直播切片。";
        }
        private void SyncSongs(){
            DetectSongs.IsChecked=VideoCompressSettings.Current.AutoPerformances;
            PostSongs.IsChecked=VideoCompressSettings.Current.PublishPerformances;
            PostSongs.IsEnabled=DetectSongs.IsChecked==true;
            SavedScan.IsChecked=VideoCompressSettings.Current.ScanSavedPerformances;
            SavedScan.IsEnabled=DetectSongs.IsChecked==true;
        }
        private void ChangeSongs(object sender,RoutedEventArgs e){
            var options=VideoCompressSettings.Current;
            options.AutoPerformances=DetectSongs.IsChecked==true;
            options.ScanSavedPerformances=options.AutoPerformances && SavedScan.IsChecked==true;
            options.PerformancesOnline=Online.IsChecked==true;
            options.PublishPerformances=options.AutoPerformances && PostSongs.IsChecked==true;
            VideoCompressSettings.Save();
            SyncSongs();
        }
        void RunSaved(object sender,RoutedEventArgs e){
            if(!RecordingModeSettings.AutoRecordEnabled || !Directory.Exists(RecordingModeSettings.RecordingDirectory)){
                Status.Text="请先启用录制模式并设置录播目录";return;
            }
            if(!SongCut.SavedEnabled){Status.Text="请先开启自动识别歌舞和启动时分析留存录播";return;}
            SongCut.ScanSaved(RecordingModeSettings.RecordingDirectory);
        }
        async void ApplyRoles(object sender,RoutedEventArgs e){
            var c=selected;string text=RoleText.Text,cast=SongCut.NormalizeCast(Performers.Text);
            if(c==null||!c.Ready||c.Processing)return;
            ClosePreview();
            await Busy(async ct=>{c.Cast=cast;await Task.Run(()=>c.SetRoles(text,ct),ct);c.PersistCard();});
        }
        void ArrangeView(){
            bool open=selected!=null;
            double available=Math.Max(160,ActualWidth-50);
            int columns=Math.Max(1,(int)(available/260));
            double width=Math.Max(120,Math.Min(408,Math.Floor(available/columns)-30));
            Candidates.Tag=new Size(width,Math.Round(width*9/16));
            FitPreview();
            Grid.SetColumn(Details,0);
            DetailWidth.Width=new GridLength(0);
            Layout.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);
            Browse.Visibility=open?Visibility.Collapsed:Visibility.Visible;
            Details.Visibility=open?Visibility.Visible:Visibility.Collapsed;
            bool wide=available>=810;
            SongEditWidth.Width=new GridLength(wide?Math.Min(425,available*.4):0);
            FilterPending.Visibility=open?Visibility.Collapsed:Visibility.Visible;
            Details.VerticalScrollBarVisibility=wide?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
            DetailRow.Height=wide?new GridLength(1,GridUnitType.Star):GridLength.Auto;
            PreviewScroll.VerticalScrollBarVisibility=EditScroll.VerticalScrollBarVisibility=
                wide?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
            Grid.SetColumn(EditScroll,wide?1:0);
            Grid.SetRow(EditScroll,wide?0:1);
            EditScroll.Margin=wide?new Thickness(10,0,0,0):new Thickness(0,10,0,0);
            ToList.Visibility=Visibility.Visible;
        }
        internal void OnlyPending(){FilterPending.IsChecked=true;Tick();}
        void ShowAllClick(object s,RoutedEventArgs e){FilterPending.IsChecked=false;Tick();}
        void FilterClick(object s,RoutedEventArgs e)=>Tick();
        void SongHelp(object sender,RoutedEventArgs e)=>kirakira.WPF.Controls.TutorialDialog.Topic(this,"按歌词选段");
        void NextReview(object sender,RoutedEventArgs e){
            if(work!=null)return;
            var cards=Candidates.Items.OfType<SongCut>().ToList();
            int current=cards.IndexOf(selected);
            var next=cards.Skip(current+1).Concat(cards.Take(Math.Max(0,current)))
                .FirstOrDefault(c=>c.Pending&&!c.Processing);
            if(next==null){Status.Text="暂无其他可复核的片段。";return;}
            SaveInputs();Candidates.SelectedItem=next;Candidates.ScrollIntoView(next);
        }
        void Tick(){
            if(room=="" && SongCut.BatchState!="" && scanWork==null && scanSource=="")LiveState.Text=SongCut.BatchState;
            var available=SongCut.Board.Values.Where(c=>!c.Ignored && (room==""||SongCut.Room(c.Source)==room)).ToArray();
            NextSong.IsEnabled=work==null&&available.Any(c=>c.Pending&&!c.Processing&&c!=selected);
            SongSummary.Text=available.Length==0?"":$"共 {available.Length} 段 · 处理中 {available.Count(c=>c.Processing||!c.Ready)} · 待复核 {available.Count(c=>c.Pending&&!c.Processing)} · 已提交 {available.Count(c=>c.Submitted&&!c.Processing)}";
            var cards=available.Where(c=>FilterPending.IsChecked!=true||c.Pending)
                .OrderByDescending(c=>c.Source==scanSource).ThenByDescending(c=>c.Source).ThenBy(c=>c.Start).ToList();
            var mark=string.Join("|",cards.Select(c=>c.Stem+"#"+c.Revision));
            if(mark!=stamp){
                stamp=mark;setting=true;
                Candidates.ItemsSource=cards;
                if(selected!=null && !cards.Contains(selected)){SaveInputs();bound=null;selected=null;ClosePreview();}
                Candidates.SelectedItem=selected;setting=false;
                ArrangeView();
            }
            Empty.Visibility=cards.Count==0?Visibility.Visible:Visibility.Collapsed;
            if(cards.Count==0){
                bool filtered=FilterPending.IsChecked==true && available.Any();
                EmptyHeading.Text=filtered?"没有待复核的片段":"暂无歌舞片段";
                EmptyTip.Text=filtered?"当前只显示待复核片段。":"从录播中识别歌舞，预览后可调整时间和字幕。";
                ShowAll.Visibility=filtered?Visibility.Visible:Visibility.Collapsed;
                ScanEmpty.Visibility=filtered?Visibility.Collapsed:Open.Visibility;
            }
            if(work==null && SongTransfer.DataContext!=selected)SongTransfer.DataContext=selected;
            if(work==null && selected!=null){
                if(selected.Processing)Timing.IsEnabled=Editor.IsEnabled=false;
                else if(shown!=selected.Revision || selected.Ready!=Editor.IsEnabled)Bind();
            }
            if(preview!=null){
                if(stream.Failed){ClosePreview();Status.Text="视频解码失败，请确认录播文件可读取";return;}
                if(preview.State==LibVLCSharp.Shared.VLCState.Ended){ClosePreview();return;}
                if(!playing && preview.IsPlaying)preview.SetPause(true);
                if(playing && !seekDelay.IsEnabled && preview.Time>=0){
                    setting=true;Position.Value=previewStart+rate*preview.Time/1000.0;setting=false;
                }
            }
        }
        void SelectCut(object sender,SelectionChangedEventArgs e){
            if(setting || !(Candidates.SelectedItem is SongCut cut))return;
            if(cut.Processing || (scanWork!=null && !cut.Ready)){Candidates.SelectedItem=null;Status.Text="片段还在处理中，完成后即可编辑。";return;}
            selected=cut;playing=false;ClosePreview();Play.Content="播放";Status.Text="";Bind();ArrangeView();Details.ScrollToHome();PreviewScroll.ScrollToHome();EditScroll.ScrollToHome();if(Play.IsEnabled)PlayClick(s:Play,e:new RoutedEventArgs());
        }
        // Only restore fields the user edited. Background recognition can still fill untouched fields.
        [Newtonsoft.Json.JsonObject(Newtonsoft.Json.MemberSerialization.Fields)]
        sealed class Inputs {
            internal string Track,Cast,Kind,Roles,Begin,Finish,OriginalRoles;
            internal bool? Keep;
            [Newtonsoft.Json.JsonIgnore] internal SongCut Candidate;
            public long Stamp;
            internal int Start,End;
        }
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<SongCut,Inputs> drafts=new System.Runtime.CompilerServices.ConditionalWeakTable<SongCut,Inputs>();
        static long VersionOf(SongCut c)=>File.Exists(c.Saved)?File.GetLastWriteTimeUtc(c.Saved).Ticks:0;
        Inputs DraftFor(SongCut c)=>drafts.GetValue(c,item=>{
            try{
                var path=c.Stem+".edit.json";
                if(!string.IsNullOrEmpty(c.Stem)&&File.Exists(path)&&new FileInfo(path).Length<4*1024*1024){
                    var data=Newtonsoft.Json.JsonConvert.DeserializeObject<Inputs>(File.ReadAllText(path));
                    if(data!=null&&data.Stamp!=0&&data.Stamp==VersionOf(c))return data;
                }
            }catch(Exception ex){Serilog.Log.Warning(ex,"歌舞草稿读取失败");}
            return new Inputs();
        });
        readonly DispatcherTimer draftDelay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(650)};
        void DraftChanged(object sender,RoutedEventArgs e){
            if(binding||bound==null)return;
            draftDelay.Stop();draftDelay.Start();
        }
        SongCut bound;
        Inputs initial;
        bool binding;
        static string Changed(string value,string original)=>value==original?null:value;
        void SaveInputs(){
            if(bound==null)return;
            var d=DraftFor(bound);
            d.Track=Changed(Track.Text,initial.Track);
            d.Cast=Changed(Performers.Text,initial.Cast);
            d.Kind=Changed(Type,initial.Kind);
            d.Keep=KeepCaptions.IsChecked==initial.Keep?null:KeepCaptions.IsChecked;
            d.Roles=Changed(RoleText.Text.Replace("\r",""),initial.Roles);
            d.OriginalRoles=d.Roles==null?null:initial.Roles;
            d.Start=initial.Start;d.End=initial.End;
            d.Begin=Changed(Begin.Text,initial.Begin);d.Finish=Changed(Finish.Text,initial.Finish);
            if(string.IsNullOrWhiteSpace(bound.Stem)||!File.Exists(bound.Saved))return;
            var file=bound.Stem+".edit.json";
            var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                d.Stamp=VersionOf(bound);
                var json=Newtonsoft.Json.JsonConvert.SerializeObject(d);
                if(File.Exists(file)&&File.ReadAllText(file)==json)return;
                File.WriteAllText(tmp,json);
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            }catch(Exception){Status.Text="草稿只保存在内存，请检查目录写入权限。";}
            finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception){}}

        }
        void Bind(){
            SaveInputs();
            var c=selected;shown=c.Revision;
            var d=DraftFor(c);
            bool same=bound==c && initial.Start==c.Start && initial.End==c.End;
            bound=c;
            if(work==null)SongTransfer.DataContext=c;
            initial=new Inputs{Track=c.Track??"",Cast=c.Cast??"",Kind=c.Kind,Keep=c.SourceLyrics,Roles=c.RolesText,
                Start=c.Start,End=c.End,Begin=Clock(c.Start),Finish=Clock(c.End)};
            binding=true;
            try{
                Track.Text=d.Track??initial.Track;Kind.SelectedItem=d.Kind??initial.Kind;
                Performers.Text=d.Cast??initial.Cast;
                KeepCaptions.IsChecked=d.Keep??initial.Keep;
                Roles.Visibility=c.Rows.Count>0 && (c.Singer.Count>0 || c.CastIssue!="")?Visibility.Visible:Visibility.Collapsed;
                RoleText.Text=d.OriginalRoles==initial.Roles?d.Roles:initial.Roles;
                bool useTimes=d.Start==c.Start && d.End==c.End;
                Begin.Text=useTimes?d.Begin??initial.Begin:initial.Begin;
                Finish.Text=useTimes?d.Finish??initial.Finish:initial.Finish;
            }finally{binding=false;}
            Info.Text=Path.GetFileName(c.Source)+"\n"+c.Note+"\n"+c.Provider+" "+c.Artist+" "+c.Recognition+"\n"+c.VoiceReport;
            Info.Text+="\n"+c.ReviewAdvice();
            if(c.Rows.Count>0||c.MissingLines.Count>0)Info.Text+="\n"+c.Quality;
            UpdateCaptions();
            Timing.IsEnabled=Editor.IsEnabled=c.Ready && !c.Processing && work==null;
            Play.IsEnabled=File.Exists(c.Source)||File.Exists(c.Saved)||File.Exists(c.Rendered);
            if(!same){
                setting=true;Position.Maximum=Math.Max(1,c.End-c.Start);Position.Value=0;setting=false;
            }
            UpdateClock();RangeChanged();
        }
        void UpdateCaptions(){
            if(selected==null)return;
            bool keep=KeepCaptions.IsChecked==true,raw=File.Exists(selected.Saved);
            Ass.IsEnabled=File.Exists(selected.PreparedAss);
            Effects.IsEnabled=!keep && Ass.IsEnabled && raw;
            Summary.Text=keep?(Ass.IsEnabled?"已有备用字幕 · 保留原画，不叠字":"保留原画 · 可继续匹配歌词"):
                Type=="翻跳"||Type=="舞蹈"?"舞蹈不添加歌词":Ass.IsEnabled?"歌词已准备 · 可在预览中拖动字幕":"暂未取得字幕";
            if(Ass.IsEnabled && !raw)Summary.Text+=" · 原始切片不可用，无法切换字幕";
        }
        void InvalidateReview(){confirmed="";Review.Visibility=Visibility.Collapsed;}
        static string Clock(double seconds){
            var t=TimeSpan.FromMilliseconds(Math.Round(seconds*1000));
            string time=((int)t.TotalHours).ToString("00")+t.ToString(@"\:mm\:ss");
            return t.Milliseconds==0?time:time+"."+t.Milliseconds.ToString("000").TrimEnd('0');
        }
        void UpdateClock(){
            if(selected!=null && CurrentTime!=null)CurrentTime.Text="录播位置  "+Clock(selected.Start+Position.Value);
        }
        bool ReadRange(out double a,out double b){
            b=0;
            return PlaybackPage.Seconds(Begin.Text,out a) && PlaybackPage.Seconds(Finish.Text,out b)
                && b<=int.MaxValue && b-a>=.5-.000001;
        }
        bool OriginalRange()=>selected!=null && ReadRange(out var a,out var b) && a==selected.Start && b==selected.End;
        void RangeChanged(){
            if(binding || selected==null)return;
            InvalidateReview();
            var c=selected;
            bool valid=ReadRange(out var a,out var b),inside=valid && a>=c.Start && b<=c.End;
            bool original=inside && a==c.Start && b==c.End;
            bool full=File.Exists(c.Source)&&!c.Source.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase);
            bool whole=inside && a==Math.Floor(a) && b==Math.Floor(b);
            DurationText.Text=valid?"选段  "+Clock(b-a):"";
            ResetTimes.Visibility=original?Visibility.Collapsed:Visibility.Visible;
            FineButton.IsEnabled=valid && (inside||full);
            SaveRange.IsEnabled=whole && File.Exists(c.Saved);
            Send.IsEnabled=EncodeButton.IsEnabled=original;
            OutputNote.Visibility=original?Visibility.Collapsed:Visibility.Visible;
            OutputNote.Text=!FineButton.IsEnabled?"请先检查预览下方的起止时间。":"选段已调整，请从「时间轴微调」导出或投稿。";
            RangeNote.Text=!valid?"输入秒数、分:秒或时:分:秒，终点至少晚 0.5 秒。":
                !FineButton.IsEnabled?"原录播不可用，请在原选段内调整。":
                original?"拖动进度条选点，也可输入原录播时间。":
                SaveRange.IsEnabled?"在时间轴中导出，或另存选段并重新识别。":"用「时间轴微调」精确导出当前选段。";
        }
        void TrimToLyrics(object sender,RoutedEventArgs e){
            var c=selected;
            if(c==null||work!=null)return;
            var cues=c.Rows.Where(x=>!string.IsNullOrWhiteSpace(x.text)&&x.end>x.begin).ToArray();
            var bounds=cues.Length==0?Array.Empty<double>():SongCut.LyricBounds(c.Start,c.End,cues.Min(x=>x.begin),cues.Max(x=>x.end));
            if(bounds.Length==0){Status.Text="没有可用的逐句时间，请先对齐歌词或手动选择。";return;}
            if(!OriginalRange()&&MessageBox.Show(Window.GetWindow(this),"用歌词范围替换当前选段吗？","按歌词选段",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            Begin.Text=Clock(bounds[0]);Finish.Text=Clock(bounds[1]);
            Status.Text="已按首尾歌词留出前后空白，请核对前奏、尾奏和漏句。";
        }
        void RestoreTimes(object s,RoutedEventArgs e){Begin.Text=initial.Begin;Finish.Text=initial.Finish;}
        double MarkTime(){
            // Do not round a live mark to the last UI timer tick or override a pending seek.
            var ms=playing && !seekDelay.IsEnabled && preview!=null?preview.Time:-1;
            return selected.Start+(ms<0?Position.Value:Math.Min(Position.Maximum,previewStart+rate*ms/1000.0));
        }
        void SetBegin(object s,RoutedEventArgs e)=>Begin.Text=Clock(MarkTime());
        void SetFinish(object s,RoutedEventArgs e)=>Finish.Text=Clock(MarkTime());
        void ResizePreview(object sender,SizeChangedEventArgs e){
            if(e.WidthChanged)FitPreview();
        }
        void PreviewAreaChanged(object sender,SizeChangedEventArgs e){
            if(e.HeightChanged)FitPreview();
        }
        void FitPreview(){
            if(Player.ActualWidth<=0 || ActualHeight<=0)return;
            // Leave the playback and range controls in view when the two columns scroll separately.
            double limit=Details.VerticalScrollBarVisibility==ScrollBarVisibility.Disabled && PreviewScroll.ActualHeight>0
                ?PreviewScroll.ActualHeight-255:ActualHeight*.53;
            Player.Height=Math.Max(130,Math.Min(limit,Player.ActualWidth*9/16));
        }
        void ClosePreview(){
            subtitlePulse.Stop();SongLayers.ClearLayers();
            seekDelay.Stop();stream?.Dispose();stream=null;playing=false;Play.Content="播放";
            setting=true;Position.Value=0;setting=false;
        }
        void ShowList(object s,RoutedEventArgs e){SaveInputs();bound=null;ClosePreview();playing=false;selected=null;Candidates.SelectedIndex=-1;ArrangeView();}
        void Back(object s,RoutedEventArgs e){watch?.Cancel();ClosePreview();ReturnRequested?.Invoke();}
        void PreviewChanged(object s,SelectionChangedEventArgs e){
            if(IsLoaded)RestartPreview();
        }
        void SwitchEffects(object sender,RoutedEventArgs e)=>RestartPreview();
        void RestartPreview(){
            if(preview==null)return;
            double at=Position.Value;
            bool resume=playing;
            ClosePreview();
            setting=true;Position.Value=at;setting=false;
            PlayClick(Play,new RoutedEventArgs());
            if(!resume && preview!=null){playing=false;Play.Content="播放";}
        }
        void PlayClick(object s,RoutedEventArgs e){
            if(selected==null)return;
            try{
                if(preview==null){
                    var cut=selected;
                    bool withAss=Effects.IsEnabled && Effects.IsChecked==true && File.Exists(cut.PreparedAss);
                    string path=(cut.Ready||withAss)&&File.Exists(cut.Saved)?cut.Saved:File.Exists(cut.Rendered)?cut.Rendered:
                        File.Exists(cut.Source)?cut.Source:cut.Saved;
                    if(!File.Exists(path)){Status.Text="等待片段写入";return;}
                    previewStart=Math.Min(Position.Value,Math.Max(0,Position.Maximum-.1));
                    double seek=previewStart+(path==cut.Source && path!=cut.Saved?cut.Start:0);
                    rate=PreviewSpeed.SelectedIndex+1;
                    stream=new PreviewStream(Player,Path.GetFullPath(path),seek,PreviewQuality.SelectedIndex==1,rate,
                        length:Position.Maximum-previewStart);
                    if(withAss)ShowLyrics(cut,path);
                }else{
                    if(playing){
                        setting=true;Position.Value=MarkTime()-selected.Start;setting=false;
                    }
                    preview.SetPause(playing);
                }
                playing=!playing;Play.Content=playing?"暂停":"播放";
            }catch(Exception fail){ClosePreview();Status.Text=fail.Message;}
        }
        void Seek(object s,RoutedPropertyChangedEventArgs<double> e){
            UpdateClock();
            if(!setting && preview!=null){seekDelay.Stop();seekDelay.Start();}
        }
        void Cancel(object s,RoutedEventArgs e){(work??scanWork)?.Cancel();}
        async Task Busy(Func<CancellationToken,Task> fn){
            if(work!=null)return;
            work=new CancellationTokenSource();Open.IsEnabled=Editor.IsEnabled=Timing.IsEnabled=ToList.IsEnabled=Settings.IsEnabled=Candidates.IsEnabled=false;
            Stop.Visibility=Visibility.Visible;
            try{await fn(work.Token);}
            catch(OperationCanceledException){Status.Text="已取消";}
            catch(Exception ex){Status.Text=ex.Message;}
            finally{work.Dispose();work=null;ToList.IsEnabled=Settings.IsEnabled=Candidates.IsEnabled=true;Open.IsEnabled=scanWork==null;Stop.Visibility=scanWork==null?Visibility.Collapsed:Visibility.Visible;Tick();if(selected!=null)Bind();}
        }
        async void Choose(object sender,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="录播|*.mp4;*.flv;*.mkv;*.ts;*.mov;*.m4s"};
            if(d.ShowDialog()!=true)return;
            string file=d.FileName;
            var folder=Path.Combine(Path.GetDirectoryName(file),"歌舞切片",Path.GetFileNameWithoutExtension(file));
            LiveState.Text=Path.GetFileName(file);
            bool online=Online.IsChecked==true;key=KeyBox.Password;
            if(scanWork!=null)return;
            long autoOwner=0;
            if(online && DetectSongs.IsChecked==true && PostSongs.IsChecked==true){
                var user=UserSessionStore.Load();
                if(user!=null && user.Uid>0 && !string.IsNullOrWhiteSpace(user.Cookie)){
                    var answer=PostingCenter.Prompt(this,
                        "本次录播「"+Path.GetFileName(file)+"」是否允许账号 "+user.Username+" 自动公开投稿？\n"+
                        "允许后，通过曲名、表演者、歌词等检查的片段会自动压制并公开投稿，其他片段留待复核。\n选择「仅识别」可在投稿前手动微调所有片段。",
                        "本次歌舞识别","允许自动公开投稿","仅识别");
                    if(answer==MessageBoxResult.Cancel)return;
                    if(answer==MessageBoxResult.Yes)autoOwner=user.Uid;
                }
            }
            ShowList(sender,e);stamp="";scanSource=file;scanWork=new CancellationTokenSource();var ct=scanWork.Token;
            Open.IsEnabled=false;Stop.Visibility=Visibility.Visible;
            try{
                FilterPending.IsChecked=false;
                LiveState.Text="正在扫描整场录播…";
                var job=scanWork;
                string latest="";
                var progress=new Progress<string>(x=>{if(scanWork==job){latest=x;LiveState.Text=x;Tick();}});
                Maintenance.Scan(file);
                int count=await Task.Run(()=>SongCut.ScanRecording(file,folder,online,key,ct,progress,autoOwner),ct);
                ct.ThrowIfCancellationRequested();
                Maintenance.Scan(null);
                LiveState.Text=latest.Length>0?latest:"全片分析完成 · "+count+" 段可复核";
                Tick();
            }catch(OperationCanceledException){LiveState.Text="已取消扫描";}
            catch(Exception ex){LiveState.Text=ex.Message;}
            finally{scanWork.Dispose();scanWork=null;Tick();Open.IsEnabled=work==null;if(work==null)Stop.Visibility=Visibility.Collapsed;}
        }

        internal async void Follow(IRoom host,LivePlaybackServer server,string root){
            watch?.Cancel();watch=new CancellationTokenSource();
            var ct=watch.Token;
            room=host.RoomConfig.RoomId.ToString();
            Open.Visibility=Visibility.Collapsed;ReturnChat.Visibility=Visibility.Visible;
            Settings.IsExpanded=false;Tick();
            var scan=new SongCut.LiveScan();
            string generation="";
            var baseFolder=Path.Combine(root,room+"-"+string.Join("_",(host.Name??"直播").Split(Path.GetInvalidFileNameChars())),"歌舞切片");
            string folder="";
            try{
                while(!ct.IsCancellationRequested){
                    if(!VideoCompressSettings.Current.AutoPerformances){
                        LiveState.Text="自动识别已关闭 · 已有片段可继续复核";
                        await Task.Delay(800,ct);continue;
                    }
                    var path=host.CurrentRecordFilePath;
                    if(host.Recording && !string.IsNullOrEmpty(path)){
                        SongCut.Watch(host);LiveState.Text=SongCut.Notice(path);
                    }else if(server!=null){
                        string temp=null;
                        try{
                            if(server.DvrGeneration==0 && host.Streaming){
                                LiveState.Text="正在重新连接回放缓存…";
                                await server.StartDvrAsync(host.RoomConfig.RoomId);
                                ct.ThrowIfCancellationRequested();
                            }
                            var source=server.EditorSource();
                            if(source.Dvr)temp=source.Path;
                            var current=source.Dvr?"dvr-"+server.DvrGeneration:source.Path;
                            if(current!=generation || source.Duration+2<scan.Seconds){
                                generation=current;scan=new SongCut.LiveScan();
                                folder=Path.Combine(baseFolder,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                            }
                            LiveState.Text="持续检测中 · "+TimeSpan.FromSeconds((int)source.Duration).ToString(@"hh\:mm\:ss");
                            if(source.Duration>scan.Seconds+10){
                                var cuts=await Task.Run(()=>scan.Poll(source.Path,false,ct),ct);
                                foreach(var cut in cuts){
                                    if(!VideoCompressSettings.Current.AutoPerformances)break;
                                    bool online=Online.IsChecked==true;var token=KeyBox.Password;
                                    var dest=source.Dvr?folder:Path.Combine(Path.GetDirectoryName(source.Path),"歌舞切片",Path.GetFileNameWithoutExtension(source.Path));
                                    try{
                                        await Task.Run(()=>cut.Inspect(source.Path,dest,online,ct,token,scan),ct);
                                    }catch(Exception ex) when(!ct.IsCancellationRequested){
                                        Serilog.Log.Warning(ex,"实时歌舞片段提取失败 {Start}",cut.Start);
                                        Status.Text="有片段处理失败，仍在检测后续歌舞。";
                                    }
                                    scan.Accept(cut);
                                }
                            }
                        }catch(Exception ex) when(!ct.IsCancellationRequested){LiveState.Text="等待重试 · "+ex.Message;}
                        finally{
                            try{if(temp!=null)File.Delete(temp);}
                            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException){
                                Serilog.Log.Debug(ex,"回放快照暂时无法清理");
                            }
                        }
                    }else LiveState.Text="等待直播回放缓存";
                    await Task.Delay(10000,ct);
                }
            }catch(OperationCanceledException){}catch(Exception ex){LiveState.Text=ex.Message;}
        }

        string Type=>Kind.SelectedItem as string??"待确认";
        async void ListenAgain(object sender,RoutedEventArgs e){
            if(Online.IsChecked!=true){Status.Text="请先开启在线识曲";return;}
            var c=selected;
            if(c==null || !c.Ready || c.Processing)return;
            if(!ReadRange(out var start,out var end)||start<c.Start||end>c.End||end-start<10){
                Status.Text="请在本段中圈选至少 10 秒的演唱再听歌。";return;
            }
            string token=KeyBox.Password, old=Track.Text,kind=Type,cast=Performers.Text;
            bool keep=KeepCaptions.IsChecked==true;
            SongCut answer=null;
            await Busy(async ct=>{
                ClosePreview();Status.Text="正在重新听歌…";
                answer=await Task.Run(()=>c.ListenRange(token,(int)Math.Floor(start),(int)Math.Ceiling(end),ct),ct);
            });
            if(selected!=c)return;
            Track.Text=old;Kind.SelectedItem=kind;Performers.Text=cast;KeepCaptions.IsChecked=keep;
            if(answer==null)return;
            if(answer.Track==""){Status.Text=answer.Recognition+" · 已保留原曲名";return;}
            Track.Text=answer.Track;DraftFor(c).Candidate=answer;
            Status.Text="候选曲名「"+answer.Track+"」 "+answer.Artist+" · "+answer.Recognition+"。核对后点「匹配歌词」。";
        }
        void SaveCorrection(object sender,RoutedEventArgs e){
            if(selected==null||selected.Processing)return;
            try{var text=Track.Text.Trim();selected.RememberSong(text);
                Status.Text=text.Length==0?"已清除校正":"已记录本片曲名 · 重新听歌可跳过校正，清空曲名再点可撤销";}
            catch(Exception){Status.Text="请检查曲名和原文件。";}
        }
        static System.Windows.Shapes.Path LyricWave(int[] samples){
            var shape=new System.Windows.Media.StreamGeometry();
            double peak=Math.Max(500,samples.Max());
            using(var pen=shape.Open()){
                pen.BeginFigure(new Point(0,0),false,false);
                pen.LineTo(new Point(samples.Length,44),false,false);
                for(int i=0;i<samples.Length;i++){
                    var value=Math.Max(.5,21*Math.Sqrt(samples[i]/peak));
                    pen.BeginFigure(new Point(i,22-value),false,false);
                    pen.LineTo(new Point(i,22+value),true,false);
                }
            }
            shape.Freeze();
            var path=new System.Windows.Shapes.Path{Data=shape,Height=44,Stretch=System.Windows.Media.Stretch.Fill,Opacity=.68,
                IsHitTestVisible=false,Margin=new Thickness(6,0,6,0)};
            path.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"MacAccentTextBrush");
            return path;
        }
        async void WordEffect(object sender,RoutedEventArgs e){
            var c=selected;
            if(c==null||work!=null||!c.CanAdjust){Status.Text="请先对齐歌词。";return;}
            if(MessageBox.Show(Window.GetWindow(this),"根据当前分句和演唱者重新生成字幕，会替换当前字幕样式。继续吗？","切换逐字高亮",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            ClosePreview();
            await Busy(async ct=>{
                await Task.Run(()=>c.ChangeSweep(!c.WordSweep,ct),ct);
                Status.Text=c.WordSweep?"已按行时长启用逐字高亮。":"已恢复整句变色。";
            });
            InvalidateReview();
        }
        void EvaluateSong(object sender,RoutedEventArgs e){
            var c=selected;if(c==null||c.Processing||work!=null)return;
            var w=new Window{Title="核对识别结果",Owner=Window.GetWindow(this),Width=Math.Min(495,SystemParameters.WorkArea.Width-40),
                Height=Math.Min(470,SystemParameters.WorkArea.Height-50),WindowStartupLocation=WindowStartupLocation.CenterOwner};
            w.SetResourceReference(BackgroundProperty,"MacCardBrush");w.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var p=new StackPanel{Margin=new Thickness(16)};w.Content=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            void Label(string s)=>p.Children.Add(new TextBlock{Text=s,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,9,0,4)});
            ComboBox Pick(string[] choices,int current){
                var pick=new ComboBox{ItemsSource=choices,SelectedIndex=Math.Max(0,Math.Min(choices.Length-1,current))};p.Children.Add(pick);return pick;
            }
            Label("识别曲名 · "+(string.IsNullOrWhiteSpace(c.Track)?"未识别":c.Track));
            var name=Pick(new[]{"未核对","正确","有误"},c.Track==c.ReviewedTrack?c.TitleGrade:0);
            Label(c.Quality+"。请试听开头、中间和结尾再评价。");
            var clock=Pick(new[]{"未核对","整段对时通过","需重新对时"},c.TimingGrade);
            clock.IsEnabled=c.Rows.Count>0;
            var types=new[]{"版本未定","原版","现场版","翻唱版","伴奏版","串烧","清唱"};
            Label("演出版本");var edition=Pick(types,Array.IndexOf(types,c.PerformanceVersion));
            var ok=new Button{Content="记录到本地报告",Margin=new Thickness(0,16,0,0)};ok.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
            p.Children.Add(ok);
            ok.Click+=(_,__)=>{
                if(c.Processing||c!=selected){w.Close();return;}
                if(name.SelectedIndex==1&&string.IsNullOrWhiteSpace(c.Track)){Label("没有识别曲名，无法标为正确。");return;}
                c.TitleGrade=name.SelectedIndex;c.TimingGrade=clock.IsEnabled?clock.SelectedIndex:0;c.ReviewedTrack=c.Track;
                c.PerformanceVersion=types[edition.SelectedIndex];
                try{c.PersistCard();w.Close();Status.Text="已核对。可在歌单与批量处理中查看报告。";}
                catch(Exception ex){Label(ex.Message);}
            };
            Label(c.Measurement+"\n"+c.Recognition+"\n核对结果用于统计，不会触发压制或投稿。");w.ShowDialog();
        }
        void GradeSheet(object sender,RoutedEventArgs e){
            var c=selected;if(c==null||c.Processing)return;
            var root=new DockPanel{Margin=new Thickness(18)};
            var window=new Window{Title="歌词对齐检查",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(580,SystemParameters.WorkArea.Width-32),Height=Math.Min(620,SystemParameters.WorkArea.Height*.84),
                ShowInTaskbar=false,Content=root};
            window.SetResourceReference(Control.BackgroundProperty,"MacControlBrush");
            window.SetResourceReference(Control.ForegroundProperty,"MacTextPrimaryBrush");
            var header=new StackPanel();
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var list=new ListBox{BorderThickness=new Thickness(0),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            list.SetResourceReference(Control.BackgroundProperty,"MacCardBrush");
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            root.Children.Add(list);
            var data=new System.Collections.Generic.List<(int grade,int at,string line)>();
            foreach(var line in c.Rows)data.Add((!c.HasGrades||c.LineGrade(line.begin)!=0?1:0,line.begin,line.text));
            foreach(var line in c.MissingLines)data.Add((2,-1,line));
            int good=data.Count(d=>d.grade==0);
            var caption=new TextBlock{FontWeight=FontWeights.SemiBold,FontSize=15,TextWrapping=TextWrapping.Wrap,
                Text=c.Quality+" · 对比 "+c.EditionCount+" 份歌词\n"+(c.Measurement==""?"":c.Measurement+"\n")+(c.Previous==""?"":"上次 "+c.Previous+"\n")+"高置信仅代表模型判断，实际效果请试听。"};
            header.Children.Add(caption);
            var filter=new CheckBox{Content="只看待复核和未匹配",Margin=new Thickness(0,9,0,9)};
            header.Children.Add(filter);
            var distribution=new Grid{Height=8,Margin=new Thickness(0,0,0,4)};
            foreach(int grade in new[]{0,1,2}){
                int count=data.Count(r=>r.grade==grade);if(count==0)continue;
                distribution.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(count,GridUnitType.Star)});
                var segment=new Border{Background=grade==0?System.Windows.Media.Brushes.SeaGreen:grade==1?System.Windows.Media.Brushes.Goldenrod:System.Windows.Media.Brushes.IndianRed,
                    ToolTip=new[]{"可信","待复核","缺失"}[grade]+" "+count+" 行"};
                Grid.SetColumn(segment,distribution.Children.Count);distribution.Children.Add(segment);
            }
            header.Children.Add(distribution);
            var drift=new TextBlock{TextWrapping=TextWrapping.Wrap};
            header.Children.Add(drift);
            using var analysis=new CancellationTokenSource();window.Closed+=(_,__)=>analysis.Cancel();
            window.Loaded+=async (_,__)=>{
                try{var warning=await c.EstimateDrift(analysis.Token);if(window.IsVisible&&warning!="")drift.Text="按声音起点估算 · "+warning;}
                catch(OperationCanceledException){}
                catch(Exception){if(window.IsVisible)drift.Text="无法读取声音起点，请手动试听。";}
            };
            int? jump=null;
            var pins=new System.Collections.Generic.List<(int at,TextBox input)>();
            var box=new StackPanel{Margin=new Thickness(0,2,0,8)};
            header.Children.Add(box);
            void Pins(){
                foreach(var oldRow in box.Children.OfType<DockPanel>())oldRow.Children.Clear();
                box.Children.Clear();
                if(pins.Count==0)return;
                box.Children.Add(new TextBlock{Text="填入这句在片段中实际开始的秒数。一句整体平移，两句校正中间的速度。",TextWrapping=TextWrapping.Wrap});
                foreach(var pin in pins){
                    var row=new DockPanel{Margin=new Thickness(0,5,0,0)};
                    var remove=new Button{Content="移除",Margin=new Thickness(6,0,0,0)};
                    remove.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
                    remove.Click+=(_,__)=>{pins.Remove(pin);Pins();};
                    DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);
                    DockPanel.SetDock(pin.input,Dock.Right);row.Children.Add(pin.input);
                    row.Children.Add(new TextBlock{VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,
                        Text=(pin.at/100d).ToString("0.00")+" 秒   "+c.Rows.First(x=>x.begin==pin.at).text});
                    box.Children.Add(row);
                }
                var group=new CheckBox{Content="仅平移两句之间的歌词，含首尾。使用第一句的偏移量。"};
                if(pins.Count==2)box.Children.Add(group);
                var apply=new Button{Content="应用校准并试听",Margin=new Thickness(0,5,0,0)};
                apply.SetResourceReference(StyleProperty,"MacQuietButtonStyle");box.Children.Add(apply);
                var warning=new TextBlock{TextWrapping=TextWrapping.Wrap};warning.SetResourceReference(TextBlock.ForegroundProperty,"MacDangerBrush");
                box.Children.Add(warning);
                apply.Click+=(_,__)=>{
                    try{
                        int Read(TextBox input){
                            if(!double.TryParse(input.Text.Trim().Replace(',','.'),System.Globalization.NumberStyles.AllowDecimalPoint,
                                System.Globalization.CultureInfo.InvariantCulture,out double seconds)||!(seconds>=0&&seconds<c.End-c.Start))
                                throw new InvalidDataException("请填写片段内的秒数，例如 32.50。");
                            return (int)Math.Round(seconds*100);
                        }
                        var first=pins[0];int to=Read(first.input);
                        if(selected!=c||!c.CanAdjust)throw new InvalidOperationException("片段已变化，请重新打开。");
                        if(group.IsChecked==true&&pins.Count==2)c.MoveSelection(first.at,to,null,null,false,pins[1].at);
                        else c.AdjustClock(first.at,to,pins.Count>1?(int?)pins[1].at:null,pins.Count>1?(int?)Read(pins[1].input):null);
                        ClosePreview();Bind();Status.Text=c.Recognition;Effects.IsChecked=true;jump=to;window.Close();
                    }catch(Exception ex){warning.Text=ex.Message;}
                };
            }
            void Pin(int at){
                if(pins.Any(x=>x.at==at)||pins.Count>=2)return;
                var input=new TextBox{Width=88,Text=(at/100d).ToString("0.00"),ToolTip="实际起唱时间，单位为秒"};
                input.SetResourceReference(StyleProperty,"EditorField");
                pins.Add((at,input));pins.Sort((x,y)=>x.at.CompareTo(y.at));Pins();
                input.Focus();input.SelectAll();
            }
            CancellationTokenSource waveJob=null;
            window.Closed+=(_,__)=>waveJob?.Cancel();
            void Fill(){
                waveJob?.Cancel();
                list.Items.Clear();
                foreach(var row in data){
                    if(filter.IsChecked==true&&row.grade==0)continue;
                    var panel=new DockPanel{Margin=new Thickness(3,5,3,5)};
                    var badge=new Border{Width=4,CornerRadius=new CornerRadius(2),Margin=new Thickness(0,0,9,0)};
                    badge.SetResourceReference(Border.BackgroundProperty,new[]{"MacSuccessBrush","MacWarningBrush","MacDangerBrush"}[row.grade]);
                    panel.Children.Add(badge);
                    if(row.at>=0){
                        var play=new Button{Content="试听",ToolTip="从这一句前半秒开始播放",Margin=new Thickness(6,0,0,0)};
                        play.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
                        play.Click+=(_,__)=>{jump=row.at;window.Close();};
                        DockPanel.SetDock(play,Dock.Right);panel.Children.Add(play);
                        if(c.CanAdjust){
                            var adjust=new Button{Content="校准",ToolTip="选一到两句，输入实际起唱秒数"};
                            adjust.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
                            adjust.Click+=(_,__)=>Pin(row.at);
                            DockPanel.SetDock(adjust,Dock.Right);panel.Children.Add(adjust);
                        }
                    }
                    if(row.at>=0&&c.CanAdjust){
                        int k=c.Rows.FindIndex(x=>x.begin==row.at);
                        int lower=k<1?0:c.Rows[k-1].end,upper=c.Rows[k].end-12;
                        if(lower<=row.at&&upper>lower){
                            var line=new DockPanel();
                            var stampText=new TextBlock{Width=76,Text=$"{row.at/100d:0.00} 秒"};
                            DockPanel.SetDock(stampText,Dock.Right);line.Children.Add(stampText);
                            var slider=new Slider{Minimum=lower,Maximum=upper,Value=row.at,SmallChange=1,LargeChange=10,ToolTip="拖动本句起点，保留结束时间和其他行"};
                            slider.ValueChanged+=(_,__)=>stampText.Text=$"{slider.Value/100:0.00} 秒";
                            slider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,new System.Windows.Controls.Primitives.DragCompletedEventHandler((_,ev)=>{
                                if(ev.Canceled){slider.Value=row.at;return;}
                                try{
                                    int to=(int)Math.Round(slider.Value);
                                    if(to==row.at)return;
                                    c.MoveTime(row.at,to,null,null,true);ClosePreview();Bind();jump=to;window.Close();
                                }catch(Exception ex){slider.Value=row.at;MessageBox.Show(ex.Message);}
                            }));
                            var showWave=new Button{Content="波形",ToolTip="按需读取这一句可调整范围内的原声音量。拖动滑块校正单句。",Margin=new Thickness(0,0,6,0)};
                            showWave.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
                            DockPanel.SetDock(showWave,Dock.Left);line.Children.Add(showWave);
                            var lane=new Grid();
                            var mark=new Border{Width=2,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false,Visibility=Visibility.Collapsed};
                            mark.SetResourceReference(Border.BackgroundProperty,"MacAccentTextBrush");
                            void MoveLine()=>mark.Margin=new Thickness(6+Math.Max(0,lane.ActualWidth-14)*(slider.Value-lower)/(upper-lower),0,0,0);
                            lane.SizeChanged+=(_,__)=>MoveLine();slider.ValueChanged+=(_,__)=>MoveLine();
                            var graph=new Grid{Visibility=Visibility.Collapsed};
                            graph.Children.Add(mark);
                            var stack=new StackPanel();stack.Children.Add(graph);stack.Children.Add(slider);lane.Children.Add(stack);
                            showWave.Click+=async(_,__)=>{
                                if(graph.Children.Count>1){
                                    graph.Visibility=graph.IsVisible?Visibility.Collapsed:Visibility.Visible;
                                    showWave.Content=graph.Visibility==Visibility.Visible?"收起":"波形";return;
                                }
                                waveJob?.Cancel();
                                using var request=new CancellationTokenSource();
                                waveJob=request;showWave.IsEnabled=false;showWave.Content="读取中";
                                try{
                                    bool local=File.Exists(c.Saved);
                                    string path=local?c.Saved:c.Source;
                                    double begin=(local?0:c.Start)+lower/100d,span=(upper-lower)/100d;
                                    var samples=await Task.Run(()=>ClipWave.Peaks(path,begin,span,240,request.Token),request.Token);
                                    if(request.IsCancellationRequested||!window.IsVisible)return;
                                    graph.Children.Insert(0,LyricWave(samples));mark.Visibility=graph.Visibility=Visibility.Visible;
                                    MoveLine();
                                }catch(OperationCanceledException){}
                                catch(Exception ex){if(!request.IsCancellationRequested)MessageBox.Show(window,"无法读取这句的波形。"+ex.Message);}
                                finally{
                                    if(waveJob==request)waveJob=null;
                                    showWave.IsEnabled=true;showWave.Content=graph.Children.Count>1?"收起":"波形";
                                }
                            };
                            line.Children.Add(lane);DockPanel.SetDock(line,Dock.Bottom);panel.Children.Add(line);
                        }
                    }
                    var label=new TextBlock{TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
                        Text=(row.at<0?"未匹配":TimeSpan.FromMilliseconds(10L*row.at).ToString(@"hh\:mm\:ss")+(row.grade==1?"  复核":"  命中"))+"    "+row.line};
                    label.SetResourceReference(TextBlock.ForegroundProperty,"MacTextPrimaryBrush");
                    panel.Children.Add(label);list.Items.Add(panel);
                }
                if(list.Items.Count==0)list.Items.Add(data.Count==0?"暂无歌词":"没有需要复核的歌词");
            }
            filter.Click+=(_,__)=>Fill();Fill();
            window.ShowDialog();
            if(jump.HasValue&&selected==c&&Play.IsEnabled&&!c.Processing){
                ClosePreview();
                setting=true;Position.Value=Math.Max(0,jump.Value/100d-.5);setting=false;
                PlayClick(Play,new RoutedEventArgs());
            }
        }
        async void MatchLocal(object sender,RoutedEventArgs e){
            var c=selected;string track=Track.Text.Trim(),kind=Type;
            if(c==null||!c.Ready||c.Processing||track.Length==0||kind=="翻跳"||kind=="舞蹈"){Status.Text="请选择演唱片段，填写曲名。";return;}
            var dialog=new OpenFileDialog{Title="选择本机歌词 · 串烧按文件名前缀 01、02 排序",Multiselect=true,Filter="歌词|*.lrc;*.txt"};
            if(dialog.ShowDialog()!=true)return;
            var paths=dialog.FileNames.OrderBy(p=>Path.GetFileName(p),StringComparer.OrdinalIgnoreCase).ToArray();
            if(paths.Length>8){Status.Text="最多选择 8 份歌词。";return;}
            bool medley=false;
            if(paths.Length>1){
                var choice=PostingCenter.Prompt(this,"按以下顺序匹配串烧吗？\n"+string.Join("\n",paths.Select(p=>Path.GetFileName(p)))+
                    "\n\n如果是同一首歌的不同版本，选择「比较版本」。","本机歌词","按顺序串烧","比较版本");
                if(choice==MessageBoxResult.Cancel)return;
                medley=choice==MessageBoxResult.Yes;
            }
            c.UseOriginal(KeepCaptions.IsChecked==true);
            await Busy(async ct=>{ClosePreview();Status.Text="正在核对本机歌词…";
                await Task.Run(()=>c.Recheck(track,kind,"",ct,null,paths,medley),ct);
                Status.Text=c.Recognition;});
        }
        async void InstallQ(object sender,RoutedEventArgs e){
            await Busy(async ct=>{
                var progress=new Progress<string>(v=>Status.Text=v);
                await Task.Run(()=>SongCut.InstallQwen(v=>((IProgress<string>)progress).Report(v),ct),ct);
                QwenCheck.IsChecked=true;
                Status.Text="千问模型已就绪。点「匹配歌词」时会按需补听。";
            });
        }
        async void CandidatesClick(object sender,RoutedEventArgs e){
            var c=selected;var text=Track.Text.Trim();
            if(c==null||text.Length<1||text.Length>100||Online.IsChecked!=true){Status.Text="请开启在线识曲并填写曲名。";return;}
            System.Collections.Generic.List<SongCut> choices=null;
            await Busy(async ct=>{Status.Text="正在核对曲名与歌手…";choices=await SongCut.SearchCatalog(text,ct);});
            if(selected!=c||choices==null)return;
            Track.Text=text;
            if(choices.Count==0){Status.Text="没查到候选，保留原曲名。";return;}
            var menu=new ContextMenu{PlacementTarget=Track};
            foreach(var choice in choices){
                var item=new MenuItem{Header=choice.Track+" · "+choice.Artist+"    "+choice.Provider};
                item.Click+=(_,__)=>{
                    if(selected!=c)return;
                    Track.Text=choice.Track;DraftFor(c).Candidate=choice;
                    Status.Text="已选择 "+choice.Artist+" 的版本，请点击「匹配歌词」。";
                };
                menu.Items.Add(item);
            }
            Status.Text="请选择曲名与歌手。多来源一致的版本排在前面。";menu.IsOpen=true;
        }
        async void AcrClick(object sender,RoutedEventArgs e){
            var c=selected;
            if(c==null||!c.Ready||c.Processing||Online.IsChecked!=true){Status.Text="请先选中可复核片段并开启在线识曲。";return;}
            string host=AcrHost.Text.Trim(),key=AcrKey.Password.Trim(),secret=AcrSecret.Password.Trim(),old=Track.Text;
            SongCut answer=null;bool done=false;
            await Busy(async ct=>{ClosePreview();Status.Text="正在查询 ACRCloud…";
                answer=await Task.Run(()=>c.AcrOnce(host,key,secret,ct),ct);done=true;});
            if(selected!=c)return;
            Track.Text=old;
            if(answer==null){if(done)Status.Text="没有识别到候选，已保留原曲名。";return;}
            Track.Text=answer.Track;DraftFor(c).Candidate=answer;
            Status.Text=answer.Provider+" · "+answer.Artist+"，请核对后再匹配歌词。";
        }
        async void PatchLyrics(object s,RoutedEventArgs e){
            var c=selected;if(c==null||c.Processing)return;
            if(Track.Text.Trim()!=c.Track){Status.Text="曲名已更改，请先重新匹配。";return;}
            await Busy(async ct=>{ClosePreview();Status.Text="只复听缺行附近…";await Task.Run(()=>c.FillMissing(ct),ct);Status.Text=c.Recognition;});
        }
        async void BatchSongs(object sender,RoutedEventArgs e){
            if(work!=null||scanWork!=null){Status.Text="请先等待识别结束。";return;}
            SaveInputs();
            var items=Candidates.Items.OfType<SongCut>().Where(c=>c.Ready&&!c.Processing).OrderBy(c=>c.Source).ThenBy(c=>c.Start).ToArray();
            if(items.Length==0){Status.Text="请先识别录播。";return;}
            var w=new Window{Title="歌单与批量处理",Owner=Window.GetWindow(this),Width=Math.Min(690,SystemParameters.WorkArea.Width-36),Height=Math.Min(560,SystemParameters.WorkArea.Height-50),WindowStartupLocation=WindowStartupLocation.CenterOwner};
            w.SetResourceReference(BackgroundProperty,"MacCardBrush");w.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var panel=new DockPanel{Margin=new Thickness(18)};w.Content=panel;
            var actions=new WrapPanel();DockPanel.SetDock(actions,Dock.Bottom);panel.Children.Add(actions);
            var list=new StackPanel();panel.Children.Add(new ScrollViewer{Content=list});
            list.Children.Add(new TextBlock{Text=SongCut.SummaryOf(items),TextWrapping=TextWrapping.Wrap,FontWeight=FontWeights.SemiBold});
            var rows=new System.Collections.Generic.List<(SongCut c,CheckBox box,string name,string type,string cast,bool keep)>();
            var text=new System.Text.StringBuilder();
            string source=null;
            foreach(var c in items){
                if(c.Source!=source){source=c.Source;text.AppendLine(Path.GetFileName(source));list.Children.Add(new TextBlock{Text=Path.GetFileName(source),FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,12,0,4)});}
                var d=DraftFor(c);
                var name=d.Track??c.Track;var cast=d.Cast??c.Cast;var kind=d.Kind??c.Kind;bool keep=d.Keep??c.SourceLyrics;
                var line=(d.Begin??Clock(c.Start))+"    "+name+" · "+cast;
                text.AppendLine(line);
                bool eligible=c.Pending&&d.Begin==null&&d.Finish==null&&d.Roles==null&&!string.IsNullOrWhiteSpace(name)&&!string.IsNullOrWhiteSpace(cast)&&
                    (keep||kind=="翻跳"||File.Exists(c.PreparedAss)&&c.CastIssue==""&&name==c.Track);
                var box=new CheckBox{Content=new TextBlock{Text=line+"\n"+(eligible?c.Quality:"请在单曲页核对时间、歌手、字幕或任务状态"),TextWrapping=TextWrapping.Wrap},IsEnabled=eligible,Margin=new Thickness(0,6,0,6)};
                list.Children.Add(box);rows.Add((c,box,name,kind,cast,keep));
            }
            bool post=false;long ownerUid=0;
            void ButtonFor(string title,Action act){
                var b=new Button{Content=title,Margin=new Thickness(0,8,8,0)};b.SetResourceReference(StyleProperty,"MacQuietButtonStyle");b.Click+=(_,__)=>{try{act();}catch(Exception ex){MessageBox.Show(ex.Message);}};actions.Children.Add(b);
            }
            ButtonFor("全选可处理",()=>{foreach(var row in rows)row.box.IsChecked=row.box.IsEnabled;});
            ButtonFor("清空勾选",()=>{foreach(var row in rows)row.box.IsChecked=false;});
            ButtonFor("复制质量报告",()=>Clipboard.SetText(SongCut.SummaryOf(items)+"\n仅统计已识别片段。未标注不计入人工核对。\n\n"+
                string.Join("\n\n",items.Select(c=>Path.GetFileName(c.Source)+" · "+Clock(c.Start)+" · "+c.Track+"\n"+c.Assessment))));
            ButtonFor("复制歌单",()=>Clipboard.SetText(text.ToString()));
            ButtonFor("勾选项仅压制",()=>w.DialogResult=true);
            ButtonFor("压制并公开投稿",()=>{
                var chosen=rows.Where(x=>x.box.IsChecked==true).ToArray();if(chosen.Length==0)return;
                var user=UserSessionStore.Load();if(user==null)throw new InvalidOperationException("请先登录。");
                var titles=chosen.Select(x=>SongCut.Metadata(x.c.Source,x.name,x.type,SongCut.NormalizeCast(x.cast)).Title);
                if(MessageBox.Show("确认用 "+user.Username+" 公开投稿 "+chosen.Length+" 个片段？\n"+string.Join("\n",titles.Take(12))+(chosen.Length>12?"\n…":""),"批量投稿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                if(user.Uid<=0)throw new InvalidOperationException("请重新登录。");
                ownerUid=user.Uid;post=true;w.DialogResult=true;
            });
            if(w.ShowDialog()!=true)return;
            await Busy(async ct=>{
                int done=0,failed=0;string error="";
                foreach(var x in rows.Where(x=>x.box.IsChecked==true)){
                    ct.ThrowIfCancellationRequested();
                    try{
                        if(post&&UserSessionStore.Load()?.Uid!=ownerUid)throw new InvalidOperationException("投稿账号已变化，请重新核对。");
                        x.c.Cast=SongCut.NormalizeCast(x.cast);x.c.UseOriginal(x.keep);
                        await Task.Run(()=>x.c.Approve(x.name,x.type,post,ct,ownerUid),ct);done++;
                    }catch(Exception ex)when(!ct.IsCancellationRequested){failed++;error=ex.Message;}
                }
                Status.Text=$"已入队 {done} 段，未入队 {failed} 段。"+error;
            });
        }
        async void Recheck(object s,RoutedEventArgs e){
            if(Online.IsChecked!=true){Status.Text="请先在下方开启在线识曲";return;}
            var c=selected;if(c==null||!c.Ready||c.Processing)return;
            c.UseOriginal(KeepCaptions.IsChecked==true);
            if(Type=="翻跳" || Type=="舞蹈"){Status.Text="请选择演唱类型后再匹配";return;}
            string track=Track.Text.Trim(),kind=Type,token=KeyBox.Password,cast=Performers.Text;
            var hint=DraftFor(c).Candidate;
            if(hint?.Track!=track)hint=null;
            c.UseQwen=QwenCheck.IsChecked==true;
            if(c.UseQwen&&!SongCut.QReady){Status.Text="请在「识别与字幕设置」安装千问或取消勾选。";return;}
            await Busy(async ct=>{ClosePreview();Status.Text="正在匹配歌词 · 覆盖不足时会分段复听，可停止";await Task.Run(()=>c.Recheck(track,kind,token,ct,hint),ct);Status.Text=c.Recognition;});
            if(selected==c){
                if(track!="")Track.Text=track;
                Kind.SelectedItem=kind;if(cast!="")Performers.Text=cast;
            }
        }
        readonly DispatcherTimer subtitlePulse=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(65)};
        void CaptionTick(object sender,EventArgs e){
            var p=preview;
            if(p==null || selected?.CaptionLayer==null)return;
            SongLayers.ShowTime(previewStart+rate*Math.Max(0,p.Time)/1000d);
        }
        async void ShowLyrics(SongCut cut,string path){
            var session=stream;
            try{
                var meta=await Task.Run(()=>MediaProbe.Probe(path));
                if(stream!=session || selected!=cut)return;
                SongLayers.Aspect=meta!=null && meta.Height>0?(double)meta.Width/meta.Height:16d/9;
                SongLayers.Add(cut.LoadCaption());
                CaptionTick(this,EventArgs.Empty);subtitlePulse.Start();
            }catch(Exception ex){if(stream==session)Status.Text=ex.Message;}
        }
        void PreviewLyrics(){
            Review.Visibility=Visibility.Collapsed;
            Effects.IsChecked=true;
            if(preview==null)PlayClick(Play,new RoutedEventArgs());
            else RestartPreview();
        }
        void ImportAss(object s,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="带时间轴的字幕|*.ass;*.srt"};
            if(d.ShowDialog()!=true)return;
            try{
                var layer=ClipLayer.Read(d.FileName);
                ClosePreview();KeepCaptions.IsChecked=false;selected.UseOriginal(false);selected.Singer.Clear();selected.Rows.Clear();
                selected.CaptionLayer=layer;selected.PreparedAss=d.FileName;
                selected.Track=Track.Text.Trim();selected.Kind=Type;Bind();PreviewLyrics();
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        void EditSongCover(object sender,RoutedEventArgs e){
            var c=selected;
            if(c==null){Status.Text="请先选择一个片段";return;}
            try{
                var context=CoverMatch.Song(c.Source,Track.Text.Trim(),SongCut.NormalizeCast(Performers.Text));
                if(CoverDesigner.ShowEditor(this,context,File.Exists(c.Rendered)?c.Rendered:c.Saved))
                    Status.Text="歌舞切片模板已保存";
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        void TemplateMenu(object sender,RoutedEventArgs e){
            if(selected==null || !Effects.IsEnabled || !File.Exists(selected.PreparedAss)){
                Status.Text="请先导入字幕或识别歌词，再套用模板。";return;
            }
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"SongStyles","Templates");
            void Apply(string file,bool save){
                try{
                    var layer=ClipLayer.Read(selected.PreparedAss);
                    if(file!=null){
                        string template=CaptionScript.Read(file);
                        layer.Ass=CaptionScript.Apply(layer.Ass,template);
                        if(save){
                            Directory.CreateDirectory(folder);
                            var name=Path.Combine(folder,Path.GetFileName(file));
                            for(int i=2;File.Exists(name) && File.ReadAllText(name)!=template;i++)
                                name=Path.Combine(folder,Path.GetFileNameWithoutExtension(file)+"-"+i+".ass");
                            if(!File.Exists(name))File.WriteAllText(name,template,System.Text.Encoding.UTF8);
                        }
                    }
                    selected.CaptionLayer=layer;
                    PreviewLyrics();
                    Status.Text=file==null?"已恢复原字幕":"已应用 "+Path.GetFileName(file)+" · 在预览里拖动字幕可调整位置";
                }catch(Exception ex){Status.Text=ex.Message;}
            }
            var menu=new ContextMenu{PlacementTarget=(Button)sender,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            void Option(string label,Action click){
                var item=new MenuItem{Header=label};item.Click+=(_,__)=>click();menu.Items.Add(item);
            }
            Option("导入 ASS 模板并应用…",()=>{
                var d=new OpenFileDialog{Filter="ASS 样式模板|*.ass"};
                if(d.ShowDialog()==true)Apply(d.FileName,true);
            });
            Option("恢复原字幕",()=>Apply(null,false));
            Option("位置归零",()=>{
                var layer=selected.CaptionLayer;
                if(layer!=null){layer.X=layer.Y=0;SongLayers.Refresh(layer);}
            });
            try{
                if(Directory.Exists(folder))foreach(var file in Directory.EnumerateFiles(folder,"*.ass").OrderBy(x=>x))
                    Option(Path.GetFileNameWithoutExtension(file),()=>Apply(file,false));
            }catch(Exception ex){Status.Text=ex.Message;}
            menu.IsOpen=true;
        }
        void SeeAss(object s,RoutedEventArgs e){
            try{Process.Start(new ProcessStartInfo(selected.PreparedAss){UseShellExecute=true});}catch(Exception ex){Status.Text=ex.Message;}
        }
        void Ignore(object s,RoutedEventArgs e){
            var cut=selected;
            if(cut==null || PostingCenter.Prompt(this,"跳过后，〈"+cut.Label+"〉将从列表移除，原录播不会删除。","跳过片段","确认跳过")!=MessageBoxResult.Yes || selected!=cut)return;
            try{cut.SkipCard();ShowList(s,e);Tick();}
            catch(Exception ex){Status.Text="跳过失败 · "+ex.Message;}
        }
        void FineEdit(object sender,RoutedEventArgs e){
            try{
                var c=selected;
                if(c==null||!c.Ready||c.Processing||work!=null)return;
                if(!ReadRange(out var a,out var b))throw new InvalidOperationException(RangeNote.Text);
                var cast=SongCut.NormalizeCast(Performers.Text);
                bool original=KeepCaptions.IsChecked==true;
                if(!original && Type!="翻跳" && Roles.Visibility==Visibility.Visible &&
                    (RoleText.Text.Replace("\r","")!=c.RolesText || c.Singer.Count!=c.Rows.Count))
                    throw new InvalidOperationException("请先保存分句歌手，再打开时间轴。");
                if(!original && Type!="翻跳" && cast!="A-SOUL" && c.Singer.Values.Any(n=>n!="合唱"&&!cast.Contains(n)))
                    throw new InvalidOperationException("表演者与逐句歌手不一致，请先核对。");
                var selection=new PlaybackPage.SongSelection(c,a,b,
                    Track.Text.Trim(),Type,cast,original);
                ClosePreview();Review.Visibility=Visibility.Collapsed;
                PlaybackPage.EditSong(Window.GetWindow(this),selection);
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        void Dismiss(object s,RoutedEventArgs e)=>InvalidateReview();
        void Confirm(object s,RoutedEventArgs e){
            try{
                if(!OriginalRange()){RangeChanged();return;}
                if(string.IsNullOrWhiteSpace(Performers.Text))throw new InvalidOperationException("请先填写表演者");
                if(KeepCaptions.IsChecked!=true && Roles.Visibility==Visibility.Visible && Type!="翻跳" &&
                    (RoleText.Text.Replace("\r","")!=selected.RolesText || selected.Singer.Count!=selected.Rows.Count))
                    throw new InvalidOperationException("请先核对并保存分句歌手");
                var names=SongCut.NormalizeCast(Performers.Text);
                if(KeepCaptions.IsChecked!=true && Type!="翻跳" && names!="A-SOUL" && selected.Singer.Values.Any(n=>n!="合唱"&&!names.Contains(n)))
                    throw new InvalidOperationException("表演者与逐句歌手不一致，请先核对");
                var meta=SongCut.Metadata(selected.Source,Track.Text.Trim(),Type,names);
                confirmed=Track.Text.Trim()+"|"+Type+"|"+Performers.Text+"|"+KeepCaptions.IsChecked+"|"+RoleText.Text;
                Meta.Text=meta.Title+"\n"+meta.Source+"\n"+meta.Tags+"\n"+meta.Desc;
                Review.Visibility=Visibility.Visible;
                Review.UpdateLayout();Review.BringIntoView();
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        async void Submit(object s,RoutedEventArgs e){if(confirmed==Track.Text.Trim()+"|"+Type+"|"+Performers.Text+"|"+KeepCaptions.IsChecked+"|"+RoleText.Text)await Queue(true);}
        async void Encode(object s,RoutedEventArgs e)=>await Queue(false);
        async Task Queue(bool upload){
            var c=selected;string name=Track.Text.Trim(),kind=Type;
            if(!OriginalRange()){RangeChanged();return;}
            InvalidateReview();
            ClosePreview();playing=false;
            c.Cast=SongCut.NormalizeCast(Performers.Text);c.UseOriginal(KeepCaptions.IsChecked==true);
            bool queued=false;
            await Busy(async ct=>{
                await Task.Run(()=>c.Approve(name,kind,upload,ct),ct);
                queued=!ct.IsCancellationRequested;
                Status.Text=c.SourceLyrics?"已使用原画字幕":"已加入切片优先队列";
            });
            if(queued && AutoNext.IsChecked==true && NextSong.IsEnabled && IsVisible && (selected==c||selected==null))
                NextReview(NextSong,new RoutedEventArgs());
        }
        async void LocalExport(object s,RoutedEventArgs e){
            var c=selected;
            if(!ReadRange(out var a,out var b)||a<c.Start||b>c.End||a!=Math.Floor(a)||b!=Math.Floor(b)||!File.Exists(c.Saved)){
                Status.Text="另存需要原始片段和范围内的整秒时间。精确裁剪请用时间轴微调。";return;}
            var other=new SongCut{Start=(int)a-c.Start,End=(int)b-c.Start,Kind=Type,Track=Track.Text.Trim()};
            var folder=Path.Combine(Path.GetDirectoryName(c.Saved),"调整-"+DateTime.Now.ToString("yyyyMMddHHmmss"));
            SongTransfer.DataContext=other;
            try{await Busy(async ct=>{await Task.Run(()=>other.Inspect(c.Saved,folder,false,ct),ct);Status.Text="已另存为新片段";});}
            finally{SongTransfer.DataContext=selected;}
        }

        void EditLyrics(object sender,RoutedEventArgs e)
        {
            var menu=new ContextMenu{PlacementTarget=(Button)sender,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var item in new[]{"22632424 贝拉","22637261 嘉然","22625027 乃琳","30849777 心宜","30858592 思诺","Default 通用"})
            {
                if(!item.StartsWith("Default") && Path.GetFileName(SongCut.StylePath(item.Split(' ')[0]))=="Default.ass")continue;
                var entry=new MenuItem{Header=item.Split(' ')[1]+" · Aegisub"};
                entry.Click+=(_,__)=>{
                    try
                    {
                        var path=SongCut.StylePath(item.Split(' ')[0],true);
                        var exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Aegisub","aegisub.exe");
                        var app=File.Exists(exe)?new ProcessStartInfo(exe,"\""+path+"\""):new ProcessStartInfo(path);
                        app.UseShellExecute=true;
                        Process.Start(app);
                        Status.Text="保存后下次导出自动生效。可修改 Song 字体和配色，音高和位置由录播生成。";
                    }
                    catch(Exception ex) {Status.Text=ex.Message;}
                };
                menu.Items.Add(entry);
            }
            menu.IsOpen=true;
        }

        void OpenLibrary(object sender,RoutedEventArgs e)
        {
            try
            {
                SongCut.PrepareLibrary();
                Process.Start(new ProcessStartInfo(SongCut.Library){UseShellExecute=true});
                Status.Text="放入以曲名命名的伴奏或原曲，支持 MP3、FLAC、WAV、M4A、AAC、OGG、MP4。";
            }
            catch(Exception ex) { Status.Text=ex.Message; }
        }
        void RegisterKey(object sender,RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://acoustid.org/new-application"){UseShellExecute=true});
                Status.Text="登录并注册应用 kirakira，复制 Application API Key 到密钥框后保存。";
            }
            catch(Exception ex){Status.Text=ex.Message;}
        }
        void StoreKey(object sender,RoutedEventArgs e)
        {
            try
            {
                SongCut.SaveAppKey(AcoustBox.Password);
                AcoustBox.Password=SongCut.ReadAppKey();
                Status.Text=AcoustBox.Password.Length==0?"已清除应用密钥":"已保存，后台歌切和手动识曲将自动读取。";
            }
            catch(Exception ex){Status.Text=ex.Message;}
        }
    }
}
