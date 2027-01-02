#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using Newtonsoft.Json.Linq;
using Microsoft.WindowsAPICodePack.Dialogs;
using Microsoft.WindowsAPICodePack.Dialogs.Controls;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        sealed class PastCut
        {
            public double Start,End;
            public bool Published;
        }
        static readonly object CutGate=new();
        static string CutLog(string key)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A[a-fA-F0-9]{64}\z"))throw new InvalidDataException();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"clip-receipts","cuts-"+key+".json");
        }
        static List<PastCut> ReadCuts(string file)=>File.Exists(file)?
            Newtonsoft.Json.JsonConvert.DeserializeObject<List<PastCut>>(File.ReadAllText(file))??new():new();
        static bool SimilarCut(double a,double b,double c,double d)
            => b>a && d>c && Math.Min(b,d)-Math.Max(a,c)>=.85*Math.Max(b-a,d-c);
        static void RememberCuts(ClipReceipt receipt,bool published)
        {
            if(string.IsNullOrEmpty(receipt.SourceKey)||receipt.Intervals==null)return;
            try{
                lock(CutGate){
                    var file=CutLog(receipt.SourceKey!);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var history=ReadCuts(file);
                    foreach(var cut in receipt.Intervals){
                        if(cut==null||!(cut.Start>=0 && cut.End>cut.Start)||double.IsInfinity(cut.End))continue;
                        bool sent=published;
                        history.RemoveAll(old=>{
                            if(old==null)return true;
                            if(old.Start!=cut.Start||old.End!=cut.End)return false;
                            sent|=old.Published;return true;
                        });
                        history.Add(new PastCut{Start=cut.Start,End=cut.End,Published=sent});
                    }
                    var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                    File.WriteAllText(tmp,Newtonsoft.Json.JsonConvert.SerializeObject(history.Skip(Math.Max(0,history.Count-1500))));
                    if(File.Exists(file))File.Replace(tmp,file,null);
                    else File.Move(tmp,file);
                }
            }catch(Exception ex){logger.Debug(ex,"保存选段历史失败");}
        }
        static void TrackRanges(ClipReceipt receipt,string file,(double Start,double End)[] cuts){
            receipt.SourceKey=RecognitionCache.Key(RecognitionCache.Version(file));
            receipt.Intervals=cuts.Select(x=>new PastCut{Start=x.Start,End=x.End}).ToArray();
        }
        private sealed class ClipReceipt
        {
            public List<string> Files { get; set; } = new();
            public bool Pending { get; set; }
            public string? Bvid { get; set; }
            public string? SourceKey { get; set; }
            public PastCut[]? Intervals { get; set; }
        }
        private static readonly HashSet<string> Submitting = new(StringComparer.Ordinal);
        private string ReceiptPath(IEnumerable<Segment> ranges)
        {
            var identity=source.Dvr ? $"dvr-{_selectedRoom?.RoomConfig.RoomId}-{editSessionId}" :
                source.Path + "|" + File.GetCreationTimeUtc(source.Path).Ticks;
            if(WithComments.IsChecked==true)identity+=ComposedChat?"|chat-v3:"+Newtonsoft.Json.JsonConvert.SerializeObject(ChatState()):"|danmaku";
            if(ExactFrames.IsChecked==true)identity+="|exact";
            if(Joining)identity+="|join-v1:"+FadeParts.IsChecked;
            var layers=OutputLayers();
            if(layers.Length>0)identity+=Newtonsoft.Json.JsonConvert.SerializeObject(layers.Select(x=>new{x,modified=x.Zoom||x.Mask||x.Processing||x.Book!=null?0:File.GetLastWriteTimeUtc(x.FileName).Ticks}));
            var data=Newtonsoft.Json.JsonConvert.SerializeObject(new {identity,ranges});
            using var hash=System.Security.Cryptography.SHA256.Create();
            var key=BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(data))).Replace("-","");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"clip-receipts",key+".json");
        }
        private string editSessionId="";
        private static void Remember(string path,ClipReceipt record)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(path,Newtonsoft.Json.JsonConvert.SerializeObject(record));
        }
        private DateTime nextRangeCheck;
        private int exportedCount, exportTotal;
        private bool cancelled;
        private void CancelClipExport(object sender,RoutedEventArgs e)
        {
            cancelled=true;exportCancel?.Cancel();
            CancelExport.IsEnabled=false;
        }
        private void ClipMeter(string phase, double? percent)
        {
            ClipProgress.Visibility=percent.HasValue?Visibility.Visible:Visibility.Collapsed;
            ClipProgress.Value=Math.Max(0,Math.Min(100,percent??0));
            ClipStage.Text=percent.HasValue?$"{phase}   {Math.Floor(ClipProgress.Value)}%":phase;
        }
        private void ResetExport()
        {
            exporting=false;
            RunBehind.IsEnabled=ProjectButton.IsEnabled=BatchTools.IsEnabled=RangeTools.IsEnabled=LayerBar.IsEnabled=Layers.IsHitTestVisible=Sessions.IsEnabled=ClipOptions.IsEnabled=true;
            Export.IsEnabled=PublishClip.IsEnabled=CancelExport.IsEnabled=true;
            ClipPause.Visibility=CancelExport.Visibility=ClipTransfer.Visibility=Visibility.Collapsed;
            CloseEditor.IsEnabled=true;Buttons();
        }
        private static string FolderPreference => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName, "clip-export-folder.txt");

        internal static string? ReadExportFolder(string preference)
        {
            try {
                if(!File.Exists(preference))return null;
                string path=File.ReadAllText(preference).Trim();
                return Path.IsPathRooted(path) && Directory.Exists(path) ? path : null;
            }
            catch(IOException){return null;}
            catch(UnauthorizedAccessException){return null;}
            catch(ArgumentException){return null;}
        }

        internal static void SaveExportFolder(string preference,string? folder)
        {
            if(string.IsNullOrEmpty(folder)){
                if(File.Exists(preference))File.Delete(preference);
                return;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(preference)!);
            File.WriteAllText(preference,folder);
        }

        private void ShowExportFolder(string? folder)
        {
            LocalFolderHint.Text=folder==null?"导出时选择文件夹":"保存到  "+folder;
            LocalFolderHint.ToolTip=folder??"可在选择文件夹时勾选记住位置";
            ForgetExportFolder.Visibility=folder==null?Visibility.Collapsed:Visibility.Visible;
        }
        private void LocalFolderHint_Loaded(object sender,RoutedEventArgs e)
            =>ShowExportFolder(ReadExportFolder(FolderPreference));
        private void ForgetExportFolder_Click(object sender,RoutedEventArgs e)
        {
            try {
                SaveExportFolder(FolderPreference,null);
                ShowExportFolder(null);
                ClipHint.Text="下次导出时将重新选择文件夹";
            }catch(Exception ex){ClipHint.Text="未能取消记住文件夹："+ex.Message;}
        }

        private string? ChooseExportFolder(out bool remember)
        {
            remember=false;
            using var picker=new CommonOpenFileDialog {
                Title="选择切片导出文件夹", IsFolderPicker=true, Multiselect=false,
                EnsurePathExists=true, RestoreDirectory=true
            };
            var keep=new CommonFileDialogCheckBox("下次仍导出至此文件夹",false);
            picker.Controls.Add(keep);
            if(picker.ShowDialog(Window.GetWindow(this))!=CommonFileDialogResult.Ok)return null;
            remember=keep.IsChecked;
            if(!Directory.Exists(picker.FileName))throw new DirectoryNotFoundException("所选文件夹不可用，请重新选择");
            return picker.FileName;
        }

        void ClearExportLink(){
            LocateLast.Visibility=Visibility.Collapsed;LocateLast.Tag=null;
        }
        void ExportLink(string file){
            LocateLast.Tag=file;LocateLast.ToolTip=file;LocateLast.Visibility=Visibility.Visible;
        }
        void RevealLast(object sender,RoutedEventArgs e){
            if(LocateLast.Tag is not string path||!File.Exists(path)){
                ClearExportLink();ClipHint.Text="文件已移动，请在保存目录里查找。";return;
            }
            try{System.Diagnostics.Process.Start("explorer.exe","/select,\""+Path.GetFullPath(path)+"\"");}
            catch(Exception){ClipHint.Text="请打开保存目录："+Path.GetDirectoryName(path);}
        }
        private async void ExportClips(object sender,RoutedEventArgs e)
        {
            var server=_playbackServer;
            if(editSession==null || exporting || source.Duration<=0 || projectBusy)return;
            if(CameraBusy){ClipHint.Text="请等待镜头跟踪完成或取消跟踪。";return;}
            if(captionJob!=null){ClipHint.Text="请先等待识别完成或取消识别。";return;}
            if(!CommitOpenCue())return;
            StopAudioSample();
            if(LayerList.Items.Cast<ClipLayer>().Any(x=>x.Included&&!x.Zoom&&!x.Mask&&x.Book==null&&!File.Exists(x.FileName))){
                ClipHint.Text="有图层的原文件丢失，请重新导入或移除后再导出。";return;
            }
            bool withDm=WithComments.IsChecked==true;
            if(withDm && (loadingComments || (!chatReady || (!LiveComments && !File.Exists(commentFile))))){
                ClipHint.Text=loadingComments?"正在加载弹幕，请稍候":"没有匹配的弹幕，请重试或关闭弹幕";return;
            }
            if (Segments.SelectedIndex>=0 && !ValidRange()) {ClipHint.Text="请检查选中片段起止时间";return;}
            var ranges=Segments.Items.Cast<Segment>().Select(x=>new Segment{Start=x.Start,End=x.End}).ToList();
            if (ranges.Count==0)
            {
                if (!ValidRange()) { ClipHint.Text="请检查起止时间"; return; }
                ranges.Add(new Segment{Start=left,End=right});
            }
            bool join=Joining,fade=join&&FadeParts.IsChecked==true;
            var cuts=ranges.Select(r=>(r.Start,r.End)).ToArray();
            var outputs=join?new List<Segment>{new Segment{Start=0,End=ranges.Sum(r=>r.End-r.Start)}}:ranges;
            bool publish=sender==PublishClip;
            if(publish && songEdit!=null){
                if(string.IsNullOrWhiteSpace(songEdit.Track)||string.IsNullOrWhiteSpace(songEdit.Cast)||
                    !(songEdit.Kind=="翻唱"||songEdit.Kind=="翻跳"||songEdit.Kind=="唱跳")){
                    ClipHint.Text="请返回歌舞页，核对曲名、表演者和类型后再投稿。";return;
                }
                if(songEdit.NeedsLyrics && !LayerList.Items.Cast<ClipLayer>().Any(l=>l.Included&&l.Caption&&l.Book==null&&
                    ranges.All(r=>l.Start<r.End&&(l.End<=0||l.End>r.Start)))){
                    ClipHint.Text="缺少歌舞歌词轨，请返回歌舞页核对分唱字幕或确认原画歌词。";return;
                }
            }
            bool template=publish&&UseClipPlan.IsChecked==true;
            if(publish && SendMode.IsChecked!=true)return;
            var title=ClipTitle.Text.Trim();
            if(!publish && title.Length==0)title="时间轴切片";
            if (title.Length==0) { ShowIssue(ClipTitle,"请填写视频标题"); return; }
            string? room=selectedFile?.Room??_selectedRoom?.RoomConfig.RoomId.ToString();
            string origin=string.IsNullOrWhiteSpace(room)?ClipSource.Text.Trim():"https://live.bilibili.com/"+room;
            if(publish&&origin.Length==0){ClipOrigin.Visibility=Visibility.Visible;ShowIssue(ClipSource,"请填写转载来源");return;}
            var options=new UploadOverrides { CoverPath=template?null:cover,Title=title, Desc=ClipDescription.Text, Tags=ClipTags.Text,
                Source=origin };
            var account=publish?UserSessionStore.Load():null;
            var cookie=account?.Cookie;
            if(publish && !CheckPost(account,options,template,ranges))return;
            DateTime? postAt=null;
            if(publish&&SchedulePost.IsChecked==true){
                if(!ClipDelivery.ParseTime(PostTime.Text,DateTime.Now,out var at)){
                    ShowIssue(PostTime,"请填写未来的本机时间，例如 "+DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm"));return;
                }
                postAt=at;
            }
            string receiptPath;
            ClipReceipt receipt;
            try
            {
                receiptPath=ReceiptPath(ranges);
                receipt=publish && File.Exists(receiptPath)
                    ? Newtonsoft.Json.JsonConvert.DeserializeObject<ClipReceipt>(File.ReadAllText(receiptPath)) ?? throw new InvalidDataException()
                    : new ClipReceipt();
                if (publish && !string.IsNullOrWhiteSpace(receipt.Bvid)) { ClipHint.Text="这组选段已投稿："+receipt.Bvid; return; }
                if(publish && receipt.Pending && RetryPost.IsChecked!=true){
                    RetryPost.Visibility=Visibility.Visible;
                    ClipHint.Text="上次结果未知，请核对创作中心后再确认";return;
                }
                if (receipt.Files==null || receipt.Files.Count>outputs.Count || receipt.Files.Any(f=>!File.Exists(f))) receipt.Files=new List<string>();
            }
            catch(Exception ex) { ClipHint.Text="无法核对投稿记录："+ex.Message;return; }
            if(Submitting.Contains(receiptPath)){ClipHint.Text="这组选段正在处理或等待定时上传，请查看任务中心。";return;}
            if(publish && File.Exists(PostFile(receiptPath))){
                ClipHint.Text="同一组选段有待恢复的定时记录，请到任务中心核对或移除。";return;
            }
            if(!source.Dvr){
                try{
                    TrackRanges(receipt,source.Path,cuts);
                    List<PastCut> past;
                    lock(CutGate)past=ReadCuts(CutLog(receipt.SourceKey!));
                    var repeated=cuts.Where(c=>past.Any(p=>p!=null&&(!publish||p.Published)&&SimilarCut(c.Start,c.End,p.Start,p.End))).ToArray();
                    if(repeated.Length>0){
                        var before=editSession;var rev=revision;
                        var action=publish?"投稿":"导出";
                        var msg=$"有 {repeated.Length} 段与以前{action}的内容重合至少 85%。\n"+
                            string.Join("\n",repeated.Take(5).Select(x=>Stamp(x.Start)+" – "+Stamp(x.End)));
                        if(!EditorDialog("可能重复"+action,new TextBlock{Text=msg,TextWrapping=TextWrapping.Wrap},"仍然"+action)
                            ||before!=editSession||rev!=revision)return;
                    }
                }catch(Exception ex){
                    logger.Debug(ex,"无法比较历史选段");
                    if(!EditorDialog("无法比较历史选段",new TextBlock{Text="未能读取本地选段历史，请自行核对重复内容。"},"继续"))return;
                }
            }
            if(publish){
                var before=editSession;var rev=revision;
                if(!ConfirmPost(account!,options,template,ranges,receipt.Files.Count) || before!=editSession || rev!=revision)return;
                if(UserSessionStore.Load()?.Cookie!=cookie){ClipHint.Text="登录账号已变更，请重新核对。";return;}
            }
            string? destination=null;
            bool picked=false,remember=false;
            if(!publish){
                try{
                    destination=ReadExportFolder(FolderPreference);
                    ShowExportFolder(destination);
                    if(destination==null){
                        var session=editSession;
                        destination=ChooseExportFolder(out remember);
                        if(destination==null || editSession!=session || session.IsCancellationRequested)return;
                        picked=true;
                    }
                }catch(Exception ex){ClipHint.Text="无法选择导出文件夹："+ex.Message;return;}
            }
            var targetFolder=destination??(editingLocal?Path.Combine(Path.GetDirectoryName(source.Path)!,"时间轴切片"):
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),kirakiraVersion.ProfileName,"Clips"));
            try{
                if(receipt.Files.Count<outputs.Count){
                    string warning=ClipDelivery.SpaceWarning(targetFolder,outputs.Skip(receipt.Files.Count).Sum(x=>x.End-x.Start),join,Portrait.IsChecked==true);
                    if(warning.Length>0&&!EditorDialog("磁盘空间提醒",new TextBlock{Text=warning,TextWrapping=TextWrapping.Wrap},"继续导出"))return;
                }
            }catch(Exception ex){ClipHint.Text="检查输出目录失败，"+ex.Message;return;}
            if(!publish && ProMode.IsChecked!=true){
                var currentSession=editSession;var currentRevision=revision;
                var enabled=LayerList.Items.Cast<ClipLayer>().Count(x=>x.Included);
                var hidden=LayerList.Items.Count-enabled;
                var detail=new TextBlock{TextWrapping=TextWrapping.Wrap,Text=OutputInfo.Text+"\n"+
                    (withDm?"带弹幕":"不带弹幕")+"   ·   "+enabled+" 个图层"+(hidden>0?"（已排除 "+hidden+" 层）":"")+"   ·   "+
                    (RunBehind.IsChecked==true?"后台导出":"直接导出")+"\n"+
                    (Portrait.IsChecked==true?"竖屏裁剪":"保留原画幅")+" · "+
                    (ExactFrames.IsChecked==true||join||withDm||OutputLayers().Length>0?"精确压制":"快速导出，切点可能受关键帧影响")+
                    "\n\n保存到\n"+targetFolder+
                    "\n\n只保存到电脑，不会投稿。"};
                if(!EditorDialog("导出 "+outputs.Count+" 个视频",detail,"开始导出")||currentSession!=editSession||currentRevision!=revision)return;
            }
            if(!publish&&RunBehind.IsChecked==true){
                try{
                    if(picked){SaveExportFolder(FolderPreference,remember?destination:null);ShowExportFolder(remember?destination:null);}
                    QueueRender(destination!,title,receiptPath,cuts,join,fade,withDm);
                }catch(Exception ex){ClipHint.Text=ex.Message;}
                return;
            }
            var reviewFolder=CoverPlan.Scratch();
            bool handedOff=false;
            using var scope=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            var ct=scope.Token;
            if (!Submitting.Add(receiptPath)) { ClipHint.Text="选段正在处理";return; }
            exportCancel=scope;
            var layers=OutputLayers();
            RunBehind.IsEnabled=ProjectButton.IsEnabled=BatchTools.IsEnabled=RangeTools.IsEnabled=LayerBar.IsEnabled=Layers.IsHitTestVisible=Sessions.IsEnabled=ClipOptions.IsEnabled=false;
            RetryPost.IsChecked=false;
            var files=publish ? receipt.Files : new List<string>();
            exporting=true;Buttons();
            ClipMeter("正在准备导出",0);
            cancelled=false;
            exportedCount=files.Count;
            exportTotal=outputs.Count;
            Export.IsEnabled=PublishClip.IsEnabled=CloseEditor.IsEnabled=false;
            CancelExport.Visibility=ClipTransfer.Visibility=Visibility.Visible;
            try
            {
                if (publish)
                {
                    for(int k=0;k<files.Count;k++)
                    {
                        var existing=files[k];
                        var duration=await Task.Run(()=>MediaProbe.Probe(existing)?.DurationSec ?? 0,ct);
                        if(duration<.4 || Math.Abs(duration-(outputs[k].End-outputs[k].Start))>.5)
                        { files.RemoveRange(k,files.Count-k);break; }
                    }
                    exportedCount=files.Count;
                }
                foreach(var seg in outputs.Skip(files.Count))
                {
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                    ClipHint.Text=$"正在导出 {files.Count+1}/{exportTotal}  ·  {seg}";
                    var input=source;
                    if(source.Dvr){
                        input=server!.EditorSource();
                        if(!input.Dvr)throw new InvalidOperationException("直播来源已切换，请更新范围");
                    }
                    try{
                        var folder=targetFolder;
                        IEnumerable<string>? rows=null;
                        if(withDm){
                            ClipHint.Text=$"截取弹幕并压制 · {files.Count+1}/{exportTotal}";
                            rows=ComposedChat?DvrRows():File.ReadLines(commentFile!);
                        }
                        int index=exportedCount;
                        string stage=(join?$"正在拼接 {cuts.Length} 段":layers.Length>0?"正在合成画面":withDm?"正在导出 · 弹幕压制":ExactFrames.IsChecked==true?"正在导出 · 精确压制":"正在导出")+$"  {index+1}/{exportTotal}";
                        ClipMeter(stage,100d*index/exportTotal);
                        var progress=new Progress<double>(fraction=>{
                            if(exportCancel!=scope || ct.IsCancellationRequested || index!=exportedCount)return;
                            ClipMeter(stage,Math.Max(ClipProgress.Value,(index+Math.Min(.999,fraction))*100/exportTotal));
                        });
                        var exact=ExactFrames.IsChecked==true;
                        var file=await Task.Run(()=>join
                            ? TimelineClip.ExportSequence(input.Path,folder,title,cuts,rows,ct,progress,layers,fade)
                            : TimelineClip.ExportLayers(input.Path,folder,title,seg.Start,seg.End,rows,ct,progress,exact,layers),ct);
                        ct.ThrowIfCancellationRequested();
                        files.Add(file);
                    }finally{if(input.Dvr)RemoveSnapshot(input);}
                    if(publish){receipt.Files=files;Remember(receiptPath,receipt);}
                    exportedCount++;
                    ClipMeter($"已导出  {exportedCount}/{exportTotal}",100d*exportedCount/exportTotal);
                    if(cancelled) throw new OperationCanceledException("已取消导出");
                }
                RememberCuts(receipt,false);
                if (!publish) {
                    ExportLink(files.Last());
                    string auditNote=auditOutput?await MediaAudit.CheckOutputs(files,ct,
                        (n,total)=>ClipMeter($"抽查成片 {n}/{total}",100d*(n-1)/total)):"";
                    ClipHint.Text=$"已保存 {files.Count} 段"+auditNote+"\n"+files.Last();
                    if(picked){
                        try{
                            SaveExportFolder(FolderPreference,remember?destination:null);
                            ShowExportFolder(remember?destination:null);
                            ClipHint.Text+=remember?"\n下次仍导出至此文件夹":"\n下次导出时重新选择文件夹";
                        }catch(Exception ex){ClipHint.Text+="\n导出成功，但未能保存文件夹偏好："+ex.Message;}
                    }
                    return;
                }
                ct.ThrowIfCancellationRequested();
                if(cancelled) throw new OperationCanceledException("已取消导出");
                if(template){
                    ClipMeter("正在生成切片封面",null);
                    var match=ClipContext(title);
                    var plan=ProjectDesign();
                    var generated=await Task.Run(()=>plan.Generate(files[0],reviewFolder,match,ct),ct);
                    ClipMeter("等待封面确认",null);
                    options.CoverPath=await CoverReview.Choose(title,generated,reviewFolder,0,ct);
                }
                if(UserSessionStore.Load()?.Cookie!=cookie)throw new InvalidOperationException("账号已变化，请重新确认。");
                if(postAt.HasValue){
                    ct.ThrowIfCancellationRequested();
                    if(postAt.Value<=DateTime.Now)throw new InvalidOperationException("预定时间已过，请重新选择时间。");
                    if(!File.Exists(options.CoverPath))throw new IOException("已确认的封面已丢失。");
                    Directory.CreateDirectory(reviewFolder);
                    var still=Path.Combine(reviewFolder,Guid.NewGuid().ToString("N")+Path.GetExtension(options.CoverPath));
                    File.Copy(options.CoverPath!,still);options.CoverPath=still;
                    var intact=ClipDelivery.WatchFiles(files.Concat(new[]{still}).ToArray());
                    QueuePost(postAt.Value,receiptPath,receipt,options,account!,reviewFolder,intact);
                    handedOff=true;
                    SchedulePost.IsChecked=AuthorizePost.IsChecked=false;ScheduleFields.Visibility=Visibility.Collapsed;PostTime.Clear();
                    ClipHint.Text="已定时 "+postAt.Value.ToString("MM-dd HH:mm")+" 上传，可在任务中心取消。请保持软件运行。";
                    return;
                }
                CancelExport.Visibility=Visibility.Collapsed;
                ClipPause.Visibility=Visibility.Visible;
                string uploading="正在上传";
                ClipMeter(uploading,0);
                bool committing=false;
                var status=new Progress<string>(msg=>{
                    if(exportCancel!=scope || ct.IsCancellationRequested)return;
                    ClipHint.Text=msg;
                    committing=!msg.StartsWith("上传片段",StringComparison.Ordinal);
                    if(!committing)uploading="正在"+msg;
                    ClipMeter(committing?msg:uploading,committing?(double?)null:ClipProgress.Value);
                });
                var bytes=new Progress<double>(value=>{
                    if(exportCancel==scope && !ct.IsCancellationRequested && !committing)
                        ClipMeter(uploading,Math.Max(ClipProgress.Value,value));
                });
                var bv=await new BiliUploadOrchestrator{
                    ConfirmSimilar=reason=>Dispatcher.Invoke(()=>MessageBox.Show(reason+"\\n可能已投稿，仍要提交吗？",
                        "核对相似稿件",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
                }.PublishClipsAsync(files,cookie!,options,status,ct,()=>{
                    if(UserSessionStore.Load()?.Cookie!=cookie)throw new InvalidOperationException("登录账号已变化，已停止投稿。");
                    receipt.Pending=true;
                    Remember(receiptPath,receipt);
                },bytes);
                if(string.IsNullOrWhiteSpace(bv)) throw new InvalidDataException("提交结果未知，请核对创作中心");
                receipt.Bvid=bv;
                RememberCuts(receipt,true);
                receipt.Pending=false;
                try { Remember(receiptPath,receipt); }
                catch(Exception) { if(!ct.IsCancellationRequested) ClipHint.Text="已提交 "+bv+"，本地记录保存失败，请勿重复投稿"; return; }
                if(!ct.IsCancellationRequested) ClipHint.Text="投稿已提交  "+bv;
            }
            catch(Exception ex) { if (!ct.IsCancellationRequested) {
                if(publish && receipt.Pending){RetryPost.Visibility=Visibility.Visible;ClipHint.Text="投稿结果未知，请先到创作中心核对，避免重复投稿。"+ex.Message;}
                else {
                    var advice=ClipDelivery.Advice("处理失败 · "+ex.Message);
                    ClipHint.Text=(publish && files.Count>0?"已保留导出片段，重试时会核对并复用。\n":"")+ex.Message+"\n"+advice;
                }
            } }
            finally {
                if(!handedOff){CoverPlan.Clean(reviewFolder);Submitting.Remove(receiptPath);}
                if(exportCancel==scope){
                    exportCancel=null;
                    if(editSession!=null){
                        if(ct.IsCancellationRequested)ClipHint.Text=!publish&&files.Count>0?$"已取消后续操作，已保存 {files.Count} 段。":"已取消";
                        ResetExport();
                    }
                }
            }
        }
    }
}
