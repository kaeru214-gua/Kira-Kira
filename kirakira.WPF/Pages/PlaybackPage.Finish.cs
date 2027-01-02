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
        Window Sheet(string title,DockPanel host){
            var w=new Window{Owner=Window.GetWindow(this),Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(850,SystemParameters.WorkArea.Width-48),Height=Math.Min(570,SystemParameters.WorkArea.Height-52),Content=host};
            w.SetResourceReference(BackgroundProperty,"MacCardBrush");w.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");return w;
        }
        static Button SheetButton(Panel p,string name,Action act){
            var b=new Button{Content=name,Margin=new Thickness(0,5,6,4)};
            b.SetResourceReference(StyleProperty,"MacQuietButtonStyle");b.Click+=(_,__)=>act();p.Children.Add(b);return b;
        }
        static DataGrid SheetGrid(DockPanel p,params (string label,string name,int size)[] columns){
            var grid=new DataGrid{AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,CanUserReorderColumns=false,
                CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,HeadersVisibility=DataGridHeadersVisibility.Column,RowHeaderWidth=0,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
            grid.SetResourceReference(BackgroundProperty,"MacCardBrush");grid.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            grid.SetResourceReference(DataGrid.RowBackgroundProperty,"MacControlBrush");
            grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty,"MacSeparatorBrush");
            foreach(var col in columns){
                var binding=new Binding(col.name){UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged};
                var width=col.size==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(col.size);
                if(col.name=="Poster")grid.Columns.Add(new DataGridTemplateColumn{Header=col.label,Width=width,CellTemplate=PosterCell()});
                else grid.Columns.Add(new DataGridTextColumn{Header=col.label,Binding=binding,Width=width,IsReadOnly=col.name=="Name"});
            }
            p.Children.Add(grid);return grid;
        }
        static DataTemplate PosterCell(){
            var image=new FrameworkElementFactory(typeof(Image));image.SetBinding(Image.SourceProperty,new Binding("Poster"));
            image.SetValue(HeightProperty,48d);return new DataTemplate{VisualTree=image};
        }
        sealed class LineEdit{
            public string Start{get;set;}="";
            public string End{get;set;}="";
            public string Speaker{get;set;}="";
            public string Text{get;set;}="";
        }
        void BatchText(object sender,RoutedEventArgs e){
            if(exporting||!CommitOpenCue()||cueLayer?.Book==null||cueLayer.Pinned)return;
            var layer=cueLayer;var old=layer.Book;
            var lines=old.Lines.Select(x=>new LineEdit{Start=ClipLayer.N(x.Start+layer.Start),End=ClipLayer.N(x.End+layer.Start),Text=x.Text,Speaker=x.Speaker}).ToArray();
            var panel=new DockPanel{Margin=new Thickness(16)};
            var w=Sheet("整轨字幕 · 时间按原片秒数填写",panel);
            var bar=new WrapPanel();DockPanel.SetDock(bar,Dock.Bottom);panel.Children.Add(bar);
            var grid=SheetGrid(panel,("开始秒","Start",100),("结束秒","End",100),("说话人","Speaker",125),("字幕内容","Text",0));
            grid.ItemsSource=lines;
            SheetButton(bar,"应用到整轨",()=>{
                try{
                    grid.CommitEdit();grid.CommitEdit();
                    if(cueLayer!=layer||layer.Book!=old||layer.Pinned||exporting)throw new InvalidOperationException("字幕轨已变化，请重新打开。");
                    var book=old.Copy();
                    for(int i=0;i<lines.Length;i++){
                        var x=lines[i];var cue=book.Lines[i];
                        if(!Seconds(x.Start,out var a)||!Seconds(x.End,out var b)||!(a>=layer.Start&&b-a>=.049999&&b<=(layer.End>0?layer.End:source.Duration)+.0001)||
                            string.IsNullOrWhiteSpace(x.Text)||i>0&&a-layer.Start<book.Lines[i-1].Start)
                            throw new InvalidDataException($"请检查第 {i+1} 行的文字和时间顺序。");
                        if(cue.Text!=x.Text||Math.Abs(b-a-(cue.End-cue.Start))>.001){cue.GlyphEndsMs=null;cue.Alternative="";}
                        cue.Start=a-layer.Start;cue.End=b-layer.Start;cue.Text=x.Text;cue.Speaker=x.Speaker??"";
                    }
                    book.Validate();ReplaceBook(book,cueIndex);w.Close();
                }catch(Exception ex){MessageBox.Show(w,ex.Message);}
            });
            SheetButton(bar,"取消",w.Close);w.ShowDialog();
        }
        async void PackProject(){
            if(projectBusy||exporting||!editingLocal||current==null||!CommitOpenCue())return;
            var dlg=new SaveFileDialog{Title="创建新的工程文件夹，包含原片及引用素材",Filter="工程文件夹|*.kkpack",DefaultExt=".kkpack",FileName="剪辑工程-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")};
            if(dlg.ShowDialog()!=true)return;
            var folder=dlg.FileName;
            try{
                if(Directory.Exists(folder)||File.Exists(folder))throw new IOException("请选择一个新名称。");
                Checkpoint();projectBusy=true;Directory.CreateDirectory(folder);
                var draft=Path.Combine(folder,"source.tmp");
                WriteProject(draft);
                var doc=ReadDocument(draft);
                ClipHint.Text="正在复制原片和素材…";
                await Task.Run(()=>{
                    int i=0;
                    foreach(var old in new[]{doc.Video}.Concat(References(doc)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()){
                        var path=Path.Combine(folder, (++i).ToString("000")+"-"+Path.GetFileName(old));
                        File.Copy(old,path,false);
                        File.SetLastWriteTimeUtc(path,File.GetLastWriteTimeUtc(old));
                        Reconnect(doc,old,path);
                    }
                    doc.Portable=true;
                    var file=Path.Combine(folder,"剪辑.kkclip");
                    File.WriteAllText(file,JsonConvert.SerializeObject(doc));
                    ReadDocument(file);File.Delete(draft);
                });
                ClipHint.Text="已打包 · 移动整个文件夹后打开 剪辑.kkclip";
            }catch(Exception ex){ClipHint.Text="打包未完成 · "+ex.Message;}
            finally{projectBusy=false;}
        }
        sealed class MixRow:System.ComponentModel.INotifyPropertyChanged{
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public void SetPoster(BitmapSource? image){Poster=image;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Poster)));}
            internal string File="";
            public string Name=>Path.GetFileName(File);
            public string Begin{get;set;}="";
            public string Finish{get;set;}="";
            public BitmapSource? Poster{get;set;}
        }
        void MultiVideo(){
            var panel=new DockPanel{Margin=new Thickness(16)};
            var window=Sheet("跨视频混剪 · 720p / 30 帧",panel);
            var options=new WrapPanel();DockPanel.SetDock(options,Dock.Top);panel.Children.Add(options);
            var bar=new WrapPanel();DockPanel.SetDock(bar,Dock.Bottom);panel.Children.Add(bar);
            var hint=new TextBlock{Text="直接剪原视频，已有字幕和贴纸请先导出后添加。支持 2～12 段，可多次添加同一个视频。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,8)};
            DockPanel.SetDock(hint,Dock.Top);panel.Children.Add(hint);
            var grid=SheetGrid(panel,("画面","Poster",90),("视频","Name",0),("开始秒","Begin",108),("结束秒","Finish",108));
            var rows=new ObservableCollection<MixRow>();grid.ItemsSource=rows;
            using var cancel=new CancellationTokenSource();
            var ct=cancel.Token;bool busy=false;
            window.Closing+=(_,__)=>cancel.Cancel();
            using var posters=new SemaphoreSlim(1,1);
            async void Add(string file,double a,double b){
                if(rows.Count>=12)return;
                var row=new MixRow{File=file,Begin=ClipLayer.N(a),Finish=ClipLayer.N(b)};
                rows.Add(row);
                try{
                    await posters.WaitAsync(ct);
                    try{row.SetPoster(await Task.Run(()=>VideoPoster(file,a),ct));}
                    finally{if(!ct.IsCancellationRequested)posters.Release();}
                }catch(OperationCanceledException){}
            }
            if(editingLocal&&!source.Dvr&&File.Exists(source.Path)){
                if(Segments.Items.Count>0)foreach(var seg in Segments.Items.Cast<Segment>())Add(source.Path,seg.Start,seg.End);
                else if(ValidRange())Add(source.Path,left,right);
            }
            SheetButton(options,"添加视频",()=>{
                var d=new OpenFileDialog{Filter="视频|*.mp4;*.flv;*.mov;*.mkv;*.ts;*.webm",Multiselect=true};
                if(d.ShowDialog(window)!=true)return;
                foreach(var file in d.FileNames){
                    if(rows.Count>=12){hint.Text="已达 12 段上限。";break;}
                    try{Add(file,0,MediaProbe.Probe(file)?.DurationSec??0);}catch(Exception ex){hint.Text=ex.Message;}
                }
            });
            void Move(int dir){int i=grid.SelectedIndex;if(i>=0&&i+dir>=0&&i+dir<rows.Count)rows.Move(i,i+dir);}
            SheetButton(options,"上移",()=>Move(-1));SheetButton(options,"下移",()=>Move(1));
            SheetButton(options,"移除",()=>{if(grid.SelectedIndex>=0)rows.RemoveAt(grid.SelectedIndex);});
            var effect=new ComboBox{ItemsSource=new[]{"直接拼接","淡入淡出","叠化","模糊过渡"},SelectedIndex=0,MinWidth=110,Margin=new Thickness(0,4,9,4)};
            var balance=new CheckBox{Content="平衡各段响度",IsChecked=true,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};
            bar.Children.Add(effect);bar.Children.Add(balance);
            SheetButton(bar,"导出混剪",async ()=>{
                if(busy)return;
                grid.CommitEdit();grid.CommitEdit();
                var dlg=new SaveFileDialog{Filter="MP4|*.mp4",Title="请选择未使用的新文件名"};
                if(dlg.ShowDialog(window)!=true)return;
                var board=new TaskBoard("导出","跨视频混剪",dlg.FileName);
                try{
                    busy=true;grid.IsEnabled=options.IsEnabled=bar.IsEnabled=false;
                    var paths=rows.Select(x=>x.File).ToArray();
                    double[] Times(bool first)=>rows.Select(x=>Seconds(first?x.Begin:x.Finish,out var t)?t:-1).ToArray();
                    var a=Times(true);var b=Times(false);int mode=effect.SelectedIndex;bool level=balance.IsChecked==true;
                    if(File.Exists(dlg.FileName))throw new IOException("文件已存在，请使用新名称。");
                    hint.Text="正在排队或导出，关闭窗口可取消…";board.OnStop(cancel.Cancel);
                    await board.EnterRender();
                    try{await Task.Run(()=>Mixdown.Export(paths,a,b,mode,level,dlg.FileName,ct),ct);}
                    finally{board.LeaveRender();}
                    board.Output=dlg.FileName;board.End("完成");hint.Text="导出完成 · "+dlg.FileName;
                }catch(Exception ex){hint.Text=ct.IsCancellationRequested?"已取消":ex.Message;board.End(hint.Text);}
                finally{busy=false;grid.IsEnabled=options.IsEnabled=bar.IsEnabled=true;}
            });
            window.ShowDialog();
        }
        static BitmapSource? VideoPoster(string path,double at){
            try{
                using var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(VideoCompressService.FfmpegPath,
                    "-nostdin -loglevel error -threads 1 -ss "+ClipLayer.N(at)+" -i \""+path+"\" -frames:v 1 -vf scale=128:-2 -f image2pipe -vcodec mjpeg -"){
                    CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true});
                if(p==null)return null;
                using var timeout=new CancellationTokenSource(4000);
                using var stop=timeout.Token.Register(()=>{try{p.Kill();}catch{}});
                using var stream=new MemoryStream();p.StandardOutput.BaseStream.CopyTo(stream);
                if(stream.Length==0)return null;
                stream.Position=0;
                var img=new BitmapImage();img.BeginInit();img.StreamSource=stream;img.CacheOption=BitmapCacheOption.OnLoad;img.EndInit();img.Freeze();return img;
            }catch(Exception){return null;}
        }
        async void SampleCut(){
            if(exporting||projectBusy||!CommitOpenCue()||!ValidRange()||editSession==null)return;
            var owner=editSession;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
            var board=new TaskBoard("导出","选段样片",Guid.NewGuid().ToString());
            try{
                var file=source.Path;double a=left,b=Math.Min(right,left+8);
                var layers=OutputLayers();var ct=job.Token;
                var comments=WithComments.IsChecked!=true?null:ComposedChat?DvrRows().ToArray():File.ReadAllLines(commentFile!);
                board.OnStop(job.Cancel);ClipHint.Text="正在生成选段前 8 秒样片…";
                await board.EnterRender();
                string sample;
                try{
                    sample=await Task.Run(()=>TimelineClip.ExportLayers(file,Path.Combine(Path.GetTempPath(),"kirakiraSamples"),"样片-"+Guid.NewGuid().ToString("N"),a,b,comments,ct,null,true,layers),ct);
                }finally{board.LeaveRender();}
                board.Output=sample;board.End("完成");
                if(owner==editSession){ClipHint.Text="样片已生成，可在任务中心打开";System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sample){UseShellExecute=true});}
            }catch(Exception ex){ClipHint.Text=job.IsCancellationRequested?"已取消":ex.Message;board.End(ClipHint.Text);}
        }
    }
}
