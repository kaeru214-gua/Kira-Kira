using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;
using System.Linq;

namespace kirakira.WPF.Services
{
    internal static class MediaAudit
    {
        internal static async Task<string> CheckOutputs(IList<string> files,CancellationToken ct,Action<int,int> report)
        {
            int count=0;
            string first="";
            for(int i=0;i<files.Count;i++){
                ct.ThrowIfCancellationRequested();report(i+1,files.Count);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                string result;
                try{result=await Task.Run(()=>Sample(files[i],timeout.Token),timeout.Token);}
                catch(Exception)when(!ct.IsCancellationRequested){result="抽查未完成，请在任务中心检查录播"; }
                ct.ThrowIfCancellationRequested();
                if(result.StartsWith("抽查未发现异常"))continue;
                if(++count==1)first="第 "+(i+1)+" 段 "+result;
            }
            return count==0?" · 抽查未发现异常":$" · {count} 段待复核，{first}";
        }
        internal static async Task RecordQuality(string file,CancellationToken token){
            if(!System.IO.File.Exists(file))return;
            try{
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(75));
                var text=await MediaCommand.Background(()=>Sample(file,timeout.Token),timeout.Token).ConfigureAwait(false);
                UploadHistoryStore.Record(file,x=>x.Quality=text);
            }catch(OperationCanceledException)when(!token.IsCancellationRequested){
                UploadHistoryStore.Record(file,x=>x.Quality="抽查超时，请在任务中心检查录播");
            }catch(Exception ex)when(!token.IsCancellationRequested){
                Serilog.Log.Warning(ex,"录播抽查未完成 {File}",file);
                UploadHistoryStore.Record(file,x=>x.Quality="抽查失败，请在任务中心检查录播");
            }
        }
        // Sample timestamps AFTER the quality filters, so black/freeze/silence still see every frame.
        const string VideoClock=@",select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.5)',showinfo=checksum=0";
        const string AudioClock=@",aselect='isnan(prev_selected_t)+gte(t-prev_selected_t,0.5)',ashowinfo";
        sealed class Clocks {
            static readonly Regex SampleTime=new Regex(@"Parsed_(a?showinfo)_.*?pts_time:\s*(-?[\d.]+)");
            double? a0,v0,a1,v1;
            public void Feed(string line){
                if(!line.Contains("pts_time:"))return;
                var m=SampleTime.Match(line);
                if(!m.Success||!double.TryParse(m.Groups[2].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var stamp))return;
                if(m.Groups[1].Value=="ashowinfo"){a0??=stamp;a1=stamp;}
                else{v0??=stamp;v1=stamp;}
            }
            public bool Mismatch=>!a0.HasValue||!v0.HasValue||Math.Abs(a0.Value-v0.Value)>1.5||Math.Abs(a1.GetValueOrDefault()-v1.GetValueOrDefault())>1.5;
        }
        internal static async Task<string> Sample(string file,CancellationToken token){
            var info=MediaProbe.Probe(file);
            if(info==null||info.Width<=0||info.DurationSec<=0)return "无法读取视频轨或时长，请检查文件是否损坏。";
            var messages=new System.Collections.Generic.List<string>();
            bool audio=!string.IsNullOrEmpty(info.AudioCodec);
            if(!audio)messages.Add("缺少音轨");
            foreach(double at in new[]{0,Math.Max(0,info.DurationSec/2-4),Math.Max(0,info.DurationSec-8)}.Distinct()){
                token.ThrowIfCancellationRequested();
                var args=new System.Collections.Generic.List<string>{"-nostdin","-hide_banner","-nostats","-progress","pipe:1","-v","info","-xerror","-threads","2","-ss",ClipLayer.N(at),"-i",file,"-t","8","-vf","scale=256:-2,blackdetect=d=2:pix_th=0.1,freezedetect=n=-55dB:d=5"+VideoClock};
                if(audio)args.AddRange(new[]{"-af","silencedetect=noise=-55dB:d=3"+AudioClock});
                args.AddRange(new[]{"-f","null","-"});
                var result=await MediaCommand.Create(args).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(token).ConfigureAwait(false);
                string label=TimeSpan.FromSeconds(at).ToString(@"hh\:mm\:ss")+" 附近";
                if(result.ExitCode!=0||result.StandardError.Contains("Output file is empty"))messages.Add(label+"解码异常");
                else{
                    var progress=System.Text.RegularExpressions.Regex.Matches(result.StandardOutput,@"(?m)^out_time_us=(\d+)");
                    double expected=Math.Min(8,info.DurationSec-at);
                    if(progress.Count>0&&long.TryParse(progress[progress.Count-1].Groups[1].Value,out var us)&&
                       expected>2&&us/1000000d<expected-1.25)messages.Add(label+$"解码提前结束，抽查段短约 {expected-us/1000000d:0.0} 秒");
                }
                if(audio&&info.DurationSec-at>2&&result.ExitCode==0){
                    var clock=new Clocks();
                    foreach(var line in result.StandardError.Split('\n'))clock.Feed(line);
                    if(clock.Mismatch)messages.Add(label+"音视频起止时间不一致或缺帧");
                }
                if(result.StandardError.Contains("freeze_start:"))messages.Add(label+"画面静止");
                if(result.StandardError.Contains("black_start:"))messages.Add(label+"黑屏");
                if(result.StandardError.Contains("silence_start:"))messages.Add(label+"无声");
            }
            return (messages.Count==0?"抽查未发现异常":string.Join(" · ",messages))+"。仅抽查首、中、尾各最多 8 秒。";
        }
        internal static Task<string> Full(string file,CancellationToken ct,IProgress<string> progress)
            => MediaCommand.Background(()=>Scan(file,ct,progress),ct);
        static async Task<string> Scan(string file,CancellationToken ct,IProgress<string> progress)
        {
            ct.ThrowIfCancellationRequested();
            var meta=MediaProbe.Probe(file);
            if(meta==null||meta.Width<=0||!(meta.DurationSec>0))return "无法读取视频轨或时长，请检查原文件。";
            var messages=new List<string>();
            var args=new List<string>{"-nostdin","-hide_banner","-nostats","-progress","pipe:1","-v","info",
                "-xerror","-threads","1","-filter_threads","1","-i",file,"-map","0:v:0","-map","0:a:0?",
                "-vf","scale=256:-2,blackdetect=d=2:pix_th=0.1,freezedetect=n=-55dB:d=8"+VideoClock};
            if(string.IsNullOrEmpty(meta.AudioCodec))messages.Add("缺少音轨");
            else args.AddRange(new[]{"-af","silencedetect=noise=-55dB:d=3"+AudioClock});
            args.AddRange(new[]{"-f","null","-"});
            int count=0,last=-1;
            var clocks=new Clocks();
            double decoded=0;
            var marker=new Regex(@"(black_start|silence_start|freeze_start):\s*([0-9.]+)");
            var result=await MediaCommand.Create(args)
                .WithValidation(CommandResultValidation.None)
                .WithStandardErrorPipe(PipeTarget.ToDelegate(line=>{
                    clocks.Feed(line);
                    var hit=marker.Match(line);
                    if(!hit.Success||!double.TryParse(hit.Groups[2].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var sec))return;
                    if(++count<=20)messages.Add(TimeSpan.FromSeconds(sec).ToString(@"hh\:mm\:ss")+
                        (hit.Groups[1].Value=="black_start"?" 黑屏":hit.Groups[1].Value=="freeze_start"?" 画面静止":" 无声"));
                }))
                .WithStandardOutputPipe(PipeTarget.ToDelegate(line=>{
                    if(!line.StartsWith("out_time_us=")||!long.TryParse(line.Substring(12),out var us))return;
                    decoded=Math.Max(decoded,us/1e6);
                    int percent=(int)Math.Min(99,decoded*100/meta.DurationSec);
                    if(last!=percent)progress?.Report($"整场检查 {last=percent}% · 可随时取消");
                })).ExecuteAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(result.ExitCode!=0||decoded<=0||decoded<meta.DurationSec-1.25)messages.Insert(0,"解码失败或提前结束，请复核原文件");
            if(!string.IsNullOrEmpty(meta.AudioCodec)&&clocks.Mismatch)messages.Add("音视频起止时间不一致或缺帧，请复核");
            if(count>20)messages.Add($"共 {count} 处，仅列前 20 处");
            return messages.Count==0?"整场检查未发现异常。":"整场检查 · "+string.Join(" · ",messages)+"。请结合画面复核。";
        }
    }
}
