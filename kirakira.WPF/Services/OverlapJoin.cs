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

        static byte[] Run(string args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -v error -xerror "+args) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardError=true, RedirectStandardOutput=true
            }) ?? throw new IOException("无法启动编码器");
            using var registration=ct.Register(()=>{try{process.Kill();}catch(InvalidOperationException){}});
            var error=process.StandardError.ReadToEndAsync();
            using var data=new MemoryStream();
            process.StandardOutput.BaseStream.CopyTo(data);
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
                var bytes=Run($"-ss {N(start)} -i \"{file}\" -t 30 -map 0:a:0 -vn -ac 1 -ar {rate} -af highpass=f=100 -f s16le pipe:1",ct);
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

        static double Overlap(string first,string second,MediaInfo a,MediaInfo b,double fps,CancellationToken ct)
        {
            double seek=Math.Max(0,a.DurationSec-30);
            byte[] Sample(string file,double start)=>Run($"-ss {N(start)} -i \"{file}\" -t 30 -an -vf fps={N(fps)},scale=32:18:flags=area,format=gray -f rawvideo pipe:1",ct);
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
            if(skip>=b.DurationSec-1/fps)throw new IOException("后一段可能全部重复，请核实顺序或关闭去重");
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
            var inputs=clips.Select(Probe).ToArray();
            var result=new double[clips.Length];
            for(int i=1;i<clips.Length;i++){
                var a=inputs[i-1];
                double skip=Overlap(clips[i-1],clips[i],a,inputs[i],a.Fps>0?Math.Min(a.Fps,60):30,ct);
                result[i]=result[i-1]+a.DurationSec-skip;
            }
            return result;
        }

        public static double Join(string[] files,string output,bool detect,CancellationToken ct,Action<string> status)
        {
            files=files.Select(Path.GetFullPath).ToArray();
            if(files.Length<2 || files.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
                throw new IOException("请选择至少两段不同的视频");
            if(File.Exists(output))throw new IOException("请另存为新文件");
            var inputs=files.Select(file=>{ct.ThrowIfCancellationRequested();return Probe(file);}).ToArray();
            var a=inputs[0];
            double fps=a.Fps>0?Math.Min(60,a.Fps):30;
            int w=a.Width/2*2,h=a.Height/2*2;
            var skips=new double[files.Length];
            if(detect)for(int i=1;i<files.Length;i++){
                status($"检测第 {i} / {files.Length-1} 处音画重叠");
                var prev=inputs[i-1];
                skips[i]=Overlap(files[i-1],files[i],prev,inputs[i],prev.Fps>0?Math.Min(60,prev.Fps):30,ct);
            }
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
                for(int i=0;i<files.Length;i++){
                    ct.ThrowIfCancellationRequested();
                    var part=Path.Combine(dir,i+".mkv");
                    parts.Add(part);
                    double length=Math.Round((inputs[i].DurationSec-skips[i])*fps)/fps;
                    if(length<=0)throw new IOException($"第 {i+1} 段太短");
                    bool mute=string.IsNullOrEmpty(inputs[i].AudioCodec);
                    if(mute)silent++;
                    status($"修复音画 {i+1}/{files.Length}，去重 {skips[i]:0.###} 秒"+(mute?"，缺音轨补静音":""));
                    string video=$"[0:v:0]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,setpts=PTS-STARTPTS,fps={N(fps)},format=yuv420p,tpad=stop_mode=clone:stop_duration=1,trim=duration={N(length)}[v]";
                    string audio=mute?"anullsrc=r=48000:cl=stereo":"[0:a:0]aresample=48000:async=1000:min_hard_comp=0.05:first_pts=0,aformat=channel_layouts=stereo,apad";
                    audio+=$",atrim=duration={N(length)},asetpts=N/SR/TB";
                    if(i>0)audio+=",afade=t=in:d=0.005";
                    if(i+1<files.Length)audio+=$",afade=t=out:st={N(Math.Max(0,length-.005))}:d=0.005";
                    Run($"-fflags +genpts+discardcorrupt -ss {N(skips[i])} -i \"{files[i]}\" -filter_complex \"{video};{audio}[a]\" -map \"[v]\" -map \"[a]\" -c:v libx264 -preset veryfast -crf 18 -c:a pcm_s16le \"{part}\"",ct);
                    File.AppendAllText(list,$"file {i}.mkv\nduration {N(length)}\n");
                    duration+=length;
                }
                status("正在合并视频和音轨");
                Run($"-f concat -safe 1 -i \"{list}\" -map 0:v:0 -map 0:a:0 -c:v copy -af asetpts=N/SR/TB -c:a aac -b:a 192k -movflags +faststart \"{temp}\"",ct);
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
