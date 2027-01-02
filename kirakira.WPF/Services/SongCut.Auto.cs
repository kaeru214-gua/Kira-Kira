using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using kirakira.Core;
using Newtonsoft.Json;
using Serilog;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static readonly ConcurrentDictionary<string,byte> Following=new ConcurrentDictionary<string,byte>(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim RecognitionGate=new SemaphoreSlim(1);
        static readonly string Jobs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            kirakiraVersion.ProfileName,"PerformanceJobs");
        static readonly ConcurrentDictionary<string,string> Notices=new ConcurrentDictionary<string,string>();
        internal static string Notice(string source)=>"持续检测中 · "+(Notices.TryGetValue(source,out var s)?s:"等待完整歌舞段");
        internal static bool IsLyricTask(string ass)=>ass!=null && ass.EndsWith(".kiralyrics.ass",StringComparison.OrdinalIgnoreCase);
        internal bool MatchLyrics=>Kind!="翻跳" && Kind!="舞蹈";
        // Existing captions control rendering only. Identification and alignment are audio-only.
        internal bool NeedsLyrics=>!SourceLyrics && MatchLyrics;
        internal static bool IsDance(string path)=>path!=null && path.EndsWith(".kiradance.mp4",StringComparison.OrdinalIgnoreCase);
        internal static bool IsCaptioned(string path)=>path!=null && path.EndsWith(".kiracaption.mp4",StringComparison.OrdinalIgnoreCase);
        internal static bool Performance(string path,string sub)=>IsDance(path)||IsCaptioned(path)||IsLyricTask(sub);
        internal static async Task FinishRecording(string mp4){
            await BatchGate.WaitAsync().ConfigureAwait(false);
            try{await AnalyzeRecording(mp4).ConfigureAwait(false);}
            finally{BatchGate.Release();NotifyReviews();}
        }
        static async Task AnalyzeRecording(string mp4)
        {
            if(!VideoCompressSettings.Current.AutoPerformances || Room(mp4)=="" || !File.Exists(mp4))return;
            var dir=Path.Combine(Path.GetDirectoryName(mp4),"歌舞切片",Path.GetFileNameWithoutExtension(mp4));
            string flv=Path.ChangeExtension(mp4,".flv");
            while(IsFollowing(flv) || IsFollowing(mp4))await Task.Delay(500).ConfigureAwait(false);
            var token=CancellationToken.None;
            RestoreCards(mp4,dir);
            var cuts=await Task.Run(()=>Scan(mp4,token)).ConfigureAwait(false);
            foreach(var c in cuts)
            {
                if(!VideoCompressSettings.Current.AutoPerformances)break;
                try
                {
                    Directory.CreateDirectory(dir);
                    bool done=Directory.EnumerateFiles(dir,"*.queued").Concat(Directory.EnumerateFiles(dir,"*.review.txt")).Concat(Directory.EnumerateFiles(dir,"*.ignored")).Any(p=>{
                        if(p.EndsWith(".review.txt"))p=Path.ChangeExtension(p,null);
                        var pair=Path.GetFileNameWithoutExtension(p).Split('-');
                        return pair.Length==2 && int.TryParse(pair[0],out int a) && int.TryParse(pair[1],out int b)
                            && Math.Min(c.End,b)-Math.Max(c.Start,a)>.75*(c.End-c.Start);
                    });
                    if(done || c.IsOutro(mp4,token))continue;
                    var stem=Path.Combine(dir,c.Start+"-"+c.End);
                    if(File.Exists(stem+".review.txt") || File.Exists(stem+".ignored") || Board.ContainsKey(stem))continue;
                    var raw=stem+".mp4";
                    if(!c.Register(mp4,stem))continue;
                    if(!File.Exists(raw))c.Export(mp4,raw,token,true,true);
                    await c.Prepare(mp4,raw,stem,token).ConfigureAwait(false);
                }
                catch(Exception ex){c.Mark("分析失败 · "+ex.Message,File.Exists(c.Saved));Log.Warning(ex,"下播后歌舞分析失败 {Start}",c.Start);}
            }
        }
        internal static bool IsFollowing(string path)=>Following.ContainsKey(path);
        internal static void Watch(IRoom room)
        {
            string path=room.CurrentRecordFilePath;
            if(Environment.GetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS")=="1" || !VideoCompressSettings.Current.AutoPerformances || !room.Recording || string.IsNullOrEmpty(path) ||
                Room(path)=="" || !Following.TryAdd(path,0)) return;
            _=Task.Run(async ()=>{
                var scan=new LiveScan();
                try
                {
                    var ct=CancellationToken.None;
                    string dir=Path.Combine(Path.GetDirectoryName(path),"歌舞切片",Path.GetFileNameWithoutExtension(path));
                    while(VideoCompressSettings.Current.AutoPerformances)
                    {
                        bool final=!room.Recording || room.CurrentRecordFilePath!=path;
                        try
                        {
                            if(!File.Exists(path) && final) break;
                            var ready=scan.Poll(path,final && !room.Streaming,ct);
                            foreach(var cut in ready)
                            {
                                if(!VideoCompressSettings.Current.AutoPerformances) break;
                                if(cut.IsOutro(path,ct)){scan.Accept(cut);continue;}
                                Directory.CreateDirectory(dir);
                                string stem=Path.Combine(dir,cut.Start+"-"+cut.End);
                                if(!File.Exists(stem+".ignored") && !Board.ContainsKey(stem) && !File.Exists(stem+".queued") && !File.Exists(stem+".review.txt"))
                                {
                                    if(!cut.Register(path,stem)){scan.Accept(cut);continue;}
                                    var raw=stem+".mp4";
                                    Notices[path]="提取片段 "+cut;
                                    try{
                                        if(!File.Exists(raw)) cut.Export(path,raw,ct,true,true);
                                        scan.QueueAnalysis(cut,path,raw,stem,ct);
                                    }catch(Exception ex){
                                        cut.Mark("提取失败 · "+ex.Message,File.Exists(raw));
                                        Log.Warning(ex,"歌舞切片提取失败，继续检测 {Path}",stem);
                                    }
                                }
                                scan.Accept(cut);
                            }
                        }
                        catch(Exception ex)
                        {
                            Log.Warning(ex,"歌舞切片处理异常 {Path}",path);
                            Notices[path]="等待读取录制文件，稍后重试";
                        }
                        if(final) break;
                        await Task.Delay(12000);
                    }
                }
                finally {
                    try { await scan.PendingWork.ConfigureAwait(false); }
                    finally { Following.TryRemove(path,out _); Notices.TryRemove(path,out _); }
                }
            });
        }

        internal bool CanEncode()=>Track.Trim().Length>0 && (Kind=="翻唱" || Kind=="翻跳" || Kind=="唱跳");
        // Low-resolution luma fingerprint of Bella's illustrated ending card.
        // Small particles or scrolling end credits must not turn it into a live performance.
        static readonly byte[] BellaOutro=Convert.FromBase64String(
            "gX+Hj4N7gp3HzMvM2ubp236Xpah7ZIapxsvKzMDH39iMp6GvVoGOn8fKw9a2xdnXhaRxU2J3rcHN0MHbyNbd4W9STGaLg1XE3+XR45y38PKHZYZ9cbW21ubqx+vM3OviipOPVEJ+psft69Tr7evh24Wrhj03SGKe4+jj7fDr6dp/imtIL1Fdndvs6+jn4M7h");
        bool IsOutro(string file,CancellationToken ct){
            if(Room(file)!="22632424" || End-Start<30)return false;
            try{
                foreach(int percent in new[]{50,20,80}){
                    int t=Start+(End-Start)*percent/100;
                    using(var buffer=new MemoryStream()){
                        Run(Path.GetDirectoryName(file),$"-ss {t} -i \"{file}\" -frames:v 1 -an -vf scale=16:9:flags=area,format=gray -f rawvideo -",s=>s.CopyTo(buffer),ct);
                        var image=buffer.ToArray();
                        if(image.Length!=BellaOutro.Length || image.Zip(BellaOutro,(a,b)=>Math.Abs(a-b)).Average()>16)return false;
                    }
                }
                return true;
            }catch(Exception e) when(!ct.IsCancellationRequested){Log.Debug(e,"Outro frame check failed");return false;}
        }

        async Task Prepare(string source,string raw,string stem,CancellationToken ct,bool manual=false,bool online=false,string key="",long autoOwner=0)
        {
            string room=Room(source);
            var config=VideoCompressSettings.Current;
            Saved=raw;
            MakePoster(raw,ct);
            Mark("正在识曲");
            bool lookup=manual?online:config.PerformancesOnline;
            if(lookup)
            {
                Notices[source]="正在识曲并对齐现场歌词";
                await RecognitionGate.WaitAsync(ct);
                try {
                    var candidate=Track;
                    // A title inferred from chat is a hint, not an explicit choice by the user.
                    var artist=Artist;
                    Track="";Artist="";
                    await Enrich(source,manual?key:Environment.GetEnvironmentVariable("AUDD_API_TOKEN")??"",ct,true);
                    if(Track==""){Track=candidate;Artist=artist;}
                    else if(candidate!=""&&!SameTitle(candidate,Track)){Conflicting=true;Recognition+=" · 曲名线索冲突";}
                }
                finally { RecognitionGate.Release(); }
            }
            Notices[source]="本地分离人声并核对声纹和动作";
            Mark("正在核对声纹与动作");
            await AnalyzeVoice(source,ct);
            if(Conflicting) Kind="待确认";
            if(MatchLyrics && !SourceLyrics){
                Mark("检查是否需要避免重复叠字");
                SourceLyrics=await HasScreenLyrics(source,ct);
            }
            if(lookup && MatchLyrics && Track!="")
            {
                Mark("正在准备歌词与字幕");
                Notices[source]="匹配歌词并按人声对时";
                await RecognitionGate.WaitAsync(ct);
                try {
                    string previous=Conflicting?Recognition:"";
                    await Enrich(source,"",ct);
                    if(previous!="")Recognition=previous+" · "+Recognition;
                }
                finally {RecognitionGate.Release();}
            }
            if(Rows.Count==0)MatchCast(source,null,new System.Collections.Generic.List<(int,int,string)>(),ct);
            if(SourceLyrics)Recognition+=" · 保留原画，不重复叠字";
            string ass=MatchLyrics?ReviewLyrics(source,ct):"";
            var meta=Metadata(source,Track,Kind,Cast);
            void Review(string reason)
            {
                File.WriteAllText(stem+".review.txt",meta.Title+"\r\n"+reason+"\r\n"+Recognition+"\r\n"+VoiceReport,Encoding.UTF8);
                Mark(reason,true);PersistCard();
                Notices[source]=reason+"，已留在歌舞切片目录";
            }
            if(!File.Exists(raw)){
                if(!File.Exists(source))throw new IOException("原片和已提取的歌舞片段都已移动，请重新选择录播。");
                Directory.CreateDirectory(Path.GetDirectoryName(stem));
                Export(source,raw,ct,true,true);
                // Do not submit automatically if the clip changed during analysis.
                ReviewVoice=true;
                Recognition+=" · 片段已重新提取，请核对";
            }
            SaveReview(source,stem,ass,ct);
            if(supportedLines>0)Recognition+=" · 复听 "+string.Join(", ",assistedAt.Select(t=>TimeSpan.FromMilliseconds(t*10).ToString(@"mm\:ss")));
            if(IsFollowing(source) && !manual && RecordingGroupTagService.Load(Path.GetDirectoryName(source))==null && Multi(source)){Review("等待下播后核对多人标签");return;}
            if(localLevelCandidate){Review("补检片段可能是清唱、返场或说话，请核对");return;}
            if(ReviewVoice || Conflicting || Kind=="待确认" || Kind=="演唱"){Review("表演类型待核对");return;}
            if(CastIssue!=""){Review(CastIssue);return;}
            if(string.IsNullOrWhiteSpace(Cast)){Review("待核对表演者");return;}
            if(!ConfirmedTrack){Review("曲名缺少多路确认");return;}
            if(singleSignature){ Review("仅单点识曲命中，需要确认曲名");return; }
            if(NeedsLyrics && (VocalReviewRequired || Rows.Count<2)){
                Review("歌词未全部通过人声核对，暂停自动投稿");return;
            }
            if(!CanEncode() || (NeedsLyrics && ass=="") || string.IsNullOrWhiteSpace(meta.Title) || meta.Title!.Length>80)
            { Review("需要核对曲名、歌词或表演类型"); return; }
            var duration=MediaProbe.Probe(raw)?.DurationSec??0;
            if(Math.Abs(duration-(End-Start))>2) {Review("片段时长异常");return;}
            // Manual imports require an explicit grant for this batch and the same signed-in account.
            if((manual && (!online || !config.PublishPerformances || !SameOwner(autoOwner) || room=="")) ||
                !config.AutoPerformances || Regex.IsMatch(source,"游戏|主线|看视频|一起看|谁是卧底|鉴赏|观影") || (config.PublishPerformances && (UserSessionStore.Load()?.Uid??0)<=0)){
                Review("已识别，等待确认");return;
            }
            await QueueClip(source,raw,stem,ass,false,config.PublishPerformances,autoOwner);
        }
        async Task QueueClip(string source,string raw,string stem,string ass,bool manual,bool upload,long autoOwner=0)
        {
            var config=VideoCompressSettings.Current;
            var meta=Metadata(source,Track,Kind,Cast);
            string subtitle=null;
            if(NeedsLyrics)
            {
                var problem=CheckCaptionTimes(ass,End-Start);
                if(problem.Length!=0)throw new InvalidDataException(problem);
                subtitle=stem+".kiralyrics.ass";
                File.WriteAllText(subtitle,ass,Encoding.UTF8);
            }
            else
            {
                var dance=stem+(SourceLyrics&&Kind!="翻跳"?".kiracaption.mp4":".kiradance.mp4");
                if(raw!=dance)File.Move(raw,dance);
                raw=dance;
            }
            Directory.CreateDirectory(Jobs);
            var job=new PerformanceJob { Cast=Cast, Direct=IsCaptioned(raw), Meta=meta, Input=raw, Subtitle=subtitle, Track=Track, Kind=Kind,
                Source=source, OwnerUid=autoOwner>0?autoOwner:(UserSessionStore.Load()?.Uid??0), Manual=manual, Upload=upload, Created=File.GetLastWriteTimeUtc(raw).Ticks };
            Saved=raw;PreparedAss=subtitle;CaptionLayer=null;
            Mark(upload?"排队压制 · 完成后投稿":"排队压制");
            var manifest=JobPath(raw);
            kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(manifest,JsonConvert.SerializeObject(job));
            if(job.Direct){
                File.WriteAllText(stem+".queued",meta.Title);
                Mark(upload?"保留原字幕 · 等待投稿":"已切出 · 保留原字幕");
                Encoded(raw,null,raw);
                return;
            }
            var session=CompressSession.Instance;
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(()=>{
                session.AddForAutoCompress(raw,subtitle,!manual);
                session.Start(config);
            });
            File.WriteAllText(stem+".queued",meta.Title);
            Notices[source]="已进入压制队列 · "+meta.Title;
        }

        sealed class PerformanceJob
        {
            public string Input,Subtitle,Track,Kind,Source,Cast;
            public bool Direct;
            public UploadOverrides Meta;
            public long Created, OwnerUid;
            public bool Upload,Manual;
        }
        static string JobPath(string input)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return Path.Combine(Jobs,BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(input).ToUpperInvariant())))+".json");
        }
        internal static void RestoreJobs(CompressSession session)
        {
            if(!VideoCompressSettings.Current.AutoPerformances || !Directory.Exists(Jobs))return;
            string[] paths;
            try { paths=Directory.GetFiles(Jobs,"*.json"); }
            catch(Exception ex){Log.Warning(ex,"读取歌切队列失败");return;}
            foreach(var path in paths)
            {
                try
                {
                    var job=JsonConvert.DeserializeObject<PerformanceJob>(File.ReadAllText(path));
                    if(job==null || !File.Exists(job.Input) ||
                       !string.Equals(path,JobPath(job.Input),StringComparison.OrdinalIgnoreCase) ||
                       !Performance(job.Input,job.Subtitle) || job.Created!=File.GetLastWriteTimeUtc(job.Input).Ticks ||
                       (!IsDance(job.Input) && !IsCaptioned(job.Input) && !File.Exists(job.Subtitle)))continue;
                    if(!CanResumeSubmission(Path.ChangeExtension(job.Input,".submitted")))continue;
                    if(job.Direct && IsCaptioned(job.Input))Encoded(job.Input,null,job.Input);
                    else session.AddForAutoCompress(job.Input,job.Subtitle,!job.Manual);
                }
                catch(Exception ex){Log.Warning(ex,"恢复歌切任务失败 {Path}",path);}
            }
        }

        static bool CanResumeSubmission(string receipt)
        {
            if(!File.Exists(receipt))return true;
            if(!File.ReadAllText(receipt).Trim().StartsWith("BV",StringComparison.OrdinalIgnoreCase))
                RequestReview(receipt,"上次投稿结果未知，请先在创作中心核对，确认未发布后才可移除 .submitted 标记重试。");
            return false;
        }

        static void RequestReview(string receipt,string reason)
        {
            Log.Warning("{Reason} {Receipt}",reason,receipt);
            var note=receipt+".review.txt";
            if(!File.Exists(note))File.WriteAllText(note,reason,Encoding.UTF8);
        }

        static void ReleaseRejected(string receipt)
        {
            if(File.Exists(receipt) && File.ReadAllText(receipt)=="提交结果待核对")
                File.Delete(receipt);
        }

        static bool SameOwner(long owner) => owner>0 && UserSessionStore.Load()?.Uid==owner;

        internal static void Encoded(string input,string subtitle,string output)
        {
            if(!Performance(input,subtitle))return;
            var manifest=JobPath(input);
            if(!File.Exists(manifest)) return;
            bool manual;
            try{var queued=JsonConvert.DeserializeObject<PerformanceJob>(File.ReadAllText(manifest));
                manual=queued!=null&&queued.Input==input&&(queued.Manual||!queued.Upload);}
            catch(Exception ex){Serilog.Log.Warning(ex,"歌舞任务清单读取失败");return;}
            BiliUploadQueue.Instance.Enqueue("lyric-"+input,null,async ()=>{
                var job=JsonConvert.DeserializeObject<PerformanceJob>(File.ReadAllText(manifest));
                var config=VideoCompressSettings.Current;
                if(job==null || job.Input!=input || job.Subtitle!=subtitle || job.Created!=File.GetLastWriteTimeUtc(input).Ticks ||
                    (!IsDance(input) && !IsCaptioned(input) && (!File.Exists(subtitle) || !File.ReadLines(subtitle).Any(x=>x.StartsWith("Dialogue:")))) ||
                    !CompressRecoveryService.IsFullVideo(input,output)) return;
                var meta=job.Meta??Metadata(job.Source,job.Track,job.Kind,job.Cast);
                var stem=Path.Combine(Path.GetDirectoryName(input),Path.GetFileNameWithoutExtension(input));
                var receipt=stem+".submitted";
                if(!CanResumeSubmission(receipt))return;
                if(job.Upload && !SameOwner(job.OwnerUid)){
                    RequestReview(receipt,"无法确认原投稿账号，已暂停自动投稿。请核对账号及稿件。");
                    return;
                }
                var performer=string.IsNullOrWhiteSpace(job.Cast)?Anchor(job.Source):job.Cast;
                var plan=CoverPlan.Load(CoverScope.Song);
                var context=CoverMatch.Song(job.Source,job.Track,performer);
                plan.Bind(context);
                string cover;
                if(plan.Mode==0)
                    cover=MakeCover(output,Path.GetDirectoryName(input),performer+" · "+job.Kind,job.Track,Room(job.Source),true,CancellationToken.None);
                else{
                    string scratch=CoverPlan.Scratch();
                    string jpg=Path.Combine(Path.GetDirectoryName(input),Guid.NewGuid().ToString("N")+".jpg");
                    try{
                        var temp=plan.Make(output,scratch,job.Track,performer,File.GetCreationTime(job.Source).ToString("yyyy.MM.dd"),Room(job.Source),CancellationToken.None);
                        File.Copy(temp,jpg);
                        cover=Core.FolderCover.PublishClip(jpg);
                    }finally{CoverPlan.Clean(scratch);if(File.Exists(jpg))File.Delete(jpg);}
                }
                if(cover==null){RequestReview(receipt,"封面生成失败，请检查切片。");return;}
                meta.CoverPath=cover;
                var card=CardFor(input);
                if(card!=null){card.Rendered=output;card.Mark(job.Upload?"压制完成 · 等待投稿":"压制完成");}
                if(!job.Upload){File.Delete(manifest);return;}
                if(!job.Manual && (!config.AutoPerformances || !config.PublishPerformances)){card?.Mark("已压制 · 自动投稿已关闭");return;}
                bool reserved=false;
                var reviewDir=CoverPlan.Scratch();
                try
                {
                    card?.Mark("等待封面确认");
                    try{
                        meta.CoverPath=await CoverReview.Choose(performer+" · "+job.Track,cover,reviewDir,
                            job.Manual?0:Math.Max(30,Math.Min(180,plan.WaitSeconds)),CancellationToken.None);
                    }catch(OperationCanceledException){card?.Mark("已取消本次投稿");File.Delete(manifest);return;}
                    if(!SameOwner(job.OwnerUid)||(!job.Manual&&(!VideoCompressSettings.Current.PublishPerformances||!VideoCompressSettings.Current.AutoPerformances))){
                        card?.Mark("账号或自动投稿设置已变化，已暂停");return;
                    }
                    var stage=new ClipReport<string>(msg=>{
                        Log.Information("歌切 {Message}",msg);
                        if(!msg.StartsWith("上传片段",StringComparison.Ordinal))card?.ShowTransfer(msg);
                    });
                    var bytes=new ClipReport<double>(pct=>card?.ShowTransfer("正在上传",pct));
                    card?.ShowTransfer("正在上传",0);
                    var bv=await PublishAsync(output,meta,stage,CancellationToken.None,()=>{
                        if(!SameOwner(job.OwnerUid) || (!job.Manual && (!VideoCompressSettings.Current.PublishPerformances || !VideoCompressSettings.Current.AutoPerformances))) throw new OperationCanceledException();
                        using(var stream=new FileStream(receipt,FileMode.CreateNew))
                        using(var writer=new StreamWriter(stream))writer.Write("提交结果待核对");
                        reserved=true;
                    },bytes);
                    if(!string.IsNullOrWhiteSpace(bv)) {File.WriteAllText(receipt,bv);File.Delete(manifest);if(card!=null){card.Submitted=true;card.Mark("已投稿 · "+bv);}}
                    else {card?.Mark("投稿结果待核对");RequestReview(receipt,"投稿响应缺少 BV 号，请核对创作中心。");}
                }
                catch(ArchiveRejectedException)
                {
                    // Only a definite rejection may release our own reservation.
                    card?.Mark("投稿未通过，请检查投稿信息");
                    if(reserved)ReleaseRejected(receipt);
                    throw;
                }
                catch
                {
                    card?.Mark(reserved?"投稿结果待核对":"上传未完成，请检查任务");
                    if(reserved)CanResumeSubmission(receipt);
                    throw;
                }
                finally { CoverPlan.Clean(reviewDir);card?.ShowTransfer(); }
            },manual);
        }
    }
}
