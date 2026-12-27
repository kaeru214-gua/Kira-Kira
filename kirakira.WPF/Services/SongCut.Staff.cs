using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        // Relative pitch for visual layout only. Voiceless frames have zero weight.
        internal static double PitchAt(short[] pcm,int offset)
        {
            const int n=256,max=96;
            if(offset<0 || offset+n+max>=pcm.Length)return 0;
            double power=0;
            for(int i=0;i<n;i++){double v=pcm[offset+i];power+=v*v;}
            if(power<n*100*100)return 0;
            double sum=0,prev=1;
            for(int lag=1;lag<=max;lag++){
                double d=0;
                for(int k=offset;k<offset+n;k++){double v=pcm[k]-pcm[k+lag];d+=v*v;}
                sum+=d;
                if(sum==0)return 0;
                double val=d*lag/sum;
                if(lag>12 && prev<.21 && val>prev)return 8000d/(lag-1);
                prev=val;
            }
            return 0;
        }
        double[] Contour(string file,CancellationToken ct,out bool[] audible)
        {
            audible=Array.Empty<bool>();
            if(!File.Exists(file)||End<=Start)return Array.Empty<double>();
            try{
                using(var audio=new MemoryStream()){
                    Run(Path.GetDirectoryName(Path.GetFullPath(file)),$"-ss {Start} -i \"{Path.GetFullPath(file)}\" -t {Math.Min(1800,End-Start)} -vn -ac 1 -ar 8000 -af highpass=f=95,lowpass=f=950 -f s16le pipe:1",s=>s.CopyTo(audio),ct);
                    var samples=new short[audio.Length/2];
                    Buffer.BlockCopy(audio.GetBuffer(),0,samples,0,samples.Length*2);
                    var pitch=new double[samples.Length/320];
                    var energy=new double[pitch.Length];
                    for(int i=0;i<pitch.Length;i++){
                        ct.ThrowIfCancellationRequested();
                        pitch[i]=PitchAt(samples,320*i);
                        for(int j=i*320;j<(i+1)*320;j++)energy[i]+=(double)samples[j]*samples[j];
                    }
                    if(energy.Length>0){
                        var reference=energy.OrderBy(x=>x).ElementAt((int)(energy.Length*.95));
                        audible=energy.Select(x=>x>Math.Max(320*60*60,reference*.0063)).ToArray();
                    }
                    return pitch;
                }
            }catch(Exception ex) when(!ct.IsCancellationRequested){Serilog.Log.Warning(ex,"未能提取音高，使用平稳字幕");return Array.Empty<double>();}
        }
        internal static (int begin,int end,string text) Refine((int begin,int end,string text) cue,double[] hz,int previous,int limit)
        {
            // Keep transcript anchors in polyphonic passages. Only move across a supported vocal edge.
            bool Voiced(int i)=>i>=0 && i<hz.Length && hz[i]>=105 && hz[i]<=720;
            bool RunAt(int i)=>Voiced(i) && (Voiced(i+1)||Voiced(i+2)) && (Voiced(i+3)||Voiced(i+4));
            int a=cue.begin/4,b=cue.end/4;
            if(b-a<6 || b>hz.Length+2)return cue;
            int first=a;
            while(first<b && !RunAt(first))first++;
            if(first>=b)return cue;
            int tail=b-1;
            while(tail>first && !RunAt(tail))tail--;
            int lo=first,hi=tail;
            for(int k=first-1;k>=Math.Max(previous/4,a-22) && lo-k<=4;k--)
                if(RunAt(k))lo=k;
            for(int k=tail+1;k<Math.Min(limit/4,b+12) && k-hi<=5;k++)
                if(RunAt(k))hi=k;
            int start=cue.begin,end=cue.end;
            if(lo>a || (lo>a-22 && lo>previous/4))start=Math.Max(previous,lo*4-6);
            end=Math.Min(Math.Min(limit,cue.end+32),hi*4+16);
            if(end-start<Math.Min(36,cue.end-cue.begin))return cue;
            return (start,end,cue.text);
        }
        string StaffLyrics(string room,List<(int begin,int end,string text)> lines,string file,CancellationToken ct)
        {
            if(lines.Count==0)return "";
            var template=StylePath(room);
            var header=File.ReadAllLines(template).TakeWhile(x=>!x.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(!header.Any(x=>x.StartsWith("Style: Song,")))throw new InvalidDataException("请保留 Song 字幕样式");
            var output=new StringBuilder(string.Join("\n",header)+"\n");
            foreach(var row in lines){
                ct.ThrowIfCancellationRequested();
                if(row.end<=row.begin)continue;
                var text=SafeText(row.text);
                int ms=(row.end-row.begin)*10;
                output.AppendLine($"Dialogue: 0,{Time(row.begin)},{Time(row.end)},Song,,0,0,0,,"+
                    @"{\an2\pos(960,990)\fsp0\1c&HFFAA47&\t(0,"+ms+@",\1c&HFFFFFF&)}"+text);
            }
            return output.ToString();
        }
    }
}
