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
        internal static string Notice(string source)=>Notices.TryGetValue(source,out var s)?s:"正在等待完整歌舞段";
        internal static bool IsLyricTask(string ass)=>ass!=null && ass.EndsWith(".kiralyrics.ass",StringComparison.OrdinalIgnoreCase);
        internal bool NeedsLyrics=>Kind=="翻唱" || Kind=="唱跳";
        internal static bool IsDance(string path)=>path!=null && path.EndsWith(".kiradance.mp4",StringComparison.OrdinalIgnoreCase);
        internal static bool Performance(string path,string sub)=>IsDance(path)||IsLyricTask(sub);
        internal static async Task FinishRecording(string mp4)
        {
            if(!VideoCompressSettings.Current.AutoPerformances || Room(mp4)=="" || !File.Exists(mp4))return;
            var dir=Path.Combine(Path.GetDirectoryName(mp4),"歌舞切片",Path.GetFileNameWithoutExtension(mp4));
            string flv=Path.ChangeExtension(mp4,".flv");
            while(IsFollowing(flv) || IsFollowing(mp4))await Task.Delay(500).ConfigureAwait(false);
            var token=CancellationToken.None;
            var cuts=await Task.Run(()=>Scan(mp4,token)).ConfigureAwait(false);
            foreach(var c in cuts)
            {
                if(!VideoCompressSettings.Current.AutoPerformances)break;
                try
                {
                    if(c.Kind=="待确认" || c.Conflicting)continue;
                    Directory.CreateDirectory(dir);
                    bool done=Directory.EnumerateFiles(dir,"*.queued").Any(p=>{
                        var pair=Path.GetFileNameWithoutExtension(p).Split('-');
                        return pair.Length==2 && int.TryParse(pair[0],out int a) && int.TryParse(pair[1],out int b)
                            && Math.Min(c.End,b)-Math.Max(c.Start,a)>.75*(c.End-c.Start);
                    });
                    if(done)continue;
                    var stem=Path.Combine(dir,c.Start+"-"+c.End);
                    var raw=stem+".mp4";
                    if(!File.Exists(raw))c.Export(mp4,raw,token,true,true);
                    await c.Prepare(mp4,raw,stem,token).ConfigureAwait(false);
                }
                catch(Exception ex){Log.Warning(ex,"下播后歌舞分析失败 {Start}",c.Start);}
            }
        }
        internal static bool IsFollowing(string path)=>Following.ContainsKey(path);
        internal static void Watch(IRoom room)
        {
            string path=room.CurrentRecordFilePath;
            if(Environment.GetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS")=="1" || !VideoCompressSettings.Current.AutoPerformances || !room.Recording || string.IsNullOrEmpty(path) ||
                Room(path)=="" || !Following.TryAdd(path,0)) return;
            _=Task.Run(async ()=>{
                try
                {
                    var scan=new LiveScan();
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
                                if(cut.Kind=="待确认" || cut.Conflicting) {scan.Accept(cut);continue;}
                                if(!VideoCompressSettings.Current.AutoPerformances) break;
                                Directory.CreateDirectory(dir);
                                string stem=Path.Combine(dir,cut.Start+"-"+cut.End);
                                if(!File.Exists(stem+".queued") && !File.Exists(stem+".review.txt"))
                                {
                                    var raw=stem+".mp4";
                                    Notices[path]="提取片段 "+cut;
                                    if(!File.Exists(raw)) cut.Export(path,raw,ct,true,true);
                                    await cut.Prepare(path,raw,stem,ct);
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
                finally { Following.TryRemove(path,out _); Notices.TryRemove(path,out _); }
            });
        }

        internal bool CanEncode()=>Track.Trim().Length>0 && (Kind=="翻唱" || Kind=="翻跳" || Kind=="唱跳");
        async Task Prepare(string source,string raw,string stem,CancellationToken ct)
        {
            string room=Room(source);
            var config=VideoCompressSettings.Current;
            if(config.PerformancesOnline)
            {
                Notices[source]="正在识曲并对齐现场歌词";
                await RecognitionGate.WaitAsync(ct);
                try { await Enrich(source,Environment.GetEnvironmentVariable("AUDD_API_TOKEN")??"",ct,true); }
                finally { RecognitionGate.Release(); }
            }
            Notices[source]="本地分离人声并核对声纹和动作";
            await AnalyzeVoice(source,ct);
            if(Conflicting) Kind="待确认";
            if(config.PerformancesOnline && NeedsLyrics && Track!="" && !Conflicting)
            {
                Notices[source]="匹配歌词并按人声对时";
                await RecognitionGate.WaitAsync(ct);
                try {await Enrich(source,"",ct);}
                finally {RecognitionGate.Release();}
            }
            string ass=NeedsLyrics?Lyrics(source,ct):"";
            var meta=Metadata(source,Track,Kind);
            void Review(string reason)
            {
                File.WriteAllText(stem+".review.txt",meta.Title+"\r\n"+reason+"\r\n"+Recognition+"\r\n"+VoiceReport,Encoding.UTF8);
                Notices[source]=reason+"，已留在歌舞切片目录";
            }
            if(!CanEncode() || (NeedsLyrics && ass=="") || meta.Title.Length>80)
            { Review("需要核对曲名、歌词或表演类型"); return; }
            var duration=MediaProbe.Probe(raw)?.DurationSec??0;
            if(Math.Abs(duration-(End-Start))>2) {Review("片段时长异常");return;}
            if(!config.AutoPerformances) return;
            string subtitle=null;
            if(NeedsLyrics)
            {
                subtitle=stem+".kiralyrics.ass";
                File.WriteAllText(subtitle,ass,Encoding.UTF8);
            }
            else
            {
                var dance=stem+".kiradance.mp4";
                if(!File.Exists(dance))File.Move(raw,dance);
                raw=dance;
            }
            Directory.CreateDirectory(Jobs);
            var job=new PerformanceJob { Input=raw, Subtitle=subtitle, Track=Track, Kind=Kind,
                Source=source, Upload=!ReviewVoice && config.PublishPerformances && !Regex.IsMatch(source,"游戏|主线|看视频|一起看|谁是卧底|鉴赏|观影") && (Kind=="翻唱" || Kind=="翻跳" || Kind=="唱跳"), Created=File.GetLastWriteTimeUtc(raw).Ticks };
            if(ReviewVoice) Review("声纹或动作证据不足，压制后不自动投稿");
            var manifest=JobPath(raw);
            File.WriteAllText(manifest,JsonConvert.SerializeObject(job));
            var session=CompressSession.Instance;
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(()=>{
                session.AddForAutoCompress(raw,subtitle);
                session.Start(config);
            });
            File.WriteAllText(stem+".queued",meta.Title);
            Notices[source]="已进入压制队列 · "+meta.Title;
        }

        sealed class PerformanceJob
        {
            public string Input,Subtitle,Track,Kind,Source;
            public long Created;
            public bool Upload;
        }
        static string JobPath(string input)
        {
            using(var sha=System.Security.Cryptography.SHA256.Create())
                return Path.Combine(Jobs,BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(input).ToUpperInvariant())))+".json");
        }
        internal static void Encoded(string input,string subtitle,string output)
        {
            if(!Performance(input,subtitle))return;
            var manifest=JobPath(input);
            if(!File.Exists(manifest)) return;
            BiliUploadQueue.Instance.Enqueue("lyric-"+input,async ()=>{
                var job=JsonConvert.DeserializeObject<PerformanceJob>(File.ReadAllText(manifest));
                var config=VideoCompressSettings.Current;
                if(job==null || job.Input!=input || job.Subtitle!=subtitle || job.Created!=File.GetLastWriteTimeUtc(input).Ticks ||
                    (!IsDance(input) && (!File.Exists(subtitle) || !File.ReadLines(subtitle).Any(x=>x.StartsWith("Dialogue:")))) ||
                    !CompressRecoveryService.IsFullVideo(input,output)) return;
                var meta=Metadata(job.Source,job.Track,job.Kind);
                var stem=Path.Combine(Path.GetDirectoryName(input),Path.GetFileNameWithoutExtension(input));
                var receipt=stem+".submitted";
                if(File.Exists(receipt))return;
                var cover=MakeCover(output,Path.GetDirectoryName(input),Anchor(job.Source)+" · "+job.Kind,job.Track,Room(job.Source),true,CancellationToken.None);
                if(cover==null) return;
                meta.CoverPath=cover;
                if(!job.Upload || !config.AutoPerformances || !config.PublishPerformances) {File.Delete(manifest);return;}
                var bv=await PublishAsync(output,meta,new Progress<string>(msg=>Log.Information("歌切 {Message}",msg)),CancellationToken.None,()=>{
                    if(!config.PublishPerformances || !config.AutoPerformances) throw new OperationCanceledException();
                    using(var stream=new FileStream(receipt,FileMode.CreateNew))
                    using(var writer=new StreamWriter(stream))writer.Write("提交结果待核对");
                });
                if(!string.IsNullOrWhiteSpace(bv)) {File.WriteAllText(receipt,bv);File.Delete(manifest);}
            });
        }
    }
}
