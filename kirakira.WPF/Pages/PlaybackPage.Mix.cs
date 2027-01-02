#nullable enable
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Newtonsoft.Json;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        sealed class MixRow:System.ComponentModel.INotifyPropertyChanged{
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public void SetEnd(string value){if(Finish=="0"||Finish=="0.000"||Finish==ClipLayer.N(0)){Finish=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Finish)));}}
            public void SetPoster(BitmapSource? image){Poster=image;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Poster)));}
            public string File="";
            [JsonIgnore] public string Name=>Path.GetFileName(File);
            public string Begin{get;set;}="";
            public string Finish{get;set;}="";
            public string Rate{get;set;}="1";
            public string Hold{get;set;}="0";
            [JsonIgnore] public BitmapSource? Poster{get;set;}
        }
        sealed class MixDocument{
            public MixRow[] Items=Array.Empty<MixRow>();
            public int Quality,Transition;
            public bool Denoise,Balance;
            public string Inset="";
            public int Corner;
            public double InsetTime,InsetWidth=.28;
        }
        static MixDocument ReadMix(string path)=>ReadMixCore(path,null);
        static MixDocument ReadMixCore(string path,Func<string,string>? relink){
            if(new FileInfo(path).Length>128*1024)throw new InvalidDataException("混剪工程文件过大。");
            var doc=JsonConvert.DeserializeObject<MixDocument>(File.ReadAllText(path),new JsonSerializerSettings{
                TypeNameHandling=TypeNameHandling.None,MetadataPropertyHandling=MetadataPropertyHandling.Ignore,MaxDepth=8});
            if(doc?.Items==null||doc.Items.Length<1||doc.Items.Length>12||doc.Quality<0||doc.Quality>2||doc.Transition<0||doc.Transition>3)
                throw new InvalidDataException("混剪工程格式不正确。");
            var links=new System.Collections.Generic.Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string Link(string original){
                if(!System.Text.RegularExpressions.Regex.IsMatch(original,@"^[a-zA-Z]:[\\/]")||original.IndexOf(':',2)>=0||
                   original.Any(char.IsControl)||TimelineInput.Kind(original)!="video")throw new InvalidDataException("混剪只接受本地视频。");
                if(File.Exists(original)||relink==null)return original;
                if(!links.TryGetValue(original,out var target))links.Add(original,target=relink(original));
                return target;
            }
            if(!string.IsNullOrEmpty(doc.Inset))doc.Inset=Link(doc.Inset);
            if(doc.Inset==null||doc.Corner<0||doc.Corner>3||!(doc.InsetTime>=0&&doc.InsetTime<864000&&doc.InsetWidth>=.15&&doc.InsetWidth<=.6)
                ||(doc.Inset.Length>0&&(!System.Text.RegularExpressions.Regex.IsMatch(doc.Inset,@"^[a-zA-Z]:[\\/]")||doc.Inset.IndexOf(':',2)>=0||TimelineInput.Kind(doc.Inset)!="video"||!File.Exists(doc.Inset))))
                throw new InvalidDataException("请检查画中画文件、时间与位置。");
            foreach(var row in doc.Items){
                if(row!=null&&!string.IsNullOrEmpty(row.File))row.File=Link(row.File);
                if(row==null||string.IsNullOrWhiteSpace(row.File)||!System.Text.RegularExpressions.Regex.IsMatch(row.File,@"^[a-zA-Z]:[\\/]")
                    ||row.File.IndexOf(':',2)>=0||TimelineInput.Kind(row.File)!="video"
                    ||!File.Exists(row.File))throw new InvalidDataException("工程中的视频不存在或不是支持的本地文件。");
                if(row.Begin==null||row.Finish==null||row.Rate==null||row.Hold==null||!Seconds(row.Begin,out var a)||!Seconds(row.Finish,out var b)||b<=a
                    ||!Seconds(row.Rate,out var r)||r<.5||r>2||!Seconds(row.Hold,out var h)||h>10)
                    throw new InvalidDataException("请检查工程里的时间、定格或倍速。");
            }
            return doc;
        }
        MixDocument? assembly;
        int assemblyVersion;
        CancellationTokenSource? stillJob;
        MixRow? selectedMix;
        Border? mixPointer;
        double mixTime;
        void ReturnFromMix(object sender,System.Windows.Input.MouseButtonEventArgs e){
            e.Handled=true;StopMixStill();
        }
        void StopMixStill(){
            stillJob?.Cancel();stillJob=null;selectedMix=null;
            if(mixPointer?.Parent is Grid old)old.Children.Remove(mixPointer);
            mixPointer=null;
            CutMixHere.IsEnabled=false;AssemblyStill.Visibility=Visibility.Collapsed;AssemblyFrame.Source=null;
        }
        void SplitMixHere(object sender,RoutedEventArgs e){
            if(selectedMix!=null)DivideMix(selectedMix,mixTime);
        }
        void DivideMix(MixRow row,double point){
            var doc=assembly;
            if(doc==null||exporting||projectBusy||doc.Items.Length>=12||!doc.Items.Contains(row)||
               !Seconds(row.Begin,out var a)||!Seconds(row.Finish,out var b)||!Seconds(row.Rate,out var rate)||
               !TimelineInput.CanSplit(a,b,point,rate))return;
            var next=new MixRow{File=row.File,Begin=ClipLayer.N(point),Finish=row.Finish,Rate=row.Rate,Hold=row.Hold};
            row.Finish=next.Begin;row.Hold="0";
            var all=doc.Items.ToList();all.Insert(all.IndexOf(row)+1,next);doc.Items=all.ToArray();DrawAssembly();
        }
        async void InspectMix(MixRow row,Border tile,double fraction){
            if(exporting||projectBusy||assembly==null||editSession==null||CameraBusy||tile.Child is not Grid panel||
                !Seconds(row.Begin,out var a)||!Seconds(row.Finish,out var b)||!Seconds(row.Rate,out var rate)||!Seconds(row.Hold,out var hold))return;
            StopMixStill();StopShuttle();StopAudioSample();StopSounds();previewPlayer?.SetPause(true);
            rangePlaying=false;queuePreview=null;cueStop=null;repeatFrom=null;
            fraction=Math.Max(0,Math.Min(1,fraction));
            selectedMix=row;
            mixTime=Math.Round(Math.Min(b,a+fraction*(b-a+hold*rate)),3);
            CutMixHere.IsEnabled=assembly.Items.Length<12&&TimelineInput.CanSplit(a,b,mixTime,rate);
            mixPointer=new Border{Width=3,HorizontalAlignment=HorizontalAlignment.Left,IsHitTestVisible=false,
                Margin=new Thickness(Math.Max(0,(tile.ActualWidth-3)*fraction),0,0,0)};
            mixPointer.SetResourceReference(Border.BackgroundProperty,"MacAccentBrush");
            panel.Children.Add(mixPointer);
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            stillJob=job;
            AssemblyStill.Visibility=Visibility.Visible;
            string label=row.Name+"  ·  "+FineTime(mixTime);
            AssemblyClock.Text="取帧中  ·  "+label;
            var at=Math.Max(a,Math.Min(b-.045,mixTime));
            try{
                var frame=await Task.Run(()=>{
                    var info=MediaProbe.Probe(row.File);
                    if(info==null||info.Width<=0||info.Height<=0)return null;
                    double zoom=Math.Min(800d/info.Width,450d/info.Height);
                    return ClipFrame(row.File,at,job.Token,Math.Max(2,(int)(info.Width*zoom)),Math.Max(2,(int)(info.Height*zoom)));
                },job.Token);
                if(job.IsCancellationRequested||stillJob!=job)return;
                AssemblyFrame.Source=frame;
                AssemblyClock.Text=(frame==null?"取帧失败 · ":"原片 · ")+label+"  ·  点击返回";
            }catch(Exception ex){
                if(!job.IsCancellationRequested&&stillJob==job)AssemblyClock.Text="无法读取此帧，点击返回。"+ex.Message;
            }finally{if(stillJob==job)stillJob=null;}
        }
        void ClearAssembly(object sender,RoutedEventArgs e){
            if(assembly!=null&&MessageBox.Show("清空混剪条？尚未保存的混剪顺序会丢失，原文件不变。","清空混剪条",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                ResetMix();
        }
        void ResetMix(){
            StopMixStill();
            ++assemblyVersion;assembly=null;
            MixDock.Visibility=Visibility.Collapsed;MixLane.Children.Clear();MixLane.ColumnDefinitions.Clear();
        }
        void TakeRange(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||!editingLocal||songEdit!=null||source.Dvr||!ValidRange()||!File.Exists(source.Path))return;
            assembly??=new MixDocument{Balance=true};
            if(assembly.Items.Length>=12){ClipHint.Text="混剪上限 12 段。";return;}
            assembly.Items=assembly.Items.Append(new MixRow{File=source.Path,Begin=ClipLayer.N(left),Finish=ClipLayer.N(right)}).ToArray();
            DrawAssembly();
        }
        void EditAssembly(object sender,RoutedEventArgs e)=>MultiVideo();
        async void MixFiles(object sender,DragEventArgs e){
            if(!e.Data.GetDataPresent(DataFormats.FileDrop)||e.Data.GetData(DataFormats.FileDrop) is not string[] files)return;
            e.Handled=true;
            if(assembly==null||exporting||projectBusy||files.Length==0)return;
            if(files.Length+assembly.Items.Length>12||files.Any(f=>TimelineInput.Kind(f)!="video")){
                ClipHint.Text="请只拖入视频，混剪上限 12 段。";return;
            }
            var version=assemblyVersion;
            try{
                ClipHint.Text="正在读取混剪视频…";
                var list=await Task.Run(()=>files.Select(path=>{
                    var meta=MediaProbe.Probe(path);
                    if(meta==null||meta.Width<=0||meta.DurationSec<.5)throw new InvalidDataException("无法读取视频或不足半秒。");
                    return new MixRow{File=path,Begin="0",Finish=ClipLayer.N(meta.DurationSec)};
                }).ToArray());
                if(assemblyVersion!=version||assembly==null||exporting)return;
                assembly.Items=assembly.Items.Concat(list).ToArray();DrawAssembly();
            }catch(Exception ex){if(assemblyVersion==version)ClipHint.Text=ex.Message;}
        }
        void DrawAssembly(){
            StopMixStill();
            ++assemblyVersion;
            MixLane.Children.Clear();MixLane.ColumnDefinitions.Clear();
            if(assembly==null||assembly.Items.Length==0){ResetMix();return;}
            var doc=assembly;
            MixDock.Visibility=Visibility.Visible;
            ClipHint.Text="混剪条 · "+doc.Items.Length+" 段。点色块看原片，再点分割。拖动换序，右键移除。用「混剪与导出」保存工程或导出。";
            foreach(var row in doc.Items){
                if(!Seconds(row.Begin,out double a)||!Seconds(row.Finish,out double b)||!Seconds(row.Rate,out double r)||!Seconds(row.Hold,out double hold))continue;
                double length=(b-a)/r+hold;
                MixLane.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(Math.Max(.1,length),GridUnitType.Star),MinWidth=18});
                var tile=new Border{CornerRadius=new CornerRadius(6),Margin=new Thickness(1),ClipToBounds=true,AllowDrop=true,
                    ToolTip=row.Name+" · "+FineTime(a)+" → "+FineTime(b),Child=new TextBlock{Text=$"{Array.IndexOf(doc.Items,row)+1}  {row.Name} · {length:0.#}s",
                    Margin=new Thickness(5,0,5,0),VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis}};
                Point? start=null;
                var title=tile.Child;tile.Child=null;
                var panel=new Grid();panel.Children.Add(title);tile.Child=panel;
                tile.MouseLeftButtonUp+=(_,ev)=>{
                    if(start==null||!doc.Items.Contains(row))return;
                    start=null;ev.Handled=true;
                    InspectMix(row,tile,ev.GetPosition(tile).X/Math.Max(1,tile.ActualWidth));
                };
                tile.SetResourceReference(BackgroundProperty,"MacAccentSoftBrush");
                Grid.SetColumn(tile,MixLane.Children.Count);MixLane.Children.Add(tile);
                tile.MouseLeftButtonDown+=(_,ev)=>start=ev.GetPosition(tile);
                tile.MouseMove+=(_,ev)=>{
                    if(start is not Point origin||ev.LeftButton!=System.Windows.Input.MouseButtonState.Pressed||(ev.GetPosition(tile)-origin).Length<6)return;
                    start=null;DragDrop.DoDragDrop(tile,new DataObject(typeof(MixRow),row),DragDropEffects.Move);
                };
                tile.Drop+=(_,ev)=>{
                    ev.Handled=true;
                    if(exporting||ev.Data.GetData(typeof(MixRow)) is not MixRow from||from==row||!doc.Items.Contains(from))return;
                    int at=Array.IndexOf(doc.Items,row);
                    var list=doc.Items.ToList();list.Remove(from);list.Insert(at,from);doc.Items=list.ToArray();DrawAssembly();
                };
                tile.MouseRightButtonUp+=(_,ev)=>{
                    ev.Handled=true;
                    double point=a+Math.Round(Math.Min(b-a,ev.GetPosition(tile).X/Math.Max(1,tile.ActualWidth)*length*r),3);
                    var menu=new ContextMenu{PlacementTarget=tile};
                    var split=new MenuItem{Header="在 "+FineTime(point)+" 分割",IsEnabled=doc.Items.Length<12&&TimelineInput.CanSplit(a,b,point,r)};
                    split.Click+=(_,__)=>{if(doc==assembly)DivideMix(row,point);};
                    var remove=new MenuItem{Header="移除并衔接后段"};
                    remove.Click+=(_,__)=>{if(doc==assembly&&!exporting){doc.Items=doc.Items.Where(x=>x!=row).ToArray();DrawAssembly();}};
                    menu.Items.Add(split);menu.Items.Add(remove);menu.IsOpen=true;
                };
            }
        }
        void MultiVideo()=>MultiVideo(null);
        void MultiVideo(string[]? dropped){
            if(exporting||projectBusy)return;
            ++assemblyVersion;
            var resume=dropped==null?assembly:null;
            if(dropped!=null&&assembly!=null&&MessageBox.Show("打开新混剪会替换当前混剪条，请确认已经保存。","打开混剪",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var panel=new DockPanel{Margin=new Thickness(16)};
            var window=Sheet("跨视频混剪",panel);
            window.Width=Math.Min(1060,SystemParameters.WorkArea.Width-42);
            previewPlayer?.SetPause(true);StopShuttle();StopSounds();
            var options=new WrapPanel();DockPanel.SetDock(options,Dock.Top);panel.Children.Add(options);
            var bar=new WrapPanel();DockPanel.SetDock(bar,Dock.Bottom);panel.Children.Add(bar);
            var hint=new TextBlock{Text="拖入视频 → 点底部色块选切点 → 在此分割。拖动色块换序，双击表格微调。保留原有贴纸和字幕请先导出。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)};
            DockPanel.SetDock(hint,Dock.Top);panel.Children.Add(hint);
            var strip=new Grid{Height=54,Margin=new Thickness(0,0,0,7)};
            DockPanel.SetDock(strip,Dock.Bottom);panel.Children.Add(strip);
            var grid=SheetGrid(panel,("画面","Poster",90),("视频","Name",0),("开始秒","Begin",108),("结束秒","Finish",108),("倍速","Rate",64),("定格秒","Hold",74));
            grid.SelectionMode=DataGridSelectionMode.Extended;
            var rows=new ObservableCollection<MixRow>();grid.ItemsSource=rows;
            var cancel=new CancellationTokenSource();
            var ct=cancel.Token;bool busy=false;
            window.Closed+=(_,__)=>{cancel.Cancel();if(!busy)cancel.Dispose();};
            using var posters=new SemaphoreSlim(1,1);
            async void Add(string file,double a,double b,MixRow? loaded=null){
                if(rows.Count>=12){hint.Text="混剪最多 12 段，多余片段未添加。";return;}
                var row=loaded??new MixRow{File=file,Begin=ClipLayer.N(a),Finish=ClipLayer.N(b)};
                rows.Add(row);
                try{
                    await posters.WaitAsync(ct);
                    try{
                        if(b<=a){
                            double duration=await Task.Run(()=>MediaProbe.Probe(file)?.DurationSec??0,ct);
                            if(ct.IsCancellationRequested)return;
                            if(duration<=a){rows.Remove(row);hint.Text="无法读取 "+Path.GetFileName(file);return;}
                            row.SetEnd(ClipLayer.N(duration));
                        }
                        row.SetPoster(await Task.Run(()=>VideoPoster(file,a),ct));if(!ct.IsCancellationRequested)Paint();
                    }
                    finally{if(!ct.IsCancellationRequested)posters.Release();}
                }catch(OperationCanceledException){}
                catch(Exception ex){if(!ct.IsCancellationRequested)hint.Text=ex.Message;}
            }
            double Duration(MixRow row){
                if(!Seconds(row.Begin,out var a)||!Seconds(row.Finish,out var b)||!Seconds(row.Rate,out var r)||
                    !Seconds(row.Hold,out var h)||r<.5||r>2||b<=a||b-a>864000||h>10)return 0;
                return (b-a)/r+h;
            }
            var cut=new TextBox{Width=78,Margin=new Thickness(0,5,5,5),ToolTip="原视频中的切点（秒），也可点击底部分段条选择"};
            void Paint(){
                strip.Children.Clear();strip.ColumnDefinitions.Clear();
                foreach(var row in rows){
                    double span=Duration(row);
                    strip.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(Math.Max(.1,span),GridUnitType.Star),MinWidth=24});
                    var tile=new Border{CornerRadius=new CornerRadius(5),Margin=new Thickness(1),ClipToBounds=true,
                        ToolTip=row.Name+" · "+ClipLayer.N(span)+" 秒 · 单击定位切点，拖动换序",AllowDrop=true,
                        Child=new TextBlock{Text=$"{rows.IndexOf(row)+1}   {span:0.#}s",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis}};
                    tile.SetResourceReference(BackgroundProperty,grid.SelectedItem==row?"MacSeparatorBrush":"MacControlBrush");
                    Grid.SetColumn(tile,strip.Children.Count);strip.Children.Add(tile);
                    Point? start=null;
                    tile.MouseLeftButtonDown+=(_,ev)=>{start=ev.GetPosition(tile);};
                    tile.MouseMove+=(_,ev)=>{
                        if(start is not Point origin||ev.LeftButton!=System.Windows.Input.MouseButtonState.Pressed||(ev.GetPosition(tile)-origin).Length<6)return;
                        start=null;DragDrop.DoDragDrop(tile,new DataObject(typeof(MixRow),row),DragDropEffects.Move);
                    };
                    tile.Drop+=(_,ev)=>{
                        ev.Handled=true;
                        if(!busy&&ev.Data.GetData(typeof(MixRow)) is MixRow from&&rows.Contains(from)&&rows.Contains(row)){
                            grid.CommitEdit();grid.CommitEdit();rows.Move(rows.IndexOf(from),rows.IndexOf(row));grid.SelectedItem=from;
                        }
                    };
                    tile.MouseLeftButtonUp+=(_,ev)=>{
                        if(start==null||busy)return;
                        start=null;
                        double at=ev.GetPosition(tile).X/Math.Max(1,tile.ActualWidth);
                        grid.SelectedItem=row;grid.ScrollIntoView(row);
                        if(Seconds(row.Begin,out var a)&&Seconds(row.Finish,out var b)&&Seconds(row.Rate,out var rate)&&b>a)
                            cut.Text=ClipLayer.N(Math.Min(b,a+span*rate*at));
                    };
                }
            }
            rows.CollectionChanged+=(_,__)=>Paint();
            grid.SelectionChanged+=(_,__)=>{cut.Clear();Paint();};
            grid.CellEditEnding+=(_,__)=>Dispatcher.BeginInvoke(new Action(Paint));
            options.Children.Add(new TextBlock{Text="切点（秒）",VerticalAlignment=VerticalAlignment.Center});
            options.Children.Add(cut);
            SheetButton(options,"在此分割",()=>{
                grid.CommitEdit();grid.CommitEdit();
                if(grid.SelectedItem is not MixRow x||rows.Count>=12||!Seconds(x.Begin,out var a)||!Seconds(x.Finish,out var b)||
                    !Seconds(x.Rate,out var r)||!Seconds(cut.Text,out var p)||!TimelineInput.CanSplit(a,b,p,r)){
                    hint.Text="点击底部色块选切点，分割后每段至少半秒，最多 12 段。";return;
                }
                var tail=new MixRow{File=x.File,Begin=ClipLayer.N(p),Finish=x.Finish,Rate=x.Rate,Hold=x.Hold};
                x.Finish=tail.Begin;x.Hold="0";
                int dest=rows.IndexOf(x)+1;
                Add(tail.File,p,b,tail);rows.Move(rows.Count-1,dest);grid.Items.Refresh();grid.SelectedItem=tail;
            });
            panel.AllowDrop=true;
            panel.Drop+=(_,e)=>{
                if(busy||!e.Data.GetDataPresent(DataFormats.FileDrop)||e.Data.GetData(DataFormats.FileDrop) is not string[] files)return;
                e.Handled=true;
                foreach(string path in files){
                    if(TimelineInput.Kind(path)=="video"&&File.Exists(path))Add(path,0,0);
                    else hint.Text="混剪条仅接收视频。请用「打开工程」载入混剪工程。";
                }
            };
            var mixPath=dropped?.Length==1&&TimelineInput.Kind(dropped[0])=="mix"?dropped[0]:null;
            if(resume!=null)foreach(var old in resume.Items){
                Seconds(old.Begin,out var a);Seconds(old.Finish,out var b);
                Add(old.File,a,b,new MixRow{File=old.File,Begin=old.Begin,Finish=old.Finish,Rate=old.Rate,Hold=old.Hold});
            }
            else if(dropped!=null&&mixPath==null)foreach(var path in dropped)Add(path,0,0);
            else if(mixPath==null&&editingLocal&&!source.Dvr&&File.Exists(source.Path)){
                if(Segments.Items.Count>0)foreach(var seg in Segments.Items.Cast<Segment>())Add(source.Path,seg.Start,seg.End);
                else if(ValidRange())Add(source.Path,left,right);
            }
            SheetButton(options,"添加视频",()=>{
                var d=new OpenFileDialog{Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm;*.m4v;*.avi",Multiselect=true};
                if(d.ShowDialog(window)!=true)return;
                foreach(var file in d.FileNames){
                    if(rows.Count>=12){hint.Text="已达 12 段上限。";break;}
                    try{Add(file,0,0);}catch(Exception ex){hint.Text=ex.Message;}
                }
            });
            void Move(int dir){int i=grid.SelectedIndex;if(i>=0&&i+dir>=0&&i+dir<rows.Count)rows.Move(i,i+dir);}
            SheetButton(options,"上移",()=>Move(-1));SheetButton(options,"下移",()=>Move(1));
            SheetButton(options,"复制片段",()=>{
                grid.CommitEdit();grid.CommitEdit();
                if(grid.SelectedItem is MixRow x&&rows.Count<12)
                    rows.Insert(grid.SelectedIndex+1,new MixRow{File=x.File,Begin=x.Begin,Finish=x.Finish,Rate=x.Rate,Hold=x.Hold,Poster=x.Poster});
                else hint.Text="请选择要复制的片段，最多 12 段。";
            });
            SheetButton(options,"移除所选",()=>{foreach(var x in grid.SelectedItems.Cast<MixRow>().ToArray())rows.Remove(x);});
            var quality=new ComboBox{ItemsSource=new[]{"跟随首段","720p · 30 帧","1080p · 30 帧"},SelectedIndex=0,MinWidth=125,Margin=new Thickness(0,4,9,4),
                ToolTip="跟随首段的画幅与帧率，最高 1080p、60 帧。其余视频保留比例补边。"};
            options.Children.Add(quality);
            var denoise=new CheckBox{Content="轻度降噪",ToolTip="适合对白，有音乐时建议关闭",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
            bar.Children.Add(denoise);
            var effect=new ComboBox{ItemsSource=new[]{"直接拼接","淡入淡出","叠化","模糊过渡"},SelectedIndex=0,MinWidth=110,Margin=new Thickness(0,4,9,4)};
            var balance=new CheckBox{Content="平衡各段响度",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
            bar.Children.Add(effect);bar.Children.Add(balance);
            string inset="";
            var corner=new ComboBox{ItemsSource=new[]{"右上","左上","右下","左下"},SelectedIndex=0,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3)};
            var pipStart=new TextBox{Width=55,Text="0",ToolTip="成片中的开始秒",VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(2,6,2,6)};
            var pipScale=new Slider{Width=75,Minimum=15,Maximum=60,Value=28,VerticalAlignment=VerticalAlignment.Center,ToolTip="画中画宽度占比 15% 至 60%"};
            var pipOptions=new StackPanel{Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed};
            var pip=SheetButton(options,"＋ 画中画",()=>{
                if(inset!=""){inset="";return;}
                var d=new OpenFileDialog{Title="选择叠加视频（静音）",Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm;*.m4v;*.avi"};
                if(d.ShowDialog(window)==true)inset=d.FileName;
            });
            pipOptions.Children.Add(corner);pipOptions.Children.Add(new TextBlock{Text="起始秒",VerticalAlignment=VerticalAlignment.Center});pipOptions.Children.Add(pipStart);pipOptions.Children.Add(pipScale);
            options.Children.Add(pipOptions);
            void ShowInset(){
                pip.Content=inset==""?"＋ 画中画":"移除画中画";
                pip.ToolTip=inset==""?"叠加静音视频，可设置位置、开始秒和大小。":inset;
                pipOptions.Visibility=inset==""?Visibility.Collapsed:Visibility.Visible;
            }
            pip.Click+=(_,__)=>ShowInset();
            if(resume!=null){
                quality.SelectedIndex=resume.Quality;effect.SelectedIndex=resume.Transition;
                denoise.IsChecked=resume.Denoise;balance.IsChecked=resume.Balance;
                inset=resume.Inset;corner.SelectedIndex=resume.Corner;pipScale.Value=resume.InsetWidth*100;pipStart.Text=ClipLayer.N(resume.InsetTime);ShowInset();
            }
            if(mixPath!=null)window.Loaded+=(_,__)=>OpenMix(mixPath);
            SheetButton(options,"保存工程",()=>{
                grid.CommitEdit();grid.CommitEdit();
                if(!rows.Any()||rows.Any(x=>!Seconds(x.Begin,out var a)||!Seconds(x.Finish,out var b)||b<=a||
                    !Seconds(x.Rate,out var r)||r<.5||r>2||!Seconds(x.Hold,out var h)||h>10)){
                    hint.Text="请先检查各段起止、倍速和定格。";return;
                }
                var d=new SaveFileDialog{Filter="混剪工程|*.kkmix",DefaultExt=".kkmix"};
                if(d.ShowDialog(window)!=true)return;
                try{
                    if(rows.Any(row=>row.File.StartsWith(@"\\",StringComparison.Ordinal)||TimelineInput.Kind(row.File)!="video"||!File.Exists(row.File)))
                        throw new InvalidDataException("保存前请检查原片是否仍在本地。");
                    if(!d.FileName.EndsWith(".kkmix",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("请选择 .kkmix 文件。");
                    if(inset!=""&&(!Seconds(pipStart.Text,out var at)||at>=864000||!File.Exists(inset)||!Path.IsPathRooted(inset)||inset.StartsWith(@"\\")))throw new InvalidDataException("请核对画中画文件和起始秒。");
                    var doc=new MixDocument{Inset=inset,InsetTime=inset!=""&&Seconds(pipStart.Text,out var pos)?pos:0,InsetWidth=pipScale.Value/100,Corner=corner.SelectedIndex,Items=rows.ToArray(),Quality=quality.SelectedIndex,Transition=effect.SelectedIndex,
                        Denoise=denoise.IsChecked==true,Balance=balance.IsChecked==true};
                    kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(d.FileName,JsonConvert.SerializeObject(doc));
                    hint.Text="已保存混剪工程。请保留原片和路径。";
                }catch(Exception ex){hint.Text="保存失败 · "+ex.Message;}
            });
            SheetButton(options,"打开工程",()=>{
                var d=new OpenFileDialog{Filter="混剪工程|*.kkmix"};
                if(d.ShowDialog(window)!=true)return;
                OpenMix(d.FileName);
            });
            void OpenMix(string path){
                try{
                    var doc=ReadMixCore(path,missing=>{
                        var d=new OpenFileDialog{Title="重新关联 · "+Path.GetFileName(missing),Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm;*.m4v;*.avi"};
                        if(d.ShowDialog(window)!=true)throw new InvalidDataException("已取消重新关联，保留当前列表。");
                        return d.FileName;
                    });
                    if(rows.Count>0&&MessageBox.Show(window,"打开工程会替换窗口中的片段列表，继续吗？","打开混剪工程",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                    grid.CancelEdit();grid.CancelEdit();rows.Clear();
                    foreach(var row in doc.Items){
                        Seconds(row.Begin,out var start);Seconds(row.Finish,out var end);
                        Add(row.File,start,end,row);
                    }
                    inset=doc.Inset;corner.SelectedIndex=doc.Corner;pipScale.Value=doc.InsetWidth*100;pipStart.Text=ClipLayer.N(doc.InsetTime);ShowInset();
                    quality.SelectedIndex=doc.Quality;effect.SelectedIndex=doc.Transition;
                    denoise.IsChecked=doc.Denoise;balance.IsChecked=doc.Balance;
                    hint.Text="已恢复 "+rows.Count+" 段，请核对原片与顺序。";
                }catch(Exception ex){hint.Text="打开失败 · "+ex.Message;}
            }
            async void SwitchCamera(){
                if(busy||grid.SelectedItem is not MixRow target||!Seconds(target.Begin,out var a)||!Seconds(target.Finish,out var b)||b<=a){
                    hint.Text="请先分割并选中要换视角的一段。";return;
                }
                var file=new OpenFileDialog{Title="选择同场另一个视角，按共同的声音定位",Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm;*.m4v;*.avi"};
                if(file.ShowDialog(window)!=true)return;
                string second=file.FileName;
                var first=target.File;
                busy=true;strip.IsEnabled=grid.IsEnabled=options.IsEnabled=bar.IsEnabled=false;
                hint.Text="正在对比两个视角的声音…";
                try{
                    double length=0;
                    var offset=await Task.Run(()=>{
                        length=MediaProbe.Probe(second)?.DurationSec??0;
                        var common=Math.Min(length,MediaProbe.Probe(first)?.DurationSec??0);
                        var span=Math.Min(common,120);
                        if(span<10)return double.NaN;
                        double from=Math.Min(Math.Max(0,a-span/2),common-span);
                        int bins=(int)(span*25);
                        var x=ClipWave.Peaks(first,from,span,bins,ct);
                        var y=ClipWave.Peaks(second,from,span,bins,ct);
                        int lag=HighlightSelection.Lag(x,y,Math.Min(750,bins/3));
                        return lag==int.MinValue?double.NaN:lag*span/bins;
                    },ct);
                    if(ct.IsCancellationRequested)return;
                    var ask=new DockPanel{Margin=new Thickness(14)};
                    var dialog=Sheet("联动换机位 · 对时",ask);dialog.Owner=window;dialog.Height=235;dialog.Width=Math.Min(dialog.Width,485);
                    var line=new TextBlock{TextWrapping=TextWrapping.Wrap,Text=(double.IsNaN(offset)?"共同声音不足，请手动输入。":"已找到可能的共同声音，建议试听。")+
                        "填写新机位比当前机位晚多少秒，早则填负数。只替换所选片段的画面和声音。"};
                    DockPanel.SetDock(line,Dock.Top);ask.Children.Add(line);
                    var value=new TextBox{Text=double.IsNaN(offset)?"":ClipLayer.N(offset),Margin=new Thickness(0,10,0,5),MinHeight=26};
                    DockPanel.SetDock(value,Dock.Top);ask.Children.Add(value);
                    var buttons=new WrapPanel();ask.Children.Add(buttons);
                    SheetButton(buttons,"切换所选片段",()=>dialog.DialogResult=true);
                    if(dialog.ShowDialog()!=true||ct.IsCancellationRequested)return;
                    if(!double.TryParse(value.Text.Replace(',','.'),System.Globalization.NumberStyles.AllowLeadingSign|System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out var lag)||
                       !(a+lag>=0&&b+lag<=length+.001)){hint.Text="偏移超出新视频范围，原段未变。";return;}
                    int index=rows.IndexOf(target);
                    var next=new MixRow{File=second,Begin=ClipLayer.N(a+lag),Finish=ClipLayer.N(b+lag),Rate=target.Rate,Hold=target.Hold};
                    rows.RemoveAt(index);Add(second,a+lag,b+lag,next);rows.Move(rows.Count-1,index);grid.SelectedItem=next;
                    hint.Text="已换机位，时间偏移 "+ClipLayer.N(lag)+" 秒。请预览接缝。";
                }catch(Exception ex){if(!ct.IsCancellationRequested)hint.Text="没有改动原片 · "+ex.Message;}
                finally{
                    busy=false;
                    if(ct.IsCancellationRequested)cancel.Dispose();
                    else strip.IsEnabled=grid.IsEnabled=options.IsEnabled=bar.IsEnabled=true;
                }
            }
            SheetButton(options,"对时换机位",SwitchCamera).ToolTip="先分割选段，再选另一个视角。自动查找约 ±30 秒内的共同声音，也可手填。";
            SheetButton(options,"替换原片",()=>{
                if(grid.SelectedItem is not MixRow row){hint.Text="请先选择一段。";return;}
                var d=new OpenFileDialog{Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm;*.m4v;*.avi"};
                if(d.ShowDialog(window)!=true||!Seconds(row.Begin,out var a)||!Seconds(row.Finish,out var b)||b<=a)return;
                int i=rows.IndexOf(row);
                var next=new MixRow{File=d.FileName,Begin=row.Begin,Finish=row.Finish,Rate=row.Rate,Hold=row.Hold};
                rows.RemoveAt(i);Add(d.FileName,a,b,next);rows.Move(rows.Count-1,i);grid.SelectedItem=next;
                hint.Text="保留原时间段和效果，请核对新片时长。";
            });
            var sendBack=new CheckBox{Content="导出后在时间轴精剪",IsEnabled=editingLocal&&songEdit==null,VerticalAlignment=VerticalAlignment.Center};
            bar.Children.Add(sendBack);
            string? resultFile=null;
            SheetButton(bar,"预览接缝",()=>Render(true));
            SheetButton(bar,"导出混剪",()=>Render(false));
            async void Render(bool preview){
                if(busy)return;
                grid.CommitEdit();grid.CommitEdit();
                var rates=rows.Select(x=>Seconds(x.Rate,out var r)?r:0).ToArray();
                var hold=rows.Select(x=>Seconds(x.Hold,out var h)?h:-1).ToArray();
                if(hold.Any(h=>h<0||h>10)){hint.Text="片尾定格应为 0 到 10 秒。";return;}
                if(rows.Count<(inset==""?2:1)){hint.Text="请添加两段视频，或一段视频加画中画。";return;}
                double position=0,size=pipScale.Value/100;int location=corner.SelectedIndex;
                if(inset!=""&&(!Seconds(pipStart.Text,out position)||position>=864000)){hint.Text="请检查画中画开始时间。";return;}
                if(rates.Any(x=>!(x>=.5&&x<=2))){hint.Text="倍速范围为 0.5 到 2。";return;}
                if(rows.Where((x,i)=>!Seconds(x.Begin,out var u)||!Seconds(x.Finish,out var v)||v-u<Math.Max(.5,.5*rates[i])).Any()){
                    hint.Text="请等待时长读取完成，原片与变速后每段至少保留半秒。";return;
                }
                int preset=quality.SelectedIndex;bool clean=denoise.IsChecked==true;
                string output;
                if(preview){
                    var folder=Path.Combine(Path.GetTempPath(),"kirakiraSamples");
                    try{Directory.CreateDirectory(folder);}catch(Exception ex){hint.Text=ex.Message;return;}
                    output=Path.Combine(folder,"接缝-"+Guid.NewGuid().ToString("N")+".mp4");
                }else{
                    var dlg=new SaveFileDialog{Filter="MP4|*.mp4",Title="请选择未使用的新文件名"};
                    if(dlg.ShowDialog(window)!=true)return;
                    output=dlg.FileName;
                }
                var board=new TaskBoard("导出",preview?"接缝样片":"跨视频混剪",output);
                try{
                    busy=true;strip.IsEnabled=grid.IsEnabled=options.IsEnabled=bar.IsEnabled=false;
                    var paths=rows.Select(x=>x.File).ToArray();
                    double[] Times(bool first)=>rows.Select(x=>Seconds(first?x.Begin:x.Finish,out var t)?t:-1).ToArray();
                    var a=Times(true);var b=Times(false);int mode=effect.SelectedIndex;bool level=balance.IsChecked==true;
                    var reference=paths[0];
                    if(preview&&paths.Length==1){
                        var skip=Math.Max(0,Math.Min((b[0]-a[0])/rates[0]-5,position-1));
                        position-=skip;a[0]+=skip*rates[0];b[0]=Math.Min(b[0],a[0]+6*rates[0]);hold[0]=0;
                    }
                    else if(preview){
                        var index=Math.Max(0,Math.Min(paths.Length-2,grid.SelectedIndex));
                        position-=rows.Take(index).Sum(x=>Duration(x)-(mode>=2?.2:0))+Math.Max(0,(b[index]-a[index])/rates[index]-3);
                        T[] Pair<T>(T[] values)=>new[]{values[index],values[index+1]};
                        a=Pair(a);b=Pair(b);paths=Pair(paths);rates=Pair(rates);hold=Pair(hold);
                        a[0]=Math.Max(a[0],b[0]-3*rates[0]);
                        b[1]=Math.Min(b[1],a[1]+3*rates[1]);
                        hold[1]=0;
                    }
                    if(File.Exists(output))throw new IOException("文件已存在，请使用新名称。");
                    hint.Text=preview?"正在生成所选片段与下一段的接缝样片…":"正在排队或导出，关闭窗口可取消…";
                    board.OnStop(cancel.Cancel);
                    await board.EnterCancelableRender(ct);
                    try{await Task.Run(()=>Mixdown.Compose(paths,a,b,mode,level,output,ct,rates,preset,clean,hold,reference,inset,position,size,location,preview),ct);}
                    finally{board.LeaveRender();}
                    board.Output=output;board.End("完成");hint.Text="导出完成 · "+output;
                    if(!preview&&window.IsVisible&&sendBack.IsChecked==true){
                        resultFile=output;
                        Dispatcher.BeginInvoke(new Action(()=>{if(window.IsVisible)window.Close();}));
                    }
                    if(preview&&window.IsVisible){
                        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(output){UseShellExecute=true});}
                        catch{hint.Text="请在任务中心打开接缝样片。";}
                    }
                }catch(Exception ex){hint.Text=ct.IsCancellationRequested?"已取消":ex.Message;board.End(hint.Text);}
                finally{busy=false;if(ct.IsCancellationRequested){if(window.IsVisible)window.Close();else cancel.Dispose();}else strip.IsEnabled=grid.IsEnabled=options.IsEnabled=bar.IsEnabled=true;}
            }
            if(editingLocal&&songEdit==null){
                SheetButton(bar,"放入时间轴",()=>{
                    grid.CommitEdit();grid.CommitEdit();
                    if(!rows.Any()||rows.Any(row=>Duration(row)<.5||!Seconds(row.Rate,out var r)||r<.5||r>2||!Seconds(row.Hold,out var h)||h>10)
                        ||!Seconds(pipStart.Text,out var position)||position>=864000){
                        hint.Text="请先检查各段时长、定格和倍速。";return;
                    }
                    assembly=new MixDocument{Items=rows.ToArray(),Quality=quality.SelectedIndex,Transition=effect.SelectedIndex,
                        Denoise=denoise.IsChecked==true,Balance=balance.IsChecked==true,Inset=inset,InsetWidth=pipScale.Value/100,InsetTime=position,Corner=corner.SelectedIndex};
                    DrawAssembly();window.Close();
                }).ToolTip="回到主时间轴继续排列和分割。退出剪辑前请保存混剪工程。";
            }
            window.ShowDialog();
            if(resultFile!=null&&File.Exists(resultFile))_=ImportSourceAsync(resultFile);
        }
    }
}
