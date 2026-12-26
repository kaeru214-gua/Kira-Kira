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

        static double Overlap(string first,string second,MediaInfo a,MediaInfo b,double fps,CancellationToken ct)
        {
            byte[] Sample(string file,double seek)=>Run($"-ss {N(seek)} -i \"{file}\" -t 30 -an -vf fps={N(fps)},scale=32:18:flags=area,format=gray -f rawvideo pipe:1",ct);
            double skip=Detect(Sample(first,Math.Max(0,a.DurationSec-30)),Sample(second,0),ct)/fps;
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

        public static double Join(string first,string second,string output,bool detect,CancellationToken ct,Action<string> status)
        {
            if(File.Exists(output) || string.Equals(first,second,StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选两段不同的视频并另存为新文件");
            var a=Probe(first);var b=Probe(second);
            var fps=a.Fps>0?Math.Min(60,a.Fps):30;
            if(detect) status("正在对比首尾 30 秒的画面");
            double skip=detect?Overlap(first,second,a,b,fps,ct):0;
            status((skip>0?$"重叠 {skip:0.###} 秒":detect?"未确认重叠，保留两段":"保留两段")+"，正在编码");
            int w=a.Width/2*2,h=a.Height/2*2;
            string Part(int i,MediaInfo info,double length){
                string audio=string.IsNullOrEmpty(info.AudioCodec)?"anullsrc=r=48000:cl=stereo":$"[{i}:a:0]aresample=48000,aformat=channel_layouts=stereo,apad";
                return $"[{i}:v:0]scale={w}:{h}:force_original_aspect_ratio=decrease,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,setpts=PTS-STARTPTS,fps={N(fps)},format=yuv420p[v{i}];"+
                    $"{audio},atrim=duration={N(length)},asetpts=PTS-STARTPTS[a{i}];";
            }
            var filter=Part(0,a,a.DurationSec)+Part(1,b,b.DurationSec-skip)+"[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
            var temp=output+"."+Guid.NewGuid().ToString("N")+".mp4";
            try{
                Run($"-i \"{first}\" -ss {N(skip)} -i \"{second}\" -filter_complex \"{filter}\" -map \"[v]\" -map \"[a]\" -c:v libx264 -preset veryfast -crf 18 -c:a aac -b:a 192k -movflags +faststart \"{temp}\"",ct);
                ct.ThrowIfCancellationRequested();
                File.Move(temp,output);
                return skip;
            }finally{File.Delete(temp);}
        }
    }
}
