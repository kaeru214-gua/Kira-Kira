#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CliWrap;
using CliWrap.Buffered;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        string? proxy;
        string? proxyIdentity;
        // Reuse only in this process. Never infer ownership from the source's filename.
        static readonly Dictionary<string,string> idleProxies=new Dictionary<string,string>();
        internal static void ForgetPreviews(){
            foreach(var item in idleProxies.Values)_=DiscardProxy(item);
            idleProxies.Clear();
        }
        static string? TakePreview(string identity){
            if(!idleProxies.TryGetValue(identity,out var path))return null;
            idleProxies.Remove(identity);
            return File.Exists(path)?path:null;
        }
        bool proxyEnabled;
        string PreviewInput=>proxyEnabled&&proxy!=null?proxy:source.Path;
        CancellationTokenSource? proxyJob;
        long lastPreviewTick;
        int slowTicks;
        bool proxySuggested;
        void WatchPreview(bool playing){
            var now=System.Diagnostics.Stopwatch.GetTimestamp();
            double elapsed=(now-lastPreviewTick)/(double)System.Diagnostics.Stopwatch.Frequency;
            lastPreviewTick=now;
            if(proxySuggested||!playing||!editingLocal||proxyEnabled||exporting||grip!=0||proxyJob!=null||frameH<=480||elapsed>3){
                slowTicks=0;return;
            }
            slowTicks=elapsed>.35?slowTicks+2:Math.Max(0,slowTicks-1);
            if(slowTicks<6)return;
            proxySuggested=true;
            ProxyButton.Content="建议轻量预览";
            ProxyButton.ToolTip="检测到预览刷新较慢。点此生成本地 480p 副本，导出仍使用原片。";
            if(string.IsNullOrEmpty(ClipHint.Text))ClipHint.Text="刷新较慢，可在专业模式开启轻量预览。";
        }
        void ResetProxy(){
            lastPreviewTick=0;slowTicks=0;proxySuggested=false;
            proxyJob?.Cancel();proxyJob=null;proxyEnabled=false;
            ProxyButton.Content="轻量预览";
            var old=proxy;proxy=null;
            if(old!=null&&proxyIdentity!=null&&!Dispatcher.HasShutdownStarted){
                if(idleProxies.TryGetValue(proxyIdentity,out var duplicate))_=DiscardProxy(duplicate);
                idleProxies[proxyIdentity]=old;
                while(idleProxies.Count>(LocalInference.Light?1:2)){
                    var oldest=idleProxies.First();idleProxies.Remove(oldest.Key);_=DiscardProxy(oldest.Value);
                }
            }else if(old!=null)_=DiscardProxy(old);
            proxyIdentity=null;
        }
        static async Task DiscardProxy(string file){
            for(int i=0;i<8;i++){
                try{File.Delete(file);return;}
                catch(IOException){}catch(UnauthorizedAccessException){}
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
        static async Task MakeProxy(string path,string temp,double duration,CancellationToken token){
            var result=await Cli.Wrap(VideoCompressService.FfmpegPath).WithArguments(new[]{
                "-nostdin","-hide_banner","-loglevel","error","-n","-threads",LocalInference.PreviewThreads.ToString(),"-i",path,
                "-map","0:v:0","-map","0:a:0?","-sn","-vf","scale=w='min(854,iw)':h='min(480,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
                "-c:v","libx264","-preset","ultrafast","-threads",LocalInference.PreviewThreads.ToString(),"-crf","26","-g","30","-c:a","aac","-b:a","96k",temp
            }).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if(result.ExitCode!=0||Math.Abs((MediaProbe.Probe(temp)?.DurationSec??0)-duration)>.5)
                throw new InvalidDataException("轻量副本不可用，继续使用原视频。");
        }
        async void ToggleProxy(object sender,RoutedEventArgs e){
            if(proxyJob!=null){proxyJob.Cancel();return;}
            if(!editingLocal||editSession==null||exporting||source.Duration<=0||projectBusy)return;
            var session=editSession;
            var req=revision;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            string? temp=null;
            try{
                if(proxy==null){
                    proxyIdentity=RecognitionCache.Version(source.Path);
                    proxy=TakePreview(proxyIdentity);
                }
                if(proxy==null){
                    proxyJob=job;ProxyButton.Content="取消生成";
                    ClipHint.Text="正在制作本次剪辑的低清副本，期间可继续剪辑。";
                    temp=Path.Combine(Path.GetTempPath(),"kirakira-proxy-"+Guid.NewGuid().ToString("N")+".mp4");
                    string path=source.Path;double duration=source.Duration;
                    await Task.Run(()=>MakeProxy(path,temp,duration,job.Token),job.Token);
                    if(req!=revision||job.IsCancellationRequested||proxyIdentity!=RecognitionCache.Version(path))return;
                    proxy=temp;temp=null;
                    if(exporting||grip!=0||laneItem!=null){ClipHint.Text="副本已就绪，点击「轻量预览」切换。";return;}
                }
                proxyEnabled=!proxyEnabled;
                var paused=previewPlayer?.IsPlaying!=true;
                await LoadSource();
                if(editSession!=session||job.IsCancellationRequested)return;
                if(paused)previewPlayer?.SetPause(true);
                if(previewPlayer!=null)ClipHint.Text=proxyEnabled?"轻量预览中，导出使用原视频。":"已切回原视频。";
            }catch(Exception ex){
                if(req==revision)ClipHint.Text=job.IsCancellationRequested?"已取消生成副本。":ex.Message;
            }finally{
                if(temp!=null)_=DiscardProxy(temp);
                if(proxyJob==job)proxyJob=null;
                if(editSession==session&&proxyJob==null)ProxyButton.Content=proxyEnabled?"切回原片":"轻量预览";
            }
        }


        void QueueRender(string folder,string title,string id,(double Start,double End)[] cuts,bool join,bool fade,bool withDm){
            var capture=source;
            if(Submitting.Contains(id))throw new InvalidOperationException("相同选段正在处理。");
            var layers=OutputLayers();
            bool exact=ExactFrames.IsChecked==true;
            var live=withDm&&ComposedChat?DvrRows():null;
            string? comments=withDm&&live==null?commentFile:null;
            if(source.Dvr){
                capture=_playbackServer!.EditorSource();
                if(!capture.Dvr)throw new InvalidOperationException("直播来源已变化，请更新范围。");
            }
            Submitting.Add(id);
            ClipHint.Text="已加入后台导出，继续剪下一段即可。进度见工具箱的任务中心。";
            _=RenderBehind(capture,folder,title,id,cuts,join,fade,exact,layers,live,comments);
        }
        async Task RenderBehind((string Path,double Duration,bool Dvr) input,string folder,string title,string id,
            (double Start,double End)[] cuts,bool join,bool fade,bool exact,ClipLayer[] layers,IEnumerable<string>? live,string? comments){
            bool inspect=auditOutput;var completed=new System.Collections.Generic.List<string>();
            var board=new TaskBoard("导出",title,id);
            var owner=editSession;
            board.Report("等待导出");
            try{
                var cutRecord=new ClipReceipt();
                if(!input.Dvr)TrackRanges(cutRecord,input.Path,cuts);
                // Freeze generated ASS files before the editor can remove the session directory.
                var rows=comments==null?live:await Task.Run(()=>File.ReadAllLines(comments));
                using var cancel=new CancellationTokenSource();
                board.OnStop(()=>board.CancelRender(cancel));
                await board.EnterRender();
                try{
                    var result=await Task.Run(async ()=>{
                        ClipDelivery.SpaceWarning(folder,cuts.Sum(c=>c.End-c.Start),join,layers.Any(l=>l.Vertical));
                        var token=cancel.Token;
                        token.ThrowIfCancellationRequested();
                        if(join){
                            board.Report("正在拼接");
                            return await TimelineClip.ExportSequence(input.Path,folder,title,cuts,rows,token,
                                new ClipReport<double>(d=>board.Report(100*d)),layers,fade).ConfigureAwait(false);
                        }
                        string last="";
                        for(int i=0;i<cuts.Length;i++){
                            cancel.Token.ThrowIfCancellationRequested();
                            int index=i;
                            board.Report($"正在导出 {i+1}/{cuts.Length}");
                            last=await TimelineClip.ExportLayers(input.Path,folder,title,cuts[i].Start,cuts[i].End,rows,token,
                                new ClipReport<double>(d=>board.Report(100*(index+d)/cuts.Length)),exact,layers).ConfigureAwait(false);
                            completed.Add(last);
                        }
                        return last;
                    });
                    RememberCuts(cutRecord,false);
                    board.Output=result;
                    if(join)completed.Add(result);
                    string note=inspect?await MediaAudit.CheckOutputs(completed,cancel.Token,
                        (n,total)=>board.Report($"抽查成片 {n}/{total}")):"";
                    board.End("完成"+note+" · "+result);
                    if(owner==editSession&&!exporting&&input.Path==source.Path){ExportLink(result);ClipHint.Text="后台导出完成"+note+" · "+result;}
                }finally{board.OnStop(null);board.LeaveRender();}
            }catch(OperationCanceledException){
                board.End("已取消");
                if(owner==editSession&&!exporting)ClipHint.Text="后台导出已取消";
            }catch(Exception ex){
                board.End("失败 · "+ex.Message);
                if(owner==editSession&&!exporting)ClipHint.Text="后台导出失败 · "+ex.Message;
            }finally{
                Submitting.Remove(id);
                if(input.Dvr)RemoveSnapshot(input);
            }
        }
    }
}
