using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
﻿using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using kirakira.WPF.Services;
using System;
using System.Windows.Threading;
using System.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    /// <summary>工具箱入口页（Launchpad 风格）。</summary>
    public partial class ToolboxHomePage
    {
        private bool compressionSubscribed;

        public ToolboxHomePage()
        {
            this.InitializeComponent();
            SizeChanged+=(_,e)=>RecordTools.Columns=CutTools.Columns=e.NewSize.Width<640?1:2;
            boardTimer.Tick+=(_,__)=>{if(!LocalInference.BackgroundHidden){RefreshBoard();SampleMemory();}};
            this.Loaded += (s, e) => {AttachCompressionPanel();RefreshBoard();boardTimer.Start();};
            this.Unloaded += (s, e) => {boardTimer.Stop();audit?.Cancel();DetachCompressionPanel();};
        }

        void ReleaseMediaCache(object sender,RoutedEventArgs e){
            ClipWave.ClearCache();MediaProbe.ClearCache();
            Report("已释放本次运行缓存的波形和视频信息。未改动工程、原片或识别文件。", true);
        }
        int reportVersion;
        async void Report(string message, bool transient=false)
        {
            var version=++reportVersion;
            ReportHint.Visibility=Visibility.Visible;
            ReportHint.Text=message;
            if(!transient)return;
            await System.Threading.Tasks.Task.Delay(6000);
            if(version==reportVersion)ReportHint.Visibility=Visibility.Collapsed;
        }
        async void CheckDraftPosts(object sender,RoutedEventArgs e){
            try{await PlaybackPage.ReviewQueue(Window.GetWindow(this));}
            catch(Exception ex){Report("无法读取待恢复稿件 · "+ex.Message);}
        }
        async void ShowSessions(object sender,RoutedEventArgs e){
            try{
                var items=await Task.Run(UploadHistoryStore.Recent);
                if(!IsLoaded)return;
                var dialog=new Window{Owner=Window.GetWindow(this),Title="场次与投稿记录",Width=Math.Min(740,SystemParameters.WorkArea.Width-50),
                    Height=Math.Min(580,SystemParameters.WorkArea.Height-50),ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
                dialog.SetResourceReference(BackgroundProperty,"MacCardBrush");dialog.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
                var panel=new DockPanel{Margin=new Thickness(18)};
                var tip=new TextBlock{TextWrapping=TextWrapping.Wrap,Text="最近 300 场，显示有记录的处理步骤。投稿待复核时会保留原片。结果不明时请先到创作中心核实，确认没有稿件后再手动投稿。",Margin=new Thickness(0,0,0,9)};
                DockPanel.SetDock(tip,Dock.Top);panel.Children.Add(tip);
                var filter=new TextBox{Text=sender is FrameworkElement{DataContext:TaskBoard.Row task}&&task.Category=="上传"?Path.GetFileNameWithoutExtension(task.Title):"",ToolTip="搜索标题、BV 号或处理状态",Margin=new Thickness(0,0,0,10)};
                DockPanel.SetDock(filter,Dock.Top);panel.Children.Add(filter);
                var problems=new CheckBox{Content="仅看待核实、异常和归档待处理",Margin=new Thickness(0,0,0,8)};
                DockPanel.SetDock(problems,Dock.Top);panel.Children.Add(problems);
                var list=new ListBox();
                var review=new Button{Content="复核所选稿件",ToolTip="按 BV 号核对公开状态，不会重复上传或删除文件。",IsEnabled=false,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,8,0,0)};
                review.SetResourceReference(StyleProperty,"MacAccentButtonStyle");
                var controls=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
                DockPanel.SetDock(controls,Dock.Bottom);panel.Children.Add(controls);
                void FolderButton(string label,Func<UploadHistoryStore.Receipt,string> get){
                    var button=new Button{Content=label,Margin=new Thickness(0,8,8,0)};
                    button.Click+=(_,__)=>{
                        var path=list.SelectedItem is UploadHistoryStore.Receipt item?get(item):"";
                        try{
                            if(string.IsNullOrEmpty(path)||!System.Text.RegularExpressions.Regex.IsMatch(path,@"^[a-zA-Z]:[\\/]")||!Directory.Exists(path)){
                                tip.Text="请选择仍保留本地目录的新记录。";return;
                            }
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path){UseShellExecute=true});
                        }catch{tip.Text="目录暂时无法打开。";}
                    };
                    controls.Children.Add(button);
                }
                FolderButton("原片目录",x=>x.SourceFolder);
                FolderButton("成片目录",x=>x.OutputFolder);
                FolderButton("素材目录",x=>x.ArchiveFolder);
                var recover=new Button{Content="补查录播",Margin=new Thickness(0,8,8,0),ToolTip="检查已结束的录播，按当前自动处理设置补做缺失步骤。"};
                recover.Click+=async (_,__)=>{
                    if(RootPage.Current==null)return;
                    recover.IsEnabled=false;tip.Text="正在检查已结束的录播…";
                    try{
                        tip.Text=await RootPage.Current.RecoverNow();
                        items=await Task.Run(UploadHistoryStore.Recent);Search();
                    }catch(Exception ex){tip.Text="检查未完成 · "+ex.Message;}
                    finally{recover.IsEnabled=true;}
                };
                controls.Children.Add(recover);controls.Children.Add(review);
                bool running=false;
                void Ready()=>review.IsEnabled=!running&&list.SelectedItem is UploadHistoryStore.Receipt row&&!row.Pending&&!string.IsNullOrEmpty(row.BV);
                list.SelectionChanged+=(_,__)=>Ready();
                review.Click+=async (_,__)=>{
                    if(running||!(list.SelectedItem is UploadHistoryStore.Receipt row))return;
                    running=true;Ready();tip.Text="正在核对 "+row.BV;
                    try{
                        tip.Text=await UploadHistoryStore.CheckOne(row);
                        items=await Task.Run(UploadHistoryStore.Recent);Search();
                        list.SelectedItem=items.FirstOrDefault(x=>x.ReceiptName==row.ReceiptName&&list.Items.Contains(x));
                    }catch(Exception){tip.Text="复核未完成，请稍后重试或到创作中心核实。";}
                    finally{running=false;Ready();}
                };
                if(items.Length==0)tip.Text="暂无记录。后续处理的场次会显示在这里。";
                void Search(){
                    list.ItemsSource=items.Where(r=>problems.IsChecked!=true||r.NeedsAttention)
                        .Where(x=>x.ToString().IndexOf(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).ToArray();
                }
                filter.TextChanged+=(_,__)=>Search();problems.Click+=(_,__)=>Search();
                Search();panel.Children.Add(list);dialog.Content=panel;dialog.ShowDialog();
            }catch(Exception ex){Report("无法读取本机场次记录 · "+ex.Message);}
        }
        // No paths, titles, account IDs, free-form exceptions or request bodies in reports.
        internal static string ReportRow(UploadHistoryStore.Receipt row){
            string Stage(string value){
                if(string.IsNullOrWhiteSpace(value))return "无记录";
                if(value.Contains("失败")||value.Contains("未通过")||value.Contains("异常"))return "失败";
                if(value.Contains("等待")||value.Contains("待核")||value.Contains("重试"))return "待处理";
                if(value.Contains("取消"))return "取消";
                return "有记录";
            }
            string upload=row.Checked?"已复核":row.Pending||row.Aid>0?"待核实":Stage(row.Status);
            return $"{row.Updated:MM-dd HH:mm}  录制 {Stage(row.Recording)}  转封装 {Stage(row.Remux)}  压制 {Stage(row.Compression)}  投稿 {upload}  归档 {Stage(row.Archive)}";
        }
        async void SaveReport(object sender,RoutedEventArgs e){
            var dialog=new Microsoft.Win32.SaveFileDialog{FileName="KiraKira-故障报告.txt",Filter="文本文件|*.txt"};
            if(dialog.ShowDialog(Window.GetWindow(this))!=true)return;
            try{
                string file=dialog.FileName;
                await Task.Run(()=>{
                    var rows=UploadHistoryStore.Recent();
                    var info=new[]{
                        "KiraKira "+typeof(ToolboxHomePage).Assembly.GetName().Version,
                        "系统 "+Environment.OSVersion.Version+" · "+(Environment.Is64BitProcess?64:32)+" 位进程 · "+Environment.ProcessorCount+" 个逻辑处理器",
                        "录制模式 "+RecordingModeSettings.AutoRecordEnabled+" · 自动投稿 "+BiliUploadSettings.AutoUploadEnabled,
                        "模型安装 "+string.Join(" / ",Enumerable.Range(0,5).Select(i=>ModelDepot.Installed(i)?"有":"无")),
                        "最近场次 "+rows.Length+" · 待核实 "+rows.Count(x=>x.Pending||x.Aid>0&&!x.Checked)+" · 上传失败 "+rows.Count(x=>x.Status.Contains("失败"))+
                        " · 转封装或弹幕失败 "+rows.Count(x=>x.Remux.Contains("失败")),
                        "未收录账号、路径、视频、标题、字幕和原始日志。"};
                    var events=rows.OrderByDescending(row=>row.Updated).Take(30).Select(ReportRow);
                    File.WriteAllLines(file,info.Concat(new[]{"近期场次处理摘要（最多 30 条）"}).Concat(events),System.Text.Encoding.UTF8);
                });Report("故障报告已保存到本机。", true);
            }catch(Exception ex){Report("未能保存 · "+ex.Message);}
        }
        CancellationTokenSource? audit;
        async void AuditFile(object sender,RoutedEventArgs e){
            if(audit!=null){audit.Cancel();return;}
            var dlg=new Microsoft.Win32.OpenFileDialog{Title="选择要检查的视频",Filter="视频|*.mp4;*.mkv;*.flv;*.ts;*.mov;*.webm"};
            if(dlg.ShowDialog(Window.GetWindow(this))!=true)return;
            bool full=WholeAudit.IsChecked==true;
            using var job=new CancellationTokenSource();
            if(!full)job.CancelAfter(TimeSpan.FromMinutes(3));
            audit=job;WholeAudit.IsEnabled=false;AuditButton.Content="取消检查";
            var progress=new Progress<string>(s=>{if(audit==job&&!job.IsCancellationRequested)Report(s);});
            Report(full?"正在检查整场视频，可随时取消…":"正在抽查视频，不会修改原文件…");
            try{
                string file=dlg.FileName;
                string result=await Task.Run(()=>full?MediaAudit.Full(file,job.Token,progress):Audit(file,job.Token),job.Token);
                Report(result);
            }
            catch(Exception ex){Report(job.IsCancellationRequested?"检查取消或超时。":ex.Message);}
            finally{audit=null;WholeAudit.IsEnabled=true;AuditButton.Content="检查录播";}
        }
        internal static Task<string> Audit(string file,CancellationToken token)=>MediaAudit.Sample(file,token);
        readonly DispatcherTimer boardTimer=new DispatcherTimer {Interval=TimeSpan.FromSeconds(1)};
        int postRevision=-1;
        bool refreshingPosts;
        string? postError;
        async System.Threading.Tasks.Task FetchPostsAsync(){
            refreshingPosts=true;
            int id=PlaybackPage.PostListChanged;
            try{
                var rows=await PlaybackPage.ListPostsAsync();
                if(id==PlaybackPage.PostListChanged){pendingPosts=rows;postError=null;postRevision=id;}
            }catch(Exception ex){postError=ex.Message;}
            finally{refreshingPosts=false;}
        }
        TaskBoard.Row[] pendingPosts=Array.Empty<TaskBoard.Row>();
        void ResumePostClick(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement {DataContext:TaskBoard.Row {PostPath:string path}})return;
            if(CompressSession.Instance.WaitingForUpdate){MessageBox.Show("正在准备更新，请稍后恢复");return;}
            try{PlaybackPage.ResumePost(Window.GetWindow(this),path);}
            catch(Exception ex){MessageBox.Show("无法恢复定时投稿。"+ex.Message);}
            pendingPosts=Array.Empty<TaskBoard.Row>();postRevision=-1;RefreshBoard();
        }
        void ForgetPostClick(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement {DataContext:TaskBoard.Row {PostPath:string path} row})return;
            if(MessageBox.Show("移除这条定时记录？成片和投稿结果记录会保留。\n"+row.Title,
                "移除定时记录",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{PlaybackPage.ForgetPost(path);}
            catch(Exception ex){MessageBox.Show("移除失败。"+ex.Message);}
            pendingPosts=Array.Empty<TaskBoard.Row>();postRevision=-1;RefreshBoard();
        }
        void LocateResult(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement {DataContext:TaskBoard.Row {FilePath:string file}})return;
            try{
                if(!File.Exists(file)||file.Contains("\"")){Report("成片已移动或删除。");return;}
                System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+Path.GetFullPath(file)+"\"");
            }catch(Exception){Report("无法打开文件所在目录。");}
        }
        static string CurrentResources(){
            string result="可用内存 "+LocalInference.FreeMemory()+" MiB";
            try{
                string tool=Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe");
                if(!File.Exists(tool))return result;
                using var proc=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool,"--query-gpu=memory.used,memory.total --format=csv,noheader,nounits"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true});
                if(proc==null)return result;
                if(!proc.WaitForExit(3000)){try{proc.Kill();}catch(Exception){}return result;}
                foreach(var line in proc.StandardOutput.ReadToEnd().Split('\n')){
                    var pair=line.Split(',');
                    if(pair.Length==2&&int.TryParse(pair[0],out var used)&&int.TryParse(pair[1],out var total))
                        result+=$"   ·   显存已用 {used} / {total} MiB"+(total-used<512?"   ·   建议关闭其他预览":"");
                }
            }catch(Exception){}
            return result;
        }
        bool sampling;
        DateTime nextSample,nextReceiptRead;
        string receiptNotice="";
        static string RecordingChecks(){
            if(!RecordingModeSettings.AutoRecordEnabled)return "";
            var dir=RecordingModeSettings.RecordingDirectory;
            var warnings=new System.Collections.Generic.List<string>();
            if(string.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))warnings.Add("请在设置中重新选择录制目录");
            else{
                try{
                    var drive=new DriveInfo(Path.GetPathRoot(dir));
                    if(drive.DriveType==DriveType.Fixed&&drive.AvailableFreeSpace<5L*1024*1024*1024)
                        warnings.Add("录制盘不足 5 GB，请预留原片和压制空间");
                }catch(IOException){warnings.Add("无法读取录制盘剩余空间");}
                catch(ArgumentException){} // UNC share
                if(MaterialSettings.Enabled&&(!Directory.Exists(MaterialSettings.ArchiveRoot)||
                    !MaterialSettings.Separate(MaterialSettings.ArchiveRoot,dir)))
                    warnings.Add("请在设置中指定独立且可用的素材目录");
            }
            if(BiliUploadSettings.AutoUploadEnabled&&!(UserSessionStore.Load()?.Uid>0))warnings.Add("已开自动上传，请在「我的」登录");
            return string.Join(" · ",warnings);
        }
        string recordingChecks="";
        async void SampleMemory(){
            if(!IsVisible||sampling||DateTime.UtcNow<nextSample)return;
            sampling=true;
            try{
                string memory=await Task.Run(CurrentResources);
                if(DateTime.UtcNow>=nextReceiptRead){
                    nextReceiptRead=DateTime.UtcNow.AddMinutes(2);
                    recordingChecks=await Task.Run(RecordingChecks);
                    int issues=await Task.Run(()=>UploadHistoryStore.Recent().Count(r=>r.NeedsAttention));
                    receiptNotice=issues==0?"":$"   ·   {issues} 条记录待核对，点「场次与投稿记录」查看";
                }
                LiveResources.Text=memory+receiptNotice+(recordingChecks==""?"":"\n"+recordingChecks);
            }
            catch(Exception){LiveResources.Text="未能读取资源占用";}
            finally{nextSample=DateTime.UtcNow.AddSeconds(10);sampling=false;}
        }
        void TaskDetails(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement{DataContext:TaskBoard.Row row})return;
            if(row.Category=="上传"||row.Category=="恢复")ShowSessions(sender,e);
            else RootPage.Current?.NavigateToPage(row.Category=="压制"?"ToolboxCompressPage":row.Category=="识别"?"ToolboxSongsPage":"SettingsPage");
        }
        void Hours(){
            var d=new Window{Title="自动处理时段",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,SizeToContent=SizeToContent.WidthAndHeight,ResizeMode=ResizeMode.NoResize};
            d.SetResourceReference(BackgroundProperty,"MacCardBrush");d.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var row=new StackPanel{Margin=new Thickness(20),Width=350};d.Content=row;
            var c=ProcessingHours.Current;
            var on=new CheckBox{Content="限制自动压制与自动投稿的开始时间",IsChecked=c.Enabled};
            row.Children.Add(on);
            var hours=new WrapPanel{Margin=new Thickness(0,14,0,10)};row.Children.Add(hours);
            ComboBox Hour(int initial){
                var combo=new ComboBox{ItemsSource=Enumerable.Range(0,24).Select(i=>$"{i:00}:00").ToList(),SelectedIndex=initial,MinWidth=115};
                hours.Children.Add(combo);return combo;
            }
            var start=Hour(c.Start);
            hours.Children.Add(new TextBlock{Text=" 至 ",Margin=new Thickness(8),VerticalAlignment=VerticalAlignment.Center});
            var end=Hour(c.End);
            row.Children.Add(new TextBlock{Text="按本机时间，可跨午夜。录制、识别、手动操作和已开始的任务不受影响。请保持软件运行。",TextWrapping=TextWrapping.Wrap});
            var save=new Button{Content="保存",Margin=new Thickness(0,14,0,0),HorizontalAlignment=HorizontalAlignment.Right};
            save.SetResourceReference(StyleProperty,"MacAccentButtonStyle");
            save.Click+=(_,__)=>{try{ProcessingHours.Save(start.SelectedIndex,end.SelectedIndex,on.IsChecked==true);ProcessingHours.Wake();d.Close();}catch(Exception ex){MessageBox.Show(ex.Message);}};
            row.Children.Add(save);d.ShowDialog();
        }
        async void Maintain(object sender,RoutedEventArgs e){
            var b=(Button)sender;
            b.IsEnabled=false;
            try{
                switch(b.Tag as string){
                    case "hours":Hours();break;
                    case "backup":
                        var save=new Microsoft.Win32.SaveFileDialog{Filter="本机加密备份|*.kirabak",FileName="KiraKira-"+DateTime.Now.ToString("yyyyMMdd-HHmm")};
                        if(save.ShowDialog()!=true)return;
                        UpdateBackup.Export(RootPage.Current?.Model.Recorder??throw new IOException("录制服务尚未就绪"),save.FileName);
                        Report("已备份直播间、设置、字幕样式与模板，仅供本机当前账户和原配置目录恢复。");break;
                    case "restore":
                        var open=new Microsoft.Win32.OpenFileDialog{Filter="本机加密备份|*.kirabak"};
                        if(open.ShowDialog()!=true||MessageBox.Show("下次启动时用备份覆盖当前设置、直播间和模板？恢复前会保留一份原设置。","恢复设置",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                        UpdateBackup.Schedule(open.FileName);Report("已安排下次启动时恢复，当前任务不受影响。");break;
                    case "check":
                        await Task.Run(Maintenance.ReadPending);RefreshBoard();
                        Report((Maintenance.Recovery.Length>0?Maintenance.Recovery:"未发现待恢复的压制和近 30 天待上传录播。")+
                            (Maintenance.ScanFile==null?"":" 歌舞扫描未结束 · "+Path.GetFileName(Maintenance.ScanFile)));break;
                    case "disk":
                        Report("正在统计可读取的文件…");
                        Report(await Task.Run(()=> $"录播目录 {Maintenance.Size(RecordingModeSettings.RecordingDirectory)/1073741824d:0.00} GiB    素材目录 {Maintenance.Size(MaterialSettings.ArchiveRoot)/1073741824d:0.00} GiB\n"+ModelPanel.Occupancy()));break;
                    case "sweep":
                        Report("清理了 "+await Task.Run(Maintenance.Sweep)+" 项过期临时文件或已完成分片目录。已保留续传数据。");break;
                    case "repair":
                        if(VideoCompressService.Recognizing||LocalInference.Recording||TaskBoard.Busy){Report("请等录制、识别和导出结束。");return;}
                        if(MessageBox.Show("检查已安装的可选模型，联网补齐损坏的模型，并在录制模式下恢复缺失的识别环境。继续吗？","组件修复",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
                        Report("正在检查组件…");Report(await Task.Run(ModelDepot.Repair));break;
                }
            }catch(Exception ex){Report("维护未完成 · "+ex.Message);}
            finally{b.IsEnabled=true;}
        }
        void ConfigureKeys(object sender,RoutedEventArgs e)=>GlobalKeys.Current?.Configure();
        void ViewPost(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement{DataContext:TaskBoard.Row{BV:string code}}||
                !System.Text.RegularExpressions.Regex.IsMatch(code,@"\ABV[A-Za-z0-9]{10}\z"))return;
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://www.bilibili.com/video/"+code){UseShellExecute=true});}
            catch{Report("无法打开浏览器，稿件号为 "+code);}
        }
        internal static string EncoderTest(){
            if(!File.Exists(VideoCompressService.FfmpegPath))return "缺少 FFmpeg";
            using var test=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-hide_banner -nostdin -v error -f lavfi -i color=s=64x64:d=0.2 -frames:v 1 -threads 1 -c:v libx264 -f null -"){
                CreateNoWindow=true,UseShellExecute=false});
            if(test==null)return "编码器未启动";
            if(!test.WaitForExit(7000)){try{test.Kill();}catch(Exception){}return "编码器超时";}
            return test.ExitCode==0?"H.264 软件编码测试通过":"H.264 编码测试失败";
        }
        async void HealthCheck(object sender,RoutedEventArgs e){
            var button=(Button)sender;button.IsEnabled=false;
            try{
                var account=BiliUploadService.LoginStatus(UserSessionStore.Load());
                var report=await Task.Run(()=>{
                    string Free(string path){
                        try{return (new DriveInfo(Path.GetPathRoot(path)).AvailableFreeSpace/1073741824d).ToString("0.0")+" GiB";}
                        catch{return "未知";}
                    }
                    string dir=RecordingModeSettings.RecordingDirectory??"";
                    return "临时盘剩余 "+Free(Path.GetTempPath())+"   ·   "+
                        (Directory.Exists(dir)?"录制盘剩余 "+Free(dir):"未找到录制目录")+"   ·   "+EncoderTest()+"\n"+
                        CurrentResources()+"\n"+string.Join("   ·   ",Enumerable.Range(0,Math.Min(ModelDepot.Titles.Length,5))
                            .Select(i=>ModelDepot.Titles[i].Split(' ')[0]+(ModelDepot.Installed(i)?"已安装":"未安装")));
                });
                report+="\n"+await account;
                Report(report);
            }catch(Exception ex){Report("检查失败 · "+ex.Message);}
            finally{button.IsEnabled=true;}
        }
        readonly System.Collections.ObjectModel.ObservableCollection<TaskBoard.Row> boardRows=new();
        void TaskHelp(object sender,RoutedEventArgs e)=>kirakira.WPF.Controls.TutorialDialog.Topic(this,"任务中心");
        void FilterJobs(object sender,SelectionChangedEventArgs e){
            if(IsLoaded&&JobFilter!=null)RefreshBoard(true);
        }
        private void RefreshBoard(bool force=false)
        {
            if(!force&&Mouse.Captured!=null)return;
            if(postRevision!=PlaybackPage.PostListChanged&&!refreshingPosts)_=FetchPostsAsync();
            var all=pendingPosts.Concat(TaskBoard.Snapshot(RootPage.Current?.Model.Recorder)).ToArray();
            var filter=JobFilter.SelectedIndex;
            string Kind(string category)=>category switch{
                "录制" or "识别" or "压制" or "导出" or "上传"=>category,
                "合并"=>"录制","恢复"=>"上传",_=>"其他"};
            var type=JobCategory.SelectedIndex>0?(JobCategory.SelectedItem as ComboBoxItem)?.Content as string:null;
            var rows=all.Where(r=>(filter<=0||r.Group==filter)&&(type==null||Kind(r.Category)==type)).ToArray();
            JobCounts.Text=$"进行中 {all.Count(r=>r.Group==1)}   ·   待处理 {all.Count(r=>r.Group==2)}   ·   已完成 {all.Count(r=>r.Group==3)}";
            TaskSummary.Text=rows.Length==0?"暂无任务 · 录制、压制、上传和合并":$"共 {rows.Length} 条"+(pendingPosts.Length>0?$" · {pendingPosts.Length} 条定时投稿待确认":"");
            if(filter>0||type!=null)TaskSummary.Text=rows.Length==0?"当前筛选下没有任务":$"显示 {rows.Length} / {all.Length} 条";
            if(BiliUploadService.TransfersPaused)TaskSummary.Text="上传已暂停 · 正在进行的请求会先完成";
            if(postError!=null)TaskSummary.Text="定时记录读取失败 · "+postError;
            if(AllTasks.ItemsSource!=boardRows)AllTasks.ItemsSource=boardRows;
            for(int i=0;i<rows.Length;i++){
                if(i>=boardRows.Count)boardRows.Add(rows[i]);
                else if(!boardRows[i].Reuse(rows[i]))boardRows[i]=rows[i];
            }
            while(boardRows.Count>rows.Length)boardRows.RemoveAt(boardRows.Count-1);
        }
        void PromoteRender(object sender,RoutedEventArgs e){
            if(sender is FrameworkElement { DataContext: TaskBoard.Row row })row.First?.Invoke();
            RefreshBoard();
        }
        void PauseWork(object sender,RoutedEventArgs e){
            if(sender is FrameworkElement { DataContext: TaskBoard.Row row })row.Toggle?.Invoke();
            RefreshBoard();
        }
        void StopPendingPost(object sender,RoutedEventArgs e){
            if(sender is not FrameworkElement { DataContext: TaskBoard.Row row }||row.Stop==null)return;
            if((row.Category=="压制"||row.Category=="导出")&&MessageBox.Show(
                row.Category=="压制"?"停止本批全部压制任务？已完成的文件会保留。":"取消这次后台导出？已完成的文件会保留。",
                row.StopLabel,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            row.Stop();
            RefreshBoard();
        }
        private void RetryJob(object sender,RoutedEventArgs e)
        {
            if(sender is not FrameworkElement { DataContext: TaskBoard.Row row } || row.Retry==null)return;
            if(CompressSession.Instance.WaitingForUpdate){MessageBox.Show("正在准备更新，请稍后重试");return;}
            if(row.Category=="上传" && MessageBox.Show("请先确认投稿管理中没有对应稿件。继续会重新上传并提交。","重试上传",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            try{row.Retry();RefreshBoard();}
            catch(Exception ex){MessageBox.Show("无法重试 · "+ex.Message);}
        }

        void ToolKey(object sender,KeyEventArgs e){
            if(e.Key!=Key.Enter&&e.Key!=Key.Space)return;
            if(e.OriginalSource!=sender)return;
            e.Handled=true;
            OpenTool(sender);
        }
        private void ToolCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled=true;
            OpenTool(sender);
        }
        static void OpenTool(object sender){
            if (sender is not FrameworkElement { Tag: string tag }) return;
            if(tag=="LocalTimeline"){PlaybackPage.RequestTimeline();tag="PlaybackPage";}
            if (tag == "SongCut") tag="ToolboxSongsPage";
            RootPage.Current?.NavigateToPage(tag);
        }

        private void OpenCompression_Click(object sender, RoutedEventArgs e) =>
            RootPage.Current?.NavigateToPage("ToolboxCompressPage");

        private void AttachCompressionPanel()
        {
            if (this.compressionSubscribed) return;
            this.compressionSubscribed = true;
            var session = CompressSession.Instance;
            this.CompressionItems.ItemsSource = session.Items;
            session.Items.CollectionChanged += this.CompressionItems_CollectionChanged;
            session.PropertyChanged += this.CompressionSession_PropertyChanged;
            this.UpdateCompressionPanel();
        }

        private void DetachCompressionPanel()
        {
            if (!this.compressionSubscribed) return;
            this.compressionSubscribed = false;
            CompressSession.Instance.Items.CollectionChanged -= this.CompressionItems_CollectionChanged;
            CompressSession.Instance.PropertyChanged -= this.CompressionSession_PropertyChanged;
        }

        private void CompressionSession_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CompressSession.Progress)) this.UpdateCompressionPanel();
        }

        private void CompressionItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            this.UpdateCompressionPanel();
        }

        private void UpdateCompressionPanel()
        {
            if (!this.Dispatcher.CheckAccess())
            {
                this.Dispatcher.BeginInvoke(new System.Action(this.UpdateCompressionPanel));
                return;
            }
            var session = CompressSession.Instance;
            var count = session.Items.Count;
            this.CompressionPanel.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var busy = session.IsBusy;
            OpenCompression.Content = busy ? "查看进度" : count > 0 ? "管理队列" : "添加视频";
            CompressionSummaryText.Text = busy
                ? (session.IsPaused ? "已暂停" : "压制中") + "   " + session.CountText + $"   ·   整批 {session.OverallPercent:0.00}%"
                : count > 0 ? $"{count} 个任务" : "压缩录播视频，可同时烧录弹幕";
            CompressionProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            if (!busy) return;
            var p = session.Progress;
            CompressionProgressBar.IsIndeterminate = p.TotalDurationSec <= 0;
            CompressionProgressBar.Value = p.Percent;
            CompressionProgressText.Text = p.TotalDurationSec > 0 ? $"{p.Percent:0.00}%" : "准备中";
            CompressionCurrentText.Text = session.ActiveItem?.Edition + "   " + session.CurrentName;
            CompressionCurrentText.ToolTip = session.OutputPath;
            CompressionRemainingText.Text = $"{MediaProbe.FormatDuration(p.OutTimeSec)} / {MediaProbe.FormatDuration(p.TotalDurationSec)}     ·     {p.Speed:0.00}×     ·     已输出 {MediaProbe.FormatSize(p.TotalSizeBytes)}     ·     整批{session.RemainingText}";
        }
    }
}
