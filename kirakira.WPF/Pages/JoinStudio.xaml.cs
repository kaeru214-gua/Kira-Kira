using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using Player=LibVLCSharp.Shared.MediaPlayer;
using Media=LibVLCSharp.Shared.Media;

namespace kirakira.WPF.Pages
{
    public partial class JoinStudio : UserControl
    {
        const string Extensions="*.flv;*.mp4;*.mkv;*.ts;*.mov;*.webm";
        readonly List<string> paths=new();
        readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(80)};
        CancellationTokenSource scan,export;
        OverlapJoin.Plan plan;
        bool changing,closed,playing;
        double position,origin,scale=1;
        int active,rate=1;
        double playEnd;
        bool original;
        Border cursor;
        PreviewStream stream;
        Player player=>stream?.Player;
        double Total=>plan?.Total??0;
        static string Time(double t)=>$"{(int)(t/3600):00}:{(int)(t/60)%60:00}:{(int)t%60:00}";
        static string Removed(double seconds)=>seconds<60?$"{seconds:0.###} 秒":Time(seconds);
        static string Num(double t)=>t.ToString("0.######",CultureInfo.InvariantCulture);

        internal event EventHandler BackRequested;
        internal Action<string> ReportState;
        internal Action<double?> ReportExport;
        void ShowExportProgress(double percent,string phase="正在导出"){
            Work.Value=Math.Max(Work.Value,Math.Min(99,percent));
            JoinPercent.Text=$"{phase}  {Math.Floor(Work.Value)}%";
            JoinPercent.Visibility=Visibility.Visible;
            ReportExport?.Invoke(Work.Value);
        }
        string output;
        public JoinStudio(){
            InitializeComponent();
            timer.Tick+=Tick;
            Loaded+=(s,e)=>{if(IsVisible){timer.Start();Draw();}};
            Unloaded+=(s,e)=>Leave();
            IsVisibleChanged+=(s,e)=>{
                if(!IsVisible)Leave();
                else if(IsLoaded){timer.Start();Draw();}
            };
            Dispatcher.ShutdownStarted+=(s,e)=>{
                closed=true;scan?.Cancel();export?.Cancel();Leave();
            };
        }
        void Back(object s,RoutedEventArgs e)=>BackRequested?.Invoke(this,EventArgs.Empty);
        void Leave(){
            timer.Stop();
            if(Track.IsMouseCaptured)Track.ReleaseMouseCapture();
            if(stream!=null || PreviewHost.Children.Count!=0){StopVideo();Empty.Text="点击播放继续预览";}
        }
        void FitPreview(object s,SizeChangedEventArgs e){
            double unit=Math.Min(e.NewSize.Width/16,e.NewSize.Height/9);
            Screen.Width=unit*16;Screen.Height=unit*9;
        }
        void Reveal(object s,RoutedEventArgs e){
            if(File.Exists(output))Process.Start("explorer.exe","/select,\""+output+"\"");
            else Status.Text="导出文件已移动或删除";
        }

        void Dragging(object s,DragEventArgs e){
            e.Effects=export==null && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        }
        void Dropped(object s,DragEventArgs e){
            e.Handled=true;
            if(export==null && e.Data.GetData(DataFormats.FileDrop) is string[] files)Insert(files);
        }
        void Add(object s,RoutedEventArgs e){
            var picker=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Filter="视频|"+Extensions};
            if(picker.ShowDialog(Window.GetWindow(this))==true)Insert(picker.FileNames);
        }
        UpdateResume restoring;
        internal void SaveWorkspace(UpdateResume state){
            state.Sources=paths.ToArray();
            state.Detect=Detect.IsChecked==true;
            state.HD=Quality.SelectedIndex==1;
            state.Speed=Speed.SelectedIndex;
            state.Selected=active;
            state.Original=original;
            state.Position=original && plan!=null ? position-plan.Starts[active] : position;
        }
        internal void RestoreWorkspace(UpdateResume state){
            Detect.IsChecked=state.Detect;
            Quality.SelectedIndex=state.HD?1:0;
            Speed.SelectedIndex=Math.Max(0,Math.Min(Speed.Items.Count-1,state.Speed));
            restoring=state;
            Insert(state.Sources);
        }
        internal void Insert(string[] files){
            if(export!=null)return;
            int before=paths.Count;
            foreach(string file in files)
                if(File.Exists(file) && Extensions.Split(';').Contains("*"+Path.GetExtension(file),StringComparer.OrdinalIgnoreCase)
                    && !paths.Contains(file,StringComparer.OrdinalIgnoreCase))paths.Add(file);
            if(paths.Count>before)Refresh(before);
            else if(files.Length>0)Status.Text="请添加尚未加入的视频文件";
        }
        void Move(int step){
            int i=Clips.SelectedIndex,j=i+step;
            if(i<0 || j<0 || j>=paths.Count)return;
            var path=paths[i];paths.RemoveAt(i);paths.Insert(j,path);Refresh(j);
        }
        void Up(object s,RoutedEventArgs e)=>Move(-1);
        void Down(object s,RoutedEventArgs e)=>Move(1);
        void Remove(object s,RoutedEventArgs e){
            int i=Clips.SelectedIndex;
            if(i>=0){paths.RemoveAt(i);Refresh(Math.Min(i,paths.Count-1));}
        }
        void Changed(object s,RoutedEventArgs e)=>Refresh(Math.Max(0,Clips.SelectedIndex));
        void List(int index){
            changing=true;
            Clips.Items.Clear();
            for(int i=0;i<paths.Count;i++){
                var row=new StackPanel{Margin=new Thickness(0,3,0,3),ToolTip=paths[i]};
                row.Children.Add(new TextBlock{Text=$"{i+1:00}   {Path.GetFileName(paths[i])}",TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold});
                string detail=plan==null?"读取中":$"{plan.Rates[i]} kbps  ·  "+(plan.Covered(i)?"未选用":$"选用 {Time(plan.Ends[i]-plan.Starts[i]-plan.Skips[i])}");
                var info=new TextBlock{Text=detail,FontSize=12,Margin=new Thickness(0,4,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
                info.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                row.Children.Add(info);
                Clips.Items.Add(row);
            }
            Clips.SelectedIndex=index;
            if(index>=0 && index<paths.Count)Clips.ScrollIntoView(Clips.SelectedItem);
            changing=false;
        }
        async void Refresh(int index){
            if(export!=null)return;
            Retry.Visibility=OpenFolder.Visibility=Work.Visibility=Visibility.Collapsed;
            scan?.Cancel();scan=null;StopDetection.Visibility=Visibility.Collapsed;
            StopVideo();plan=null;position=0;active=0;
            Count.Text=$"素材  {paths.Count}";
            Hint.Visibility=paths.Count==0?Visibility.Visible:Visibility.Collapsed;
            Export.IsEnabled=Play.IsEnabled=false;
            List(index);Draw();Mark();
            Now.Text="视频预览";Status.Text="添加录播后开始分析";Empty.Text="添加视频后自动预览";
            ReportState?.Invoke(paths.Count==0?"拖入多段录播，预览并自动对齐重复片段":$"已添加 {paths.Count} 段录播");
            if(paths.Count==0)return;
            var resume=restoring;restoring=null;
            var files=paths.ToArray();
            bool detect=Detect.IsChecked==true;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(VideoCompressService.ClosingToken, CancellationToken.None);
            scan=job;StopDetection.Visibility=Visibility.Visible;
            Work.IsIndeterminate=true;Work.Visibility=Visibility.Visible;
            Status.Text="正在读取录播信息…";
            void Update(Action action)=>Dispatcher.BeginInvoke(new Action(()=>{if(!closed && scan==job && !job.IsCancellationRequested)action();}));
            try{
                if(detect && files.Length>1 && !ModelDepot.Installed(4)){
                    Status.Text="正在准备离线音画检测组件…";
                    await ModelDepot.Start(4);
                    while(ModelDepot.Running(4))await Task.Delay(200,job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if(!ModelDepot.Installed(4))throw new InvalidOperationException(ModelDepot.State[4]??"请在录制模式中准备离线运行环境");
                }
                var result=await Task.Run(()=>OverlapJoin.Prepare(files,detect,job.Token,
                    msg=>Update(()=>Status.Text=msg), snapshot=>Update(()=>{
                        if(plan!=null || snapshot.IsFinal || resume!=null)return;
                        plan=snapshot;
                        int selected=Math.Max(0,Clips.SelectedIndex);
                        List(selected);Draw();
                        Play.IsEnabled=true;
                        Preview(selected,0,true);
                    })));
                if(scan!=job || closed || job.IsCancellationRequested)return;
                if(!ReferenceEquals(plan,result)){
                    bool first=plan==null;
                    double local=plan==null || active<0 || active>=plan.Starts.Length?0:position-plan.Starts[active];
                    plan=result;
                    int selected=first?Math.Max(0,Clips.SelectedIndex):active;
                    List(selected);Draw();Play.IsEnabled=true;
                    if(resume!=null){
                        int i=Math.Max(0,Math.Min(paths.Count-1,resume.Selected));
                        active=i;original=resume.Original;
                        position=Math.Max(0,Math.Min(Total,original?plan.Starts[i]+Math.Min(plan.Ends[i]-plan.Starts[i],resume.Position):resume.Position));
                        changing=true;Clips.SelectedIndex=i;changing=false;Mark();
                        Empty.Text="已恢复上次位置，点击播放继续预览";
                    }else if(first)Preview(selected,0,true);
                    else if(original){
                        // The source has not changed. Keep the decoder and only shift its clock.
                        double shift=plan.Starts[active]+local-position;
                        position+=shift;origin+=shift;playEnd=plan.Ends[active];Mark();
                    }else Seek(plan.Starts[active]+local,playing);
                }
                Export.IsEnabled=files.Length>=2;
                if(files.Length>1)ReportState?.Invoke(detect?$"比对完成 · {files.Length} 段 · 去重 {Removed(plan.Skips.Sum())}":"按列表顺序拼接 · 自动去重已关闭");
                Status.Text=files.Length==1?"继续添加录播即可拼接":$"共 {files.Length} 段，选用 {plan.Kept.Length} 个素材，去重 {Removed(plan.Skips.Sum())}。点击素材查看原片，点击轨道预览导出内容。";
            }catch(OperationCanceledException){}
            catch(Exception ex){if(scan==job && !closed){Status.Text="检测失败 · "+ex.Message;Retry.Visibility=Visibility.Visible;}}
            finally{if(scan==job){scan=null;StopDetection.Visibility=Work.Visibility=Visibility.Collapsed;}}
        }

        void StopVideo(){
            // A VideoView owns a foreground window that cannot be shown again
            // after Unloaded. Never carry it across navigation or a new stream.
            var old=stream;
            stream=null;
            try { old?.Dispose(); }
            finally { PreviewHost.Children.Clear(); }
            playing=false;Play.Content="播放";
        }
        void Preview(int i,double local,bool autoplay,bool raw=true){
            StopVideo();
            active=i;
            original=raw;
            local=Math.Max(0,Math.Min(local,plan.Ends[i]-plan.Starts[i]-.5/plan.Fps));
            position=origin=plan.Starts[i]+local;
            playEnd=raw?plan.Ends[i]:plan.Sections[plan.At(position)].End;
            changing=true;Clips.SelectedIndex=i;changing=false;
            Now.Text=(raw?"原片":"成片")+$"  {i+1:00}   {plan.Rates[i]} kbps   {Path.GetFileName(paths[i])}";
            Mark();
            if(!IsVisible || !IsLoaded){Empty.Text="点击播放继续预览";return;}
            try{
                rate=Speed.SelectedIndex+1;
                var view=new LibVLCSharp.WPF.VideoView();
                PreviewHost.Children.Add(view);
                stream=new PreviewStream(view,paths[i],local,Quality.SelectedIndex==1,rate,plan.Fps,length:Math.Max(1/plan.Fps,playEnd-origin));
                playing=autoplay;Play.Content=playing?"暂停":"播放";
            }catch(Exception ex){StopVideo();Empty.Text="预览失败 · "+ex.Message;}
        }
        void Tick(object s,EventArgs e){
            if(player==null || Track.IsMouseCaptured)return;
            if(stream.Failed){
                StopVideo();Empty.Text="预览失败，请检查视频格式";return;
            }
            if(player.State==VLCState.Ended){
                if(playing && !original && playEnd<Total-.5/plan.Fps)Seek(playEnd,true);
                else{position=playEnd;StopVideo();Empty.Text="播放结束";Mark();}
                return;
            }
            if(!playing && player.IsPlaying){player.SetPause(true);return;}
            if(playing && player.Time>=0){position=Math.Min(playEnd,origin+rate*player.Time/1000d);Mark();}
        }
        void Selected(object s,SelectionChangedEventArgs e){
            int i=Clips.SelectedIndex;
            MoveUp.IsEnabled=i>0;MoveDown.IsEnabled=i>=0 && i<paths.Count-1;DeleteClip.IsEnabled=i>=0;
            if(!changing && plan!=null && Clips.SelectedIndex>=0)Preview(Clips.SelectedIndex,0,true);
        }
        void Resolution(object s,SelectionChangedEventArgs e){
            if(IsLoaded && plan!=null && export==null)Preview(active,position-plan.Starts[active],playing,original);
        }
        void Toggle(object s,RoutedEventArgs e){
            if(plan==null || export!=null)return;
            if(player==null){
                if(original)Preview(active,position>=plan.Ends[active]-.05?0:position-plan.Starts[active],true);
                else Seek(position>=Total-.05?0:position,true);
                return;
            }
            playing=!playing;player.SetPause(!playing);Play.Content=playing?"暂停":"播放";
        }
        void Seek(double t,bool autoplay){
            if(plan==null || export!=null)return;
            t=Math.Max(0,Math.Min(Total,t));
            int i=plan.Sections[plan.At(t)].Source;
            Preview(i,t-plan.Starts[i],autoplay,false);
            Scroll.ScrollToHorizontalOffset(position*scale-Scroll.ViewportWidth*.4);
        }
        void Previous(object s,RoutedEventArgs e){
            if(plan!=null)Seek(plan.Sections.Select(k=>k.End).Take(plan.Sections.Length-1).LastOrDefault(t=>t<position+.8)-1,true);
        }
        void Next(object s,RoutedEventArgs e){
            if(plan==null)return;
            double t=plan.Sections.Select(k=>k.End).Take(plan.Sections.Length-1).FirstOrDefault(end=>end>position+1.2);
            if(t>0)Seek(t-1,true);
        }

        void Scrolled(object s,ScrollChangedEventArgs e){if(e.HorizontalChange!=0 || e.ViewportWidthChange!=0)Draw();}
        void Resized(object s,SizeChangedEventArgs e)=>Draw();
        void Zoomed(object s,RoutedPropertyChangedEventArgs<double> e){
            if(!IsLoaded)return;
            Draw();Scroll.UpdateLayout();Scroll.ScrollToHorizontalOffset(position*scale-Scroll.ViewportWidth*.4);
        }
        void Mark(){
            Clock.Text=Time(position)+" / "+Time(Total);
            if(cursor!=null)Canvas.SetLeft(cursor,position*scale);
        }
        void Draw(){
            if(Track==null)return;
            Track.Children.Clear();cursor=null;
            Summary.Text=plan==null?"视频轨道":$"视频轨道    {paths.Count} 段    ·    {Time(Total)}    ·    {(scan!=null && !plan.IsFinal && Detect.IsChecked==true && paths.Count>1?"全片检测中":Detect.IsChecked==true?"去重 "+Removed(plan.Skips.Sum()):"自动去重已关闭")}";
            double width=Math.Max(1,Scroll.ViewportWidth-1);
            Track.Width=width;Track.Height=1;
            TrackHint.Visibility=plan==null?Visibility.Visible:Visibility.Collapsed;
            PrevCut.IsEnabled=NextCut.IsEnabled=plan!=null && plan.Sections.Length>1 && export==null;
            if(plan==null || Total<=0)return;
            Track.Width=width*Math.Pow(2,Zoom.Value);
            scale=Track.Width/Total;
            void Put(FrameworkElement item,double x,double y){
                Canvas.SetLeft(item,x);Canvas.SetTop(item,y);Track.Children.Add(item);
            }
            double unit=Math.Pow(10,Math.Floor(Math.Log10(108/scale)));
            double step=new[]{1,2,5,10}.First(x=>x*unit*scale>=108)*unit;
            double left=Math.Max(0,Scroll.HorizontalOffset/scale-step);
            for(double t=Math.Floor(left/step)*step;t<Total && t<left+width/scale+step*3;t+=step)
                Put(Tint(new TextBlock{Text=step<1?Num(t)+"s":Time(t),FontSize=11},TextBlock.ForegroundProperty,"MacTextSecondaryBrush"),t*scale,2);
            var lanes=new List<double>();
            foreach(int i in Enumerable.Range(0,paths.Count).OrderBy(k=>plan.Starts[k])){
                double start=plan.Starts[i],end=plan.Ends[i],length=(end-start)*scale;
                int lane=0;
                while(lane<lanes.Count && lanes[lane]>start+.00001)lane++;
                if(lane==lanes.Count)lanes.Add(end);else lanes[lane]=end;
                double y=24+lane*43;
                string label=$"{i+1:00}   {Path.GetFileName(paths[i])}";
                string tip=label+$"\n{plan.Rates[i]} kbps   {plan.Inputs[i].Width}×{plan.Inputs[i].Height}   {plan.Inputs[i].Fps:0.#} fps\n起点 {Time(start)}   未选用 {plan.Skips[i]:0.###} 秒";
                Put(Tint(new Border{Width=Math.Max(1,length),Height=38,CornerRadius=new CornerRadius(5),ToolTip=tip},Border.BackgroundProperty,"MacTrackBrush"),start*scale,y);
                foreach(var part in plan.Sections.Where(p=>p.Source==i))
                    Put(Tint(new Border{Width=Math.Max(1,(part.End-part.Start)*scale),Height=38,CornerRadius=new CornerRadius(4),ToolTip=tip+$"\n选用 {Time(part.Start)} – {Time(part.End)}"},Border.BackgroundProperty,"MacAccentSoftBrush"),part.Start*scale,y);
                if(length>32)Put(Tint(new TextBlock{Width=length-14,Text=label,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false},TextBlock.ForegroundProperty,"MacTextPrimaryBrush"),start*scale+7,y+9);
            }
            Track.Height=lanes.Count*43+26;
            cursor=Tint(new Border{Width=2,Height=Track.Height,IsHitTestVisible=false},Border.BackgroundProperty,"MacTextPrimaryBrush");
            Put(cursor,position*scale,0);
        }
        static T Tint<T>(T item,DependencyProperty property,string key) where T:FrameworkElement{
            item.SetResourceReference(property,key);return item;
        }
        void BeginSeek(object s,MouseButtonEventArgs e){
            if(plan==null || export!=null)return;
            Track.CaptureMouse();DragSeek(s,e);
        }
        void DragSeek(object s,MouseEventArgs e){
            if(!Track.IsMouseCaptured || plan==null)return;
            position=Math.Max(0,Math.Min(Total,e.GetPosition(Track).X/scale));Mark();
        }
        void EndSeek(object s,MouseButtonEventArgs e){
            if(!Track.IsMouseCaptured)return;
            Track.ReleaseMouseCapture();Seek(position,playing);
        }
        void StopScan(object sender,RoutedEventArgs e){
            scan?.Cancel();
            Status.Text="已停止检测";Retry.Visibility=Visibility.Visible;
        }
        void CancelWork(object s,RoutedEventArgs e)=>export?.Cancel();
        async void Save(object s,RoutedEventArgs e){
            if(plan==null || scan!=null || export!=null)return;
            var save=new Microsoft.Win32.SaveFileDialog{Filter="MP4|*.mp4",FileName=Path.GetFileNameWithoutExtension(paths[0])+"-拼接.mp4",InitialDirectory=Path.GetDirectoryName(paths[0])};
            if(save.ShowDialog(Window.GetWindow(this)??Application.Current.MainWindow)!=true)return;
            string target=save.FileName;
            var board=new TaskBoard("合并",Path.GetFileName(target),"join");
            var original=plan;
            StopVideo();Empty.Text="正在导出";
            using var job=CancellationTokenSource.CreateLinkedTokenSource(VideoCompressService.ClosingToken, CancellationToken.None);
            export=job;
            Status.Text="正在准备导出，压制任务将暂时暂停";
            ReportState?.Invoke("正在后台导出，点击查看进度");
            Work.IsIndeterminate=false;Work.Value=0;Work.Visibility=Visibility.Visible;
            ShowExportProgress(0);
            OpenFolder.Visibility=Visibility.Collapsed;
            PrevCut.IsEnabled=NextCut.IsEnabled=false;
            Export.IsEnabled=Library.IsEnabled=Detect.IsEnabled=Play.IsEnabled=Speed.IsEnabled=Quality.IsEnabled=false;
            Cancel.Visibility=Visibility.Visible;
            try{
                var token=job.Token;
                var snapshot=plan;
                string phase="正在导出";
                var progress=new Progress<double>(percent=>{
                    if(export!=job)return;
                    ShowExportProgress(percent,phase);
                    board.Report(percent);
                    board.Report(phase);
                });
                await Task.Run(()=>VideoCompressService.RunRepair(
                    ()=>OverlapJoin.Join(snapshot,target,token,msg=>Dispatcher.BeginInvoke(new Action(()=>{
                        if(export!=job)return;
                        Status.Text=msg+"  ·  可切换页面";
                        if(msg.StartsWith("正在封装") || msg.StartsWith("正在核对")){
                            phase=msg.StartsWith("正在封装")?"正在封装":"正在核对";
                            ShowExportProgress(Work.Value,phase);
                            board.Report(msg);
                            ReportState?.Invoke(msg);
                        }
                    })),progress),token));
                output=target;OpenFolder.Visibility=Visibility.Visible;
                Status.Text="导出完成 · "+target;
                board.End("完成 · "+target);
            }catch(OperationCanceledException){Status.Text="已取消导出";board.End(Status.Text);}
            catch(Exception ex){
                Status.Text="导出失败 · "+ex.Message;
                board.End(Status.Text,()=>{
                    if(!ReferenceEquals(original,plan)||scan!=null||export!=null){MessageBox.Show("合并素材已更改或任务正在运行，请回录播修复页确认");return;}
                    Save(s,e);
                });
            }
            finally{
                export=null;Empty.Text="点击播放继续预览";
                Export.IsEnabled=Library.IsEnabled=Detect.IsEnabled=Play.IsEnabled=Speed.IsEnabled=Quality.IsEnabled=true;
                Cancel.Visibility=Work.Visibility=JoinPercent.Visibility=Visibility.Collapsed;
                ReportExport?.Invoke(null);
                ReportState?.Invoke(Status.Text);
                Draw();
            }
        }
    }
}

namespace kirakira.WPF.Pages
{
    public partial class ToolboxCompressPage
    {
        partial void AdjustProgressHeading()
        {
            bool held=VideoCompressService.Repairing;
            PauseButton.IsEnabled=!held;
            if(held)ProgressFileName.Text="已暂停 · 录播修复导出优先    "+Session.CurrentName;
        }
    }
}
