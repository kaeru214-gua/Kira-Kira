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
            SongLayers.Error=message=>Status.Text=message;
            seekDelay.Tick+=(s,e)=>{seekDelay.Stop();RestartPreview();};
            Loaded+=(s,e)=>SyncSongs();
            Kind.ItemsSource=new[]{"待确认","翻唱","翻跳","唱跳","演唱","舞蹈"};
            Online.IsChecked=VideoCompressSettings.Current.PerformancesOnline;
            Loaded+=(s,e)=>{Tick();pulse.Start();};
            Unloaded+=(s,e)=>{pulse.Stop();ClosePreview();playing=false;Play.Content="播放";if(room!="")watch?.Cancel();};
            SizeChanged+=(s,e)=>ArrangeView();
            pulse.Tick+=(s,e)=>Tick();
            Performers.TextChanged+=(s,e)=>Review.Visibility=Visibility.Collapsed;
            KeepCaptions.Click+=(s,e)=>{Review.Visibility=Visibility.Collapsed;ClosePreview();Effects.IsEnabled=KeepCaptions.IsChecked!=true && Ass.IsEnabled;};
            Track.TextChanged+=(s,e)=>Review.Visibility=Visibility.Collapsed;
            Kind.SelectionChanged+=(s,e)=>Review.Visibility=Visibility.Collapsed;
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
            Grid.SetColumn(SongEditCard,wide?1:0);
            Grid.SetRow(SongEditCard,wide?0:1);
            SongEditCard.Margin=wide?new Thickness(10,0,0,0):new Thickness(0,10,0,0);
            ToList.Visibility=Visibility.Visible;
        }
        internal void OnlyPending(){FilterPending.IsChecked=true;Tick();}
        void Tick(){
            if(room=="" && SongCut.BatchState!="" && scanWork==null && scanSource=="")LiveState.Text=SongCut.BatchState;
            var cards=SongCut.Board.Values.Where(c=>!c.Ignored && (FilterPending.IsChecked!=true||c.Pending) && (room==""||SongCut.Room(c.Source)==room))
                .OrderByDescending(c=>c.Source==scanSource).ThenByDescending(c=>c.Source).ThenBy(c=>c.Start).ToList();
            var mark=string.Join("|",cards.Select(c=>c.Stem+"#"+c.Revision));
            if(mark!=stamp){
                stamp=mark;setting=true;
                Candidates.ItemsSource=cards;
                if(selected!=null && !cards.Contains(selected)){selected=null;ClosePreview();}
                Candidates.SelectedItem=selected;setting=false;
                ArrangeView();
            }
            Empty.Visibility=cards.Count==0?Visibility.Visible:Visibility.Collapsed;
            if(work==null && SongTransfer.DataContext!=selected)SongTransfer.DataContext=selected;
            if(selected!=null && shown!=selected.Revision)Bind();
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
            if(scanWork!=null && !cut.Ready){Candidates.SelectedItem=null;Status.Text="片段还在处理中，完成后即可编辑。";return;}
            selected=cut;playing=false;ClosePreview();Play.Content="播放";Status.Text="";Bind();ArrangeView();Details.ScrollToHome();if(Play.IsEnabled)PlayClick(s:Play,e:new RoutedEventArgs());
        }
        void Bind(){
            var c=selected;shown=c.Revision;
            if(work==null)SongTransfer.DataContext=c;
            Track.Text=c.Track;Kind.SelectedItem=c.Kind;
            Performers.Text=c.Cast;
            KeepCaptions.IsChecked=c.SourceLyrics;
            Roles.Visibility=c.Rows.Count>0 && (c.Singer.Count>0 || c.CastIssue!="")?Visibility.Visible:Visibility.Collapsed;
            RoleText.Text=c.RolesText;
            Begin.Text=TimeSpan.FromSeconds(c.Start).ToString("c");Finish.Text=TimeSpan.FromSeconds(c.End).ToString("c");
            Info.Text=Path.GetFileName(c.Source)+"\n"+c.Note+"\n"+c.Provider+" "+c.Artist+" "+c.Recognition+"\n"+c.VoiceReport;
            Summary.Text=c.SourceLyrics?(File.Exists(c.PreparedAss)?"已有备用字幕 · 保留原画，不叠字":"保留原画 · 可继续匹配歌词"):c.Kind=="翻跳"?"翻跳不添加歌词":File.Exists(c.PreparedAss)?"歌词字幕已准备 · 投稿前请核对":"暂未取得字幕";
            Ass.IsEnabled=File.Exists(c.PreparedAss);
            Effects.IsEnabled=!c.SourceLyrics && Ass.IsEnabled && File.Exists(c.Saved);
            if(Ass.IsEnabled && !File.Exists(c.Saved))Summary.Text+=" · 原始切片不可用，无法切换字幕";
            Editor.IsEnabled=c.Ready && work==null;
            Review.Visibility=Visibility.Collapsed;
            Play.IsEnabled=File.Exists(c.Source)||File.Exists(c.Saved)||File.Exists(c.Rendered);
            if(preview==null){
                setting=true;Position.Maximum=Math.Max(1,c.End-c.Start);Position.Value=0;setting=false;
            }
        }
        void ResizePreview(object sender,SizeChangedEventArgs e){
            if(e.WidthChanged)FitPreview();
        }
        void FitPreview(){
            if(Player.ActualWidth>0 && ActualHeight>0)
                Player.Height=Math.Max(110,Math.Min(ActualHeight*.53,Player.ActualWidth*9/16));
        }
        void ClosePreview(){
            subtitlePulse.Stop();SongLayers.ClearLayers();
            seekDelay.Stop();stream?.Dispose();stream=null;playing=false;Play.Content="播放";
            setting=true;Position.Value=0;setting=false;
        }
        void ShowList(object s,RoutedEventArgs e){ClosePreview();playing=false;selected=null;Candidates.SelectedIndex=-1;ArrangeView();}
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
                }else preview.SetPause(playing);
                playing=!playing;Play.Content=playing?"暂停":"播放";
            }catch(Exception fail){ClosePreview();Status.Text=fail.Message;}
        }
        void Seek(object s,RoutedPropertyChangedEventArgs<double> e){
            if(!setting && preview!=null){seekDelay.Stop();seekDelay.Start();}
        }
        void Cancel(object s,RoutedEventArgs e){(work??scanWork)?.Cancel();}
        async Task Busy(Func<CancellationToken,Task> fn){
            if(work!=null)return;
            work=new CancellationTokenSource();Open.IsEnabled=Editor.IsEnabled=false;
            Stop.Visibility=Visibility.Visible;
            try{await fn(work.Token);}
            catch(OperationCanceledException){Status.Text="已取消";}
            catch(Exception ex){Status.Text=ex.Message;}
            finally{work.Dispose();work=null;Open.IsEnabled=scanWork==null;Stop.Visibility=scanWork==null?Visibility.Collapsed:Visibility.Visible;Tick();if(selected!=null)Bind();}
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
                int count=await Task.Run(()=>SongCut.ScanRecording(file,folder,online,key,ct,progress,autoOwner),ct);
                ct.ThrowIfCancellationRequested();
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
        SongCut heard,heardFor;
        async void ListenAgain(object sender,RoutedEventArgs e){
            if(Online.IsChecked!=true){Status.Text="请先开启在线识曲";return;}
            var c=selected;
            if(c==null || !c.Ready || c.Processing)return;
            string token=KeyBox.Password, old=Track.Text,kind=Type,cast=Performers.Text;
            bool keep=KeepCaptions.IsChecked==true;
            SongCut answer=null;
            await Busy(async ct=>{
                ClosePreview();Status.Text="正在重新听歌…";
                answer=await Task.Run(()=>c.ListenAgain(token,ct),ct);
            });
            if(selected!=c)return;
            Track.Text=old;Kind.SelectedItem=kind;Performers.Text=cast;KeepCaptions.IsChecked=keep;
            if(answer==null)return;
            heardFor=c;heard=answer;
            if(answer.Track==""){Status.Text=answer.Recognition+" · 已保留原曲名";return;}
            Track.Text=answer.Track;
            Status.Text="候选曲名「"+answer.Track+"」 "+answer.Artist+" · "+answer.Recognition+"。核对后点「匹配歌词」。";
        }
        void SaveCorrection(object sender,RoutedEventArgs e){
            if(selected==null||selected.Processing)return;
            try{var text=Track.Text.Trim();selected.RememberSong(text);
                Status.Text=text.Length==0?"已清除校正":"已记录本片曲名 · 重新听歌可跳过校正，清空曲名再点可撤销";}
            catch(Exception){Status.Text="请检查曲名和原文件。";}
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
                Text=c.Rows.Count==0?"尚无对齐结果，请先匹配歌词":"命中 "+good+"     待复核 "+(c.Rows.Count-good)+"     未匹配 "+Math.Max(c.Unmatched,c.MissingLines.Count)};
            header.Children.Add(caption);
            var filter=new CheckBox{Content="只看待复核和未匹配",Margin=new Thickness(0,9,0,9)};
            header.Children.Add(filter);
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
                        c.AdjustClock(first.at,to,pins.Count>1?(int?)pins[1].at:null,pins.Count>1?(int?)Read(pins[1].input):null);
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
            void Fill(){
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
                    heardFor=c;heard=choice;Track.Text=choice.Track;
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
            heardFor=c;heard=answer;Track.Text=answer.Track;
            Status.Text=answer.Provider+" · "+answer.Artist+"，请核对后再匹配歌词。";
        }
        async void Recheck(object s,RoutedEventArgs e){
            if(Online.IsChecked!=true){Status.Text="请先在下方开启在线识曲";return;}
            var c=selected;if(c==null||!c.Ready||c.Processing)return;
            c.UseOriginal(KeepCaptions.IsChecked==true);
            if(Type=="翻跳" || Type=="舞蹈"){Status.Text="请选择演唱类型后再匹配";return;}
            string track=Track.Text.Trim(),kind=Type,token=KeyBox.Password,cast=Performers.Text;
            var hint=heardFor==c?heard:null;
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
                ClosePreview();selected.UseOriginal(false);selected.Singer.Clear();selected.Rows.Clear();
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
        void Ignore(object s,RoutedEventArgs e){selected.SkipCard();ShowList(s,e);Tick();}
        void FineEdit(object sender,RoutedEventArgs e){
            try{
                var c=selected;
                if(c==null||!c.Ready||c.Processing||work!=null)return;
                if(!TimeSpan.TryParse(Begin.Text,out var a)||!TimeSpan.TryParse(Finish.Text,out var b)||
                    a.TotalSeconds<0||b<=a)throw new InvalidOperationException("请检查起点和终点。");
                var cast=SongCut.NormalizeCast(Performers.Text);
                bool original=KeepCaptions.IsChecked==true;
                if(!original && Type!="翻跳" && Roles.Visibility==Visibility.Visible &&
                    (RoleText.Text.Replace("\r","")!=c.RolesText || c.Singer.Count!=c.Rows.Count))
                    throw new InvalidOperationException("请先保存分句歌手，再打开时间轴。");
                if(!original && Type!="翻跳" && cast!="A-SOUL" && c.Singer.Values.Any(n=>n!="合唱"&&!cast.Contains(n)))
                    throw new InvalidOperationException("表演者与逐句歌手不一致，请先核对。");
                var selection=new PlaybackPage.SongSelection(c,a.TotalSeconds,b.TotalSeconds,
                    Track.Text.Trim(),Type,cast,original);
                ClosePreview();Review.Visibility=Visibility.Collapsed;
                PlaybackPage.EditSong(Window.GetWindow(this),selection);
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        void Dismiss(object s,RoutedEventArgs e)=>Review.Visibility=Visibility.Collapsed;
        void Confirm(object s,RoutedEventArgs e){
            try{
                if(selected==null)return;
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
            }catch(Exception ex){Status.Text=ex.Message;}
        }
        async void Submit(object s,RoutedEventArgs e){if(confirmed==Track.Text.Trim()+"|"+Type+"|"+Performers.Text+"|"+KeepCaptions.IsChecked+"|"+RoleText.Text)await Queue(true);}
        async void Encode(object s,RoutedEventArgs e)=>await Queue(false);
        async Task Queue(bool upload){
            var c=selected;string name=Track.Text.Trim(),kind=Type;
            if(Begin.Text!=TimeSpan.FromSeconds(c.Start).ToString("c")||Finish.Text!=TimeSpan.FromSeconds(c.End).ToString("c")){
                Status.Text="修改时间后请另存片段并重新识别";return;}
            ClosePreview();playing=false;
            c.Cast=SongCut.NormalizeCast(Performers.Text);c.UseOriginal(KeepCaptions.IsChecked==true);
            await Busy(async ct=>{await Task.Run(()=>c.Approve(name,kind,upload,ct),ct);Status.Text=c.SourceLyrics?"已使用原画字幕":"已加入切片优先队列";});
        }
        async void LocalExport(object s,RoutedEventArgs e){
            var c=selected;
            if(!TimeSpan.TryParse(Begin.Text,out var a)||!TimeSpan.TryParse(Finish.Text,out var b)||b<=a||a.TotalSeconds<c.Start||b.TotalSeconds>c.End){
                Status.Text="请在当前片段范围内设置起止时间";return;}
            var other=new SongCut{Start=(int)a.TotalSeconds-c.Start,End=(int)b.TotalSeconds-c.Start,Kind=Type,Track=Track.Text.Trim()};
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
