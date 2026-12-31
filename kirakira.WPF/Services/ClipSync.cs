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
            if(duration<4)return (null,0);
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
            if(results.Count<Math.Min(2,count)||results.Max(r=>r.lag)-results.Min(r=>r.lag)>2)return (null,0);
            int lag=results.OrderBy(r=>r.lag).ElementAt(results.Count/2).lag;
            return (Math.Abs(lag)<=1?0:lag*1000/Hz,results.Sum(r=>r.votes));
        }
    }
}
