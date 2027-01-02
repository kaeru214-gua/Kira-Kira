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
        bool savingStills;
        async void SaveStillFrames(){
            if(savingStills||exporting||editSession==null||source.Dvr)return;
            var session=editSession;string input=source.Path;
            var times=Segments.Items.Cast<Segment>().Select(x=>(x.Start+x.End)/2).ToArray();
            if(times.Length==0)times=ValidRange()?CoverTimes(left,right):new[]{cursor};
            using var picker=new System.Windows.Forms.FolderBrowserDialog{
                Description=$"选择保存 {times.Length} 张原画截图的位置。每段取中间一帧，没有片段时从选区均匀取帧。无后加字幕和贴纸。"};
            if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK||session!=editSession)return;
            var target=Path.Combine(picker.SelectedPath,"切片截图-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            using var job=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            var board=new TaskBoard("导出","批量原画截图",target);
            savingStills=true;
            int done=0;
            try{
                Directory.CreateDirectory(target);
                board.OnStop(job.Cancel);
                await board.EnterCancelableRender(job.Token);
                try{
                    for(int i=0;i<times.Length;i++){
                        var file=await StillFrames.Capture(input,target,times[i],i+1,job.Token);
                        board.Output=file;done++;
                        board.Report(100d*done/times.Length);
                        if(session==editSession)ClipHint.Text=$"截图 {done}/{times.Length} · 可在任务中心取消";
                    }
                }finally{board.LeaveRender();}
                board.End("完成");
                if(session==editSession)ClipHint.Text=$"已保存 {done} 张原画 · "+target;
            }catch(Exception ex){
                string result=job.IsCancellationRequested?"已取消":"截图失败 · "+ex.Message;
                board.End(result);
                if(session==editSession)ClipHint.Text=result+$" · 已保留 {done} 张";
            }finally{savingStills=false;}
        }
        async void SampleCut(int mode){
            if(exporting||projectBusy||!CommitOpenCue()||!ValidRange()||editSession==null)return;
            var owner=editSession;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(owner.Token);
            var board=new TaskBoard("导出","选段样片",Guid.NewGuid().ToString());
            try{
                var file=source.Path;
                double a=mode==2?Math.Max(left,right-8):mode==1?Math.Max(left,Math.Min(right-8,cursor-4)):left;
                double b=Math.Min(right,a+8);
                bool fade=FadeParts.IsChecked==true;
                (double Start,double End)[]? seam=null;
                if(mode==3){
                    var clips=Segments.Items.Cast<Segment>().ToArray();
                    if(clips.Length<2)throw new InvalidOperationException("请先加入两段。");
                    int i=Math.Min(clips.Length-2,Math.Max(0,Segments.SelectedIndex));
                    var x=clips[i];var y=clips[i+1];
                    seam=new[]{(Math.Max(x.Start,x.End-4),x.End),(y.Start,Math.Min(y.End,y.Start+4))};
                }
                var layers=OutputLayers();var ct=job.Token;
                var comments=WithComments.IsChecked!=true?null:ComposedChat?DvrRows().ToArray():File.ReadAllLines(commentFile!);
                board.OnStop(job.Cancel);ClipHint.Text="正在生成效果样片…";
                await board.EnterCancelableRender(ct);
                string sample;
                try{
                    var folder=Path.Combine(Path.GetTempPath(),"kirakiraSamples");
                    var name="样片-"+Guid.NewGuid().ToString("N");
                    sample=await Task.Run(()=>seam==null?TimelineClip.ExportLayers(file,folder,name,a,b,comments,ct,null,true,layers)
                        :TimelineClip.ExportSequence(file,folder,name,seam,comments,ct,null,layers,fade),ct);
                }finally{board.LeaveRender();}
                board.Output=sample;board.End("完成");
                if(owner==editSession){ClipHint.Text="样片已生成，可在任务中心打开";System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(sample){UseShellExecute=true});}
            }catch(Exception ex){ClipHint.Text=job.IsCancellationRequested?"已取消":ex.Message;board.End(ClipHint.Text);}
        }
    }
}
