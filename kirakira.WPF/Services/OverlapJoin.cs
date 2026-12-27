using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace kirakira.WPF.Services
{
    public static class OverlapJoin
    {
        static string N(double d) => d.ToString("0.######", CultureInfo.InvariantCulture);

        static byte[] Run(string args, CancellationToken ct,Action<double> elapsed=null)
        {
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -v error -xerror "+(elapsed==null?"":"-progress pipe:1 -nostats -filter_complex_threads 2 ")+args) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true, RedirectStandardOutput=true
            }) ?? throw new IOException("无法启动编码器");
            using var registration=ct.Register(()=>{try{process.Kill();}catch(InvalidOperationException){}});
            var error=process.StandardError.ReadToEndAsync();
            using var data=new MemoryStream();
            if(elapsed==null)process.StandardOutput.BaseStream.CopyTo(data);
            else {
                try{process.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(Exception){}
                string line;
                while((line=process.StandardOutput.ReadLine())!=null)
                    if(line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12),out long us))elapsed(us/1000000d);
            }
            process.WaitForExit();
            ct.ThrowIfCancellationRequested();
            if(process.ExitCode!=0) throw new IOException(error.GetAwaiter().GetResult());
            return data.ToArray();
        }

        // Compare multiple points across each possible suffix and prefix. Static
        // shots and ambiguous periodic matches are deliberately left intact.
        static int Detect(byte[] a,byte[] b,CancellationToken ct)
        {
            const int size=32*18;
            int n=a.Length/size,m=b.Length/size;
            double Diff(byte[] x,int i,byte[] y,int j){
                int sum=0;
                for(int k=0;k<size;k++) sum+=Math.Abs(x[i*size+k]-y[j*size+k]);
                return (double)sum/size;
            }
            var scores=new List<(int length,double score)>();
            for(int len=3;len<=Math.Min(n,m);len++){
                ct.ThrowIfCancellationRequested();
                int steps=Math.Min(len,24);
                double error=0,motion=0,peak=0;
                for(int s=0;s<steps;s++){
                    int i=s*(len-1)/(steps-1);
                    double d=Diff(a,n-len+i,b,i);
                    error+=d;peak=Math.Max(peak,d);
                    motion+=Diff(b,0,b,i);
                }
                double avg=error/steps;
                if(avg<3.5 && peak<9 && motion/steps>Math.Max(1.2,avg*2))
                    scores.Add((len,avg));
            }
            var best=scores.OrderBy(x=>x.score).ToArray();
            if(best.Length==0 || (best.Length>1 && best[1].score<best[0].score*1.4+.18))return 0;
            return best[0].length;
        }

        static MediaInfo Probe(string file){
                var info=MediaProbe.Probe(file);
                if(info==null || info.Width<2 || info.Height<2 || info.DurationSec<=0)
                    throw new IOException("无法读取视频尺寸或时长 "+file);
                return info;
            }

        // Match the original waveform even when the picture is still. Reject
        // silence and repeated patterns with competing alignments.
        static double AudioOverlap(string first,string second,double seek,CancellationToken ct)
        {
            const int rate=4000;
            short[] Pcm(string file,double start){
                var bytes=Run($"-ss {N(start)} -i \"{file}\" -t 8 -map 0:a:0 -vn -ac 1 -ar {rate} -af highpass=f=100 -f s16le pipe:1",ct);
                var samples=new short[bytes.Length/2];
                Buffer.BlockCopy(bytes,0,samples,0,samples.Length*2);
                return samples;
            }
            var a=Pcm(first,seek);
            var b=Pcm(second,0);
            double Score(int length,int count){
                double aa=0,bb=0,ab=0;
                for(int j=0;j<count;j++){
                    int i=(int)((long)j*(length-1)/count);
                    double x=a[a.Length-length+i],y=b[i];
                    aa+=x*x; bb+=y*y; ab+=x*y;
                }
                return Math.Min(aa,bb)<count*400 ? 0 : ab/Math.Sqrt(aa*bb);
            }
            var candidates=new List<(int length,double score)>();
            for(int n=rate/4;n<=Math.Min(a.Length,b.Length);n++){
                if(n%1024==0)ct.ThrowIfCancellationRequested();
                if(Score(n,97)<.62)continue;
                double score=Score(n,997);
                if(score>.68)candidates.Add((n,score));
            }
            if(candidates.Count==0)return 0;
            var best=candidates.OrderByDescending(x=>x.score).First();
            if(best.score<.86 || candidates.Any(x=>Math.Abs(x.length-best.length)>40 && x.score>best.score-.1))return 0;
            return (double)best.length/rate;
        }

        static double ShortBoundary(string first,string second,MediaInfo a,MediaInfo b,double fps,CancellationToken ct)
        {
            double seek=Math.Max(0,a.DurationSec-8);
            byte[] Sample(string file,double start)=>Run($"-ss {N(start)} -i \"{file}\" -t 8 -an -vf fps={N(fps)},scale=32:18:flags=area,format=gray -f rawvideo pipe:1",ct);
            var tail=Sample(first,seek);
            var head=Sample(second,0);
            double skip=Detect(tail,head,ct)/fps;
            if(a.AudioCodec!="" && b.AudioCodec!=""){
                double audio=AudioOverlap(first,second,seek,ct);
                // Audio may resolve an ambiguous video match only when the
                // corresponding images agree. Never cut the tracks separately.
                if(audio>0 && skip==0){
                    const int size=32*18;
                    int bytes=(int)Math.Round(audio*fps)*size;
                    if(bytes>0 && bytes<=Math.Min(tail.Length,head.Length)){
                        long error=0;
                        for(int j=0;j<bytes;j++)error+=Math.Abs(tail[tail.Length-bytes+j]-head[j]);
                        if(error<3.5*bytes)skip=Math.Round(audio*fps)/fps;
                    }
                }
            }
            if(skip>=b.DurationSec-1/fps)return b.DurationSec;
            return skip;
        }

        public static double[] VideoOffsets(string[] xml,CancellationToken ct)
        {
            string Video(string input){
                var paths=new[]{".mp4",".flv",".ts",".mkv",".mov",".webm"}
                    .Select(ext=>Path.ChangeExtension(input,ext)).Where(File.Exists).ToArray();
                if(paths.Length!=1)throw new IOException("需要唯一的同名视频，请检查 "+Path.GetFileName(input));
                return paths[0];
            }
            var clips=xml.Select(Video).ToArray();
            return Prepare(clips,true,ct,_=>{}).Starts;
        }

        static double[] ScanAll(Plan plan,CancellationToken ct,Action<string> status)
        {
            var root=Path.Combine(AppContext.BaseDirectory,"lib","perform");
            var script=Path.Combine(root,"FullScan.py");
            var python=ModelDepot.Python;
            if(!File.Exists(python)||!File.Exists(script))throw new IOException("找不到本机全片检测组件");
            var psi=new ProcessStartInfo(python,"-X utf8 -u \""+script+"\""){
                WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
            ct.ThrowIfCancellationRequested();
            using var p=Process.Start(psi)??throw new IOException("无法启动全片检测");
            var errors=p.StandardError.ReadToEndAsync();
            using var reg=ct.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}});
            var starts=plan.Files.Select(_=>double.NaN).ToArray();
            string failure=null;
            try{
                var payload=Newtonsoft.Json.JsonConvert.SerializeObject(new{ff=VideoCompressService.FfmpegPath,
                    files=plan.Files,sound=plan.Inputs.Select(x=>!string.IsNullOrEmpty(x.AudioCodec)).ToArray(),
                    duration=plan.Inputs.Select(x=>x.DurationSec).ToArray()});
                byte[] bytes=System.Text.Encoding.UTF8.GetBytes(payload);
                p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);p.StandardInput.Close();
                int pairs=0;
                while(p.StandardOutput.ReadLine() is string line){
                    ct.ThrowIfCancellationRequested();
                    var row=line.Split('\t');
                    switch(row[0]){
                        case "P":status($"扫描整段音画 {int.Parse(row[1])+1}/{starts.Length}   {row[2]}%");break;
                        case "C":status($"比对全部录播 {++pairs}/{starts.Length*(starts.Length-1)/2}   第 {int.Parse(row[1])+1}、{int.Parse(row[2])+1} 段");break;
                        case "Q":plan.DarkSilentTail[int.Parse(row[1])]=true;break;
                        case "S":starts[int.Parse(row[1])]=double.Parse(row[2],CultureInfo.InvariantCulture);break;
                        case "E":failure=line.Substring(2);break;
                    }
                }
                p.WaitForExit();
                ct.ThrowIfCancellationRequested();
                if(p.ExitCode!=0 || starts.Any(t=>double.IsNaN(t)||double.IsInfinity(t)||t<0))
                    throw new IOException(failure??("全片检测失败 "+errors.GetAwaiter().GetResult()));
                return starts;
            }finally{if(!p.HasExited)try{p.Kill();}catch(InvalidOperationException){}}
        }

        public sealed class Plan
        {
            internal string[] Files;
            internal MediaInfo[] Inputs;
            internal double[] Skips;
            internal long[] Sizes;
            internal DateTime[] Modified;
            internal double Fps;
            internal double[] Starts, Ends;
            internal int[] Kept;
            internal sealed class Section
            {
                public int Source;
                public double Start,End;
            }
            internal Section[] Sections;
            internal int[] Rates;
            internal int At(double time){
                int at=Array.FindIndex(Sections,s=>s.End>time);
                return at<0?Sections.Length-1:at;
            }
            static int Rate(MediaInfo info){
                if(info.VideoKbps>0)return info.VideoKbps;
                int.TryParse(info.AudioBitrate?.Replace("Kbps",""),out int audio);
                return (int)Math.Max(0,Math.Round(info.SizeBytes*.008/info.DurationSec-audio));
            }
            void SelectSources(){
                Rates=Inputs.Select(Rate).ToArray();
                // Work in integer frames so a source can return after a higher
                // quality insert without accumulating rounding gaps.
                long Frame(double t)=>(long)Math.Round(t*Fps);
                var cuts=Starts.Concat(Ends).Select(Frame).Distinct().OrderBy(t=>t).ToArray();
                var sections=new List<Section>();
                var priority=Enumerable.Range(0,Files.Length)
                    .OrderByDescending(i=>!string.IsNullOrEmpty(Inputs[i].AudioCodec))
                    .ThenByDescending(i=>(long)Inputs[i].Width*Inputs[i].Height)
                    .ThenByDescending(i=>Rates[i])
                    .ThenByDescending(i=>Inputs[i].Fps)
                    .ThenByDescending(i=>Inputs[i].DurationSec).ToArray();
                for(int i=0;i<Files.Length;i++)Skips[i]=Ends[i]-Starts[i];
                for(int n=1;n<cuts.Length;n++){
                    long a=cuts[n-1],b=cuts[n];
                    int best=Array.FindIndex(priority,i=>Frame(Starts[i])<=a && Frame(Ends[i])>=b);
                    if(best<0)throw new IOException("时间轴存在未覆盖的区间，请重新检测");
                    int source=priority[best];
                    if(sections.Count>0 && sections.Last().Source==source)sections.Last().End=b/Fps;
                    else sections.Add(new Section{Source=source,Start=a/Fps,End=b/Fps});
                    Skips[source]=Math.Max(0,Skips[source]-(b-a)/Fps);
                }
                Sections=sections.ToArray();
                Kept=Sections.Select(s=>s.Source).Distinct().ToArray();
            }
            internal bool IsFinal;
            internal bool[] DarkSilentTail;
            internal double Total=>Ends.Max();
            internal bool Covered(int i)=>Skips[i]>=Ends[i]-Starts[i]-.5/Fps;
            internal void Layout(double[] offsets=null){
                double Round(double d)=>Math.Round(d*Fps)/Fps;
                double end=0;
                for(int i=0;i<Files.Length;i++){
                    Starts[i]=offsets==null?end:Round(offsets[i]);
                    double length=Round(Inputs[i].DurationSec);
                    if(length<=0)throw new IOException($"第 {i+1} 段太短");
                    Ends[i]=end=Starts[i]+length;
                }
                end=0;
                int previous=-1;

                foreach(int i in Enumerable.Range(0,Files.Length).OrderBy(i=>Starts[i]).ThenByDescending(i=>Ends[i])){
                    if(Math.Abs(Starts[i]-end)<.5/Fps)Starts[i]=end;
                    // Only collapse sub-100ms rounding residue on matching dark, silent ends.
                    if(previous>=0 && Starts[i]<end-1 && Ends[i]>end && Ends[i]-end<=.1 &&
                       DarkSilentTail[i] && DarkSilentTail[previous])Ends[i]=end;
                    double duration=Ends[i]-Starts[i];
                    Skips[i]=Math.Min(duration,Math.Max(0,end-Starts[i]));
                    if(Covered(i))continue;
                    previous=i;
                    end=Ends[i];
                }
                SelectSources();
            }
        }

        public static Plan Prepare(string[] files,bool detect,CancellationToken ct,Action<string> status,Action<Plan> ready=null)
        {
            files=files.Select(Path.GetFullPath).ToArray();
            if(files.Length<1 || files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
                throw new IOException("请加入不同的视频文件");
            var sources=files.Select(f=>new FileInfo(f)).ToArray();
            var plan=new Plan{Files=files,DarkSilentTail=new bool[files.Length],Sizes=sources.Select(f=>f.Length).ToArray(),
                Modified=sources.Select(f=>f.LastWriteTimeUtc).ToArray(),Starts=new double[files.Length],
                Ends=new double[files.Length],Skips=new double[files.Length]};
            var inputs=plan.Inputs=files.Select(file=>{ct.ThrowIfCancellationRequested();return Probe(file);}).ToArray();
            plan.Fps=Math.Min(60,inputs.Where(x=>x.Fps>0).Select(x=>x.Fps).DefaultIfEmpty(30).Max());
            plan.Layout();
            ready?.Invoke(plan);
            if(!detect || files.Length==1)return plan;
            var positions=ScanAll(plan,ct,status);
            // Very short boundary matches need frame resolution in addition to
            // the full-length pass. Do not shift an already aligned group.
            int[] chronological=Enumerable.Range(0,files.Length).OrderBy(i=>positions[i]).ThenByDescending(i=>inputs[i].DurationSec).ToArray();
            int prior=chronological[0];
            for(int n=1;n<chronological.Length;n++){
                int i=chronological[n],k=prior;
                if(positions[i]+inputs[i].DurationSec<=positions[k]+inputs[k].DurationSec)continue;
                prior=i;
                if(Math.Abs(positions[i]-positions[k]-inputs[k].DurationSec)>.001)continue;
                double fps=inputs[k].Fps>0?Math.Min(60,inputs[k].Fps):30;
                double skip=ShortBoundary(files[k],files[i],inputs[k],inputs[i],fps,ct);
                if(skip>0){
                    double cut=positions[i];
                    for(int j=0;j<positions.Length;j++)if(positions[j]>=cut)positions[j]-=skip;
                }
            }
            var result=new Plan{IsFinal=true,Files=files,DarkSilentTail=plan.DarkSilentTail,Inputs=inputs,Sizes=plan.Sizes,Modified=plan.Modified,Fps=plan.Fps,
                Starts=new double[files.Length],Ends=new double[files.Length],Skips=new double[files.Length]};
            result.Layout(positions);
            ready?.Invoke(result);
            return result;
        }

        public static double Join(string[] files,string output,bool detect,CancellationToken ct,Action<string> status)
            => Join(Prepare(files,detect,ct,status),output,ct,status);

        public static double Join(Plan plan,string output,CancellationToken ct,Action<string> status)
            => Join(plan,output,ct,status,null);

        internal static double Join(Plan plan,string output,CancellationToken ct,Action<string> status,IProgress<double> progress)
        {
            var files=plan.Files;
            if(files.Length<2)throw new IOException("请选择至少两段视频");
            if(File.Exists(output))throw new IOException("请另存为新文件");
            for(int i=0;i<files.Length;i++){
                var file=new FileInfo(files[i]);
                if(file.Length!=plan.Sizes[i] || file.LastWriteTimeUtc!=plan.Modified[i])
                    throw new IOException("素材已变化，请重新检测后导出");
            }
            var inputs=plan.Inputs;
            var skips=plan.Skips;
            double fps=plan.Fps;
            var largest=plan.Kept.Select(i=>inputs[i]).OrderByDescending(v=>(long)v.Width*v.Height).First();
            int w=largest.Width/2*2,h=largest.Height/2*2;
            // Stage one clip at a time to bound decoder memory. PCM avoids
            // introducing AAC encoder delay at every splice.
            var dir=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,"join-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var list=Path.Combine(dir,"clips.txt");
            var temp=Path.Combine(dir,"result.mp4");
            var parts=new List<string>();
            double duration=0;
            int silent=0;
            try{
                for(int partIndex=0;partIndex<plan.Sections.Length;partIndex++){
                    var section=plan.Sections[partIndex];
                    int i=section.Source;
                    double offset=Math.Max(0,section.Start-plan.Starts[i]);
                    ct.ThrowIfCancellationRequested();
                    var part=Path.Combine(dir,partIndex+".mkv");
                    parts.Add(part);
                    double length=section.End-section.Start;
                    if(length<=0)throw new IOException($"第 {i+1} 段太短");
                    bool mute=string.IsNullOrEmpty(inputs[i].AudioCodec);
                    if(mute)silent++;
                    status($"修复音画 {partIndex+1}/{plan.Sections.Length}（素材 {i+1}），选用 {plan.Rates[i]} kbps"+(mute?"，缺音轨补静音":""));
                    string video=$"[0:v:0]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,setpts=PTS-STARTPTS,fps={N(fps)},format=yuv420p,tpad=stop_mode=clone:stop_duration=1,trim=duration={N(length)}[v]";
                    string audio=mute?"anullsrc=r=48000:cl=stereo":"[0:a:0]aresample=48000:async=1000:min_hard_comp=0.05:first_pts=0,aformat=channel_layouts=stereo,apad";
                    audio+=$",atrim=duration={N(length)},asetpts=N/SR/TB";
                    if(partIndex>0)audio+=",afade=t=in:d=0.005";
                    if(partIndex+1<plan.Sections.Length)audio+=$",afade=t=out:st={N(Math.Max(0,length-.005))}:d=0.005";
                    Run($"-fflags +genpts+discardcorrupt -ss {N(offset)} -t {N(length)} -i \"{files[i]}\" -filter_complex \"{video};{audio}[a]\" -map \"[v]\" -map \"[a]\" -c:v libx264 -preset veryfast -crf 18 -c:a pcm_s16le \"{part}\"",ct,
                        t=>progress?.Report(95*(duration+Math.Min(length,Math.Max(0,t)))/plan.Total));
                    File.AppendAllText(list,$"file {partIndex}.mkv\nduration {N(length)}\n");
                    duration+=length;
                }
                status("正在合并视频和音轨");
                Run($"-f concat -safe 1 -i \"{list}\" -map 0:v:0 -map 0:a:0 -c:v copy -af asetpts=N/SR/TB -c:a aac -b:a 192k -movflags +faststart \"{temp}\"",ct,
                    t=>progress?.Report(95+4*Math.Min(duration,Math.Max(0,t))/duration));
                var result=Probe(temp);
                if(string.IsNullOrEmpty(result.AudioCodec) || Math.Abs(result.DurationSec-duration)>.25)
                    throw new IOException("输出音轨或时长异常，请检查源文件");
                ct.ThrowIfCancellationRequested();
                File.Move(temp,output);
                double removed=skips.Sum();
                status($"已合并 {files.Length} 段，去重 {removed:0.###} 秒"+(silent>0?$"，{silent} 段缺音轨已补静音":""));
                return removed;
            }finally{
                foreach(var file in parts.Concat(new[]{list,temp}))File.Delete(file);
                Directory.Delete(dir);
            }
        }
    }
}
