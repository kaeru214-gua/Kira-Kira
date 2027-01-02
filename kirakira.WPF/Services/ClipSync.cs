#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace kirakira.WPF.Services
{
    // Compare several independent onsets rather than assuming that the loudest sound belongs at the cursor.
    internal static class ClipSync
    {
        const int Hz=25, Pixels=96*54, Range=37;
        static double[] Motion(string path,double start,double span,CancellationToken token){
            string F(double d)=>d.ToString("0.000",CultureInfo.InvariantCulture);
            using var decoder=new Process{StartInfo=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -hide_banner -loglevel error -threads 2 -ss "+F(start)+" -i \""+path+"\" -t "+F(span)+
                " -map 0:v:0 -an -sn -dn -vf fps=25,scale=96:54:flags=fast_bilinear,format=gray -f rawvideo pipe:1"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}};
            token.ThrowIfCancellationRequested();
            decoder.Start();
            using var cancel=token.Register(()=>{
                try{if(!decoder.HasExited)decoder.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            });
            decoder.BeginErrorReadLine();
            var stream=decoder.StandardOutput.BaseStream;
            var prev=new byte[Pixels];var frame=new byte[Pixels];
            var values=new List<double>();
            for(;;){
                int used=0;
                while(used<Pixels){
                    int n=stream.Read(frame,used,Pixels-used);
                    if(n==0)break;
                    used+=n;
                }
                if(used!=Pixels)break;
                int change=0;
                for(int i=0;i<Pixels;i++)if(Math.Abs(frame[i]-prev[i])>22)change++;
                // Ignore full-scene transitions, camera flashes and decoder startup.
                values.Add(values.Count==0||change>Pixels*.38?0:change);
                (prev,frame)=(frame,prev);
            }
            decoder.WaitForExit();token.ThrowIfCancellationRequested();
            if(decoder.ExitCode!=0||values.Count<25)throw new InvalidDataException("无法读取画面变化。");
            return values.ToArray();
        }
        // Short local tracks only. Reject a weak or ambiguous patch instead of guessing after a cut.
        // Never send the input path or the actual video to a network service.
        // Only the bounded greyscale buffer is passed to our local worker.
        static Dictionary<int,double> FaceHints(byte[] data,int length,CancellationToken token)
            =>PortraitHints(data,length,token,false);
        internal static Dictionary<int,double> PortraitHints(byte[] data,int length,CancellationToken token,bool covers){
            int frameSize=covers?320*180:128*72;
            var points=new Dictionary<int,double>();
            string script=Path.Combine(AppContext.BaseDirectory,"lib","perform","portrait.py");
            if(length<18432||!File.Exists(script)||!File.Exists(ModelDepot.Python)||LocalInference.FreeMemory()<850)return points;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            stop.CancelAfter(15000);
            try{
                using var worker=new Process{StartInfo=new ProcessStartInfo(ModelDepot.Python,"-I -B \""+script+"\""+(covers?" --covers":"")){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}};
                worker.Start();
                using var cancel=stop.Token.Register(()=>{try{if(!worker.HasExited)worker.Kill();}catch(Exception){}});
                worker.BeginErrorReadLine();
                var output=worker.StandardOutput.ReadToEndAsync();
                worker.StandardInput.BaseStream.Write(data,0,length);
                worker.StandardInput.BaseStream.Close();
                worker.WaitForExit();
                if(worker.ExitCode!=0)return points;
                foreach(var line in output.GetAwaiter().GetResult().Split('\n')){
                    var pair=line.Trim().Split(' ');
                    if(pair.Length==2&&int.TryParse(pair[0],out int index)&&index>=0&&index<length/frameSize&&
                        double.TryParse(pair[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double x)&&x>0&&x<1)points[index]=x;
                }
            }catch(Exception ex)when(ex is IOException||ex is InvalidOperationException||ex is System.ComponentModel.Win32Exception||ex is UnauthorizedAccessException){}
            finally{token.ThrowIfCancellationRequested();}
            return points;
        }
        internal static double[] PreferFace(double[] route,Dictionary<int,double> hints){
            if(hints.Count<2||route.Length<2)return route;
            var output=new double[route.Length];
            for(int i=0;i<route.Length;i++){
                var nearest=hints.Where(p=>Math.Abs(i-p.Key)<=3).OrderBy(p=>Math.Abs(i-p.Key)).Take(2).ToArray();
                double target=route[i];
                if(nearest.Length>0){
                    target=nearest[0].Value;
                    if(nearest.Length>1&&(nearest[0].Key-i)*(nearest[1].Key-i)<0&&Math.Abs(target-nearest[1].Value)<.22)
                        target+=(nearest[1].Value-target)*(i-nearest[0].Key)/(nearest[1].Key-nearest[0].Key);
                }
                output[i]=i==0?target:output[i-1]+Math.Max(-.09,Math.Min(.09,target-output[i-1]));
            }
            return output;
        }
        // Sample the source before drawing captions, masks or graphics. Ignore the
        // ticker at the bottom and reject cuts where almost the entire frame changes.
        internal static double[] AutoCrop(string path,double start,double end,CancellationToken token){
            const int w=128,h=72,pixels=w*h;
            var span=end-start;
            if(span<=0)throw new InvalidDataException("请检查裁剪范围。");
            int count=Math.Min(120,Math.Max(2,(int)Math.Ceiling(span*3)));
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Min(900,45+span*.6)));
            using var decoder=new Process{StartInfo=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -v error -threads 2 -ss "+ClipLayer.N(start)+" -i \""+path+"\" -t "+ClipLayer.N(span)+
                " -an -sn -dn -vf fps="+ClipLayer.N(count/span)+",scale=128:72:flags=area,format=gray -frames:v "+count+" -f rawvideo pipe:1"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}};
            token.ThrowIfCancellationRequested();decoder.Start();
            using var cancel=timeout.Token.Register(()=>{try{if(!decoder.HasExited)decoder.Kill();}catch(Exception){}});
            decoder.BeginErrorReadLine();
            var frames=new byte[pixels*count];
            int offset=0;
            while(offset<frames.Length){
                int n=decoder.StandardOutput.BaseStream.Read(frames,offset,frames.Length-offset);
                if(n==0)break;
                offset+=n;
            }
            decoder.WaitForExit();token.ThrowIfCancellationRequested();
            if(timeout.IsCancellationRequested||decoder.ExitCode!=0||offset<pixels)throw new InvalidDataException("未能分析竖屏取景，请缩短选段或关闭自动跟随。");
            int nFrames=offset/pixels;
            var route=new double[nFrames];
            double center=.5;
            for(int i=1;i<nFrames;i++){
                var columns=new int[w];int changed=0;
                for(int y=8;y<60;y++)for(int x=3;x<w-3;x++){
                    int p=i*pixels+y*w+x;
                    int delta=Math.Abs(frames[p]-frames[p-pixels]);
                    if(delta<16)continue;
                    changed++;columns[x]+=Math.Min(delta,80);
                }
                if(changed>12&&changed<2600){
                    double best=0,target=center;
                    for(int x=15;x<w-15;x++){
                        double score=0;
                        for(int j=-15;j<=15;j++)score+=columns[x+j]*(16-Math.Abs(j));
                        score/=1+Math.Abs(center-x/(double)w);
                        if(score>best){best=score;target=x/(double)w;}
                    }
                    if(Math.Abs(target-center)>.03)
                        center=i==1?target:center+Math.Max(-.075,Math.Min(.075,(target-center)*.45));
                }
                route[i]=Math.Round(center,3);
            }
            route[0]=nFrames>1?route[1]:.5;
            return PreferFace(route,FaceHints(frames,nFrames*pixels,token));
        }
        internal static (double[] x,double[] y) Follow(string path,ClipLayer layer,double aspect,CancellationToken token){
            const int width=192,height=108,pixels=width*height;
            double span=layer.End-layer.Start;
            if(span<.6||span>10)throw new InvalidDataException("请把图层时间设为 0.6～10 秒。");
            int w=Math.Min(28,(int)(width*layer.Width)),h=Math.Min(24,(int)(height*layer.Width*aspect/layer.Aspect));
            if(w<5||h<5)throw new InvalidDataException("请稍微放大范围，让目标更清楚。");
            int x0=(int)Math.Round(width*(layer.X+layer.Width/2)-w*.5),y0=(int)Math.Round(height*(layer.Y+layer.Width*aspect/layer.Aspect/2)-h*.5);
            if(x0<0||x0+w>width||y0<0||y0+h>height)throw new InvalidDataException("请将图层中心放在目标上。");
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            using var decoder=new Process{StartInfo=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -v error -threads 2 -ss "+ClipLayer.N(layer.Start)+" -i \""+path+"\" -t "+ClipLayer.N(span)+
                " -an -sn -dn -vf fps=5,scale=192:108:flags=area,format=gray -frames:v 50 -f rawvideo pipe:1"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true}};
            decoder.Start();
            using var cancel=timeout.Token.Register(()=>{try{if(!decoder.HasExited)decoder.Kill();}catch(Exception){}});
            decoder.BeginErrorReadLine();
            using var raw=new MemoryStream();
            decoder.StandardOutput.BaseStream.CopyTo(raw);decoder.WaitForExit();timeout.Token.ThrowIfCancellationRequested();
            if(decoder.ExitCode!=0||raw.Length<pixels*(int)Math.Floor(span*5))throw new InvalidDataException("目标所在视频不完整。");
            var frames=raw.ToArray();
            int n=frames.Length/pixels;
            var xs=new double[n];var ys=new double[n];
            xs[0]=layer.X;ys[0]=layer.Y;
            int x=x0,y=y0;
            var patch=Enumerable.Range(0,w*h).Select(i=>frames[(y+i/w)*width+x+i%w]).ToArray();
            double mean=patch.Average(v=>(double)v);
            if(patch.Average(v=>Math.Abs(v-mean))<9)throw new InvalidDataException("中心缺少明显纹理，请对准有细节的目标。");
            for(int i=1;i<n;i++){
                timeout.Token.ThrowIfCancellationRequested();
                var scores=new List<(int x,int y,int cost)>();
                for(int b=Math.Max(0,y-7);b<=Math.Min(height-h,y+7);b++)
                for(int a=Math.Max(0,x-10);a<=Math.Min(width-w,x+10);a++){
                    int sad=0;
                    for(int j=0;j<h;j++)for(int k=0;k<w;k++)
                        sad+=Math.Abs(frames[i*pixels+(b+j)*width+a+k]-patch[j*w+k]);
                    scores.Add((a,b,sad));
                }
                var best=scores.OrderBy(p=>p.cost).First();
                if(best.cost>30*w*h||scores.Any(p=>(Math.Abs(p.x-best.x)>3||Math.Abs(p.y-best.y)>3)&&p.cost<best.cost*1.15+2*w*h))
                    throw new InvalidDataException("约第 "+ClipLayer.N(layer.Start+i/5d)+" 秒目标不清楚，已保留原位置。请缩短选段。");
                x=best.x;y=best.y;
                xs[i]=Math.Max(0,Math.Min(1-layer.Width,layer.X+(x-x0)/(double)width));
                ys[i]=Math.Max(0,Math.Min(1-layer.Width*aspect/layer.Aspect,layer.Y+(y-y0)/(double)height));
            }
            return (xs,ys);
        }
        static int[] Onsets(double[] values,double minimum){
            var hits=new List<int>();
            for(int i=4;i<values.Length-2;i++){
                double floor=(values[i-1]+values[i-2]+values[i-3]+values[i-4])*.25;
                if(values[i]<minimum||values[i]<floor*2.4+minimum*.25||values[i-1]>=values[i]*.8)continue;
                if(hits.Count==0||i-hits.Last()>=7)hits.Add(i);
            }
            return hits.ToArray();
        }
        static (int lag,int votes)? Match(int[] visual,int[] audio){
            if(visual.Length<4||audio.Length<4)return null;
            var votes=new int[Range*2+1];var exact=new int[votes.Length];
            foreach(int v in visual)foreach(int a in audio){
                int lag=v-a;
                if(Math.Abs(lag)>Range)continue;
                exact[lag+Range]++;
                for(int i=Math.Max(0,lag+Range-1);i<=Math.Min(2*Range,lag+Range+1);i++)votes[i]++;
            }
            var best=Enumerable.Range(0,votes.Length).OrderByDescending(i=>votes[i]).ThenByDescending(i=>exact[i]).First();
            var second=Enumerable.Range(0,votes.Length).Where(i=>Math.Abs(i-best)>3).Max(i=>votes[i]);
            if(votes[best]<4||votes[best]<visual.Length*.5||votes[best]<audio.Length*.36||
                votes[best]-second<2||second>votes[best]*.65)return null;
            return (best-Range,votes[best]);
        }
        internal static (int? offset,int hits) Estimate(string path,double duration,CancellationToken token){
            var result=Measure(path,duration,token);
            return (result.offset,result.hits);
        }
        internal static (int? offset,int hits,string report) Measure(string path,double duration,CancellationToken token){
            if(duration<4)return (null,0,"");
            using var time=CancellationTokenSource.CreateLinkedTokenSource(token);
            time.CancelAfter(TimeSpan.FromMinutes(3));
            int count=Math.Min(4,Math.Max(1,(int)Math.Floor(duration/18)));
            double span=Math.Min(24,duration/count);
            var results=new List<(int lag,int votes)>();
            for(int i=0;i<count;i++){
                double start=count==1?0:Math.Round((duration-span)*i/(count-1)*Hz)/Hz;
                var frames=Motion(path,start,span,time.Token);
                var visual=Onsets(frames,14);
                if(visual.Length<4)continue;
                var sound=ClipWave.Peaks(path,start,span,(int)Math.Round(span*Hz),time.Token);
                var audio=Onsets(sound.Select(x=>(double)x).ToArray(),1100);
                var result=Match(visual,audio);
                if(result.HasValue)results.Add(result.Value);
            }
            token.ThrowIfCancellationRequested();
            if(results.Count<Math.Min(2,count))return (null,0,"");
            if(results.Max(r=>r.lag)-results.Min(r=>r.lag)>2){
                string values=string.Join(" → ",results.Select(r=>(r.lag*1000/Hz).ToString("+0;-0;0")));
                return (null,0,"各段建议偏移不同（"+values+" ms），可能存在漂移。请分段调整，原偏移已保留。");
            }
            int lag=results.OrderBy(r=>r.lag).ElementAt(results.Count/2).lag;
            return (Math.Abs(lag)<=1?0:lag*1000/Hz,results.Sum(r=>r.votes),"");
        }
    }
}
