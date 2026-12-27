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

    }
}
