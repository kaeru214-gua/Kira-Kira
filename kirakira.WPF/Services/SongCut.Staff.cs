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
        double[] Contour(string file,CancellationToken ct)
        {
            if(!File.Exists(file)||End<=Start)return Array.Empty<double>();
            try{
                using(var audio=new MemoryStream()){
                    Run(Path.GetDirectoryName(Path.GetFullPath(file)),$"-ss {Start} -i \"{Path.GetFullPath(file)}\" -t {Math.Min(1800,End-Start)} -vn -ac 1 -ar 8000 -af highpass=f=95,lowpass=f=950 -f s16le pipe:1",s=>s.CopyTo(audio),ct);
                    var samples=new short[audio.Length/2];
                    Buffer.BlockCopy(audio.GetBuffer(),0,samples,0,samples.Length*2);
                    var pitch=new double[samples.Length/320];
                    for(int i=0;i<pitch.Length;i++){
                        ct.ThrowIfCancellationRequested();
                        pitch[i]=PitchAt(samples,320*i);
                    }
                    return pitch;
                }
            }catch(Exception ex) when(!ct.IsCancellationRequested){Serilog.Log.Warning(ex,"未能提取音高，使用平稳字幕");return Array.Empty<double>();}
        }
        static string Bgr(string rgb)=>"&H"+rgb.Substring(4,2)+rgb.Substring(2,2)+rgb.Substring(0,2)+"&";
        static string Oval(int x,int y,int a,int b){
            int u=(int)Math.Round(.5523*a),v=(int)Math.Round(.5523*b);
            return $"m {x-a} {y} b {x-a} {y-v} {x-u} {y-b} {x} {y-b} {x+u} {y-b} {x+a} {y-v} {x+a} {y} {x+a} {y+v} {x+u} {y+b} {x} {y+b} {x-u} {y+b} {x-a} {y+v} {x-a} {y}";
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
            for(int k=tail+1;k<Math.Min(limit/4,b+45) && k-hi<=5;k++)
                if(RunAt(k))hi=k;
            int start=cue.begin,end=cue.end;
            if(lo>a || (lo>a-22 && lo>previous/4))start=Math.Max(previous,lo*4-6);
            if(hi<b+44 || hi>=limit/4-1)end=Math.Min(limit,hi*4+26);
            if(end-start<Math.Min(36,cue.end-cue.begin))return cue;
            return (start,end,cue.text);
        }
        string StaffLyrics(string room,List<(int begin,int end,string text)> lines,string file,CancellationToken ct)
        {
            if(lines.Count==0)return "";
            var header=File.ReadAllLines(StylePath(room)).TakeWhile(x=>!x.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(!header.Any(x=>x.StartsWith("Style: Song,")))throw new InvalidDataException("请保留 Song 字幕样式");
            var output=new StringBuilder(string.Join("\n",header)+"\n");
            var special=Themes.TryGetValue(room,out var accent);
            if(!special)accent="55BCFF";
            string light=room=="22632424"?"FFB2A5":room=="22637261"?"FFAACD":room=="22625027"?"AEC9FF":room=="30849777"?"FF7BA8":special?"BEAAFF":"64C7FF";
            var pitch=Contour(file,ct);
            var pitches=pitch.Where(x=>x>0).OrderBy(x=>x).ToArray();
            double center=pitches.Length==0?0:pitches[pitches.Length/2];
            void Event(int layer,int a,int b,string value){
                if(b>a)output.AppendLine($"Dialogue: {layer},{Time(a)},{Time(b)},Song,,0,0,0,,{value}");
            }
            int lastEnd=0;
            for(int line=0;line<lines.Count;line++){
                var cue=lines[line];
                var limit=line+1<lines.Count?lines[line+1].begin:(End-Start)*100;
                cue=Refine(cue,pitch,lastEnd,limit);
                lastEnd=cue.end;
                ct.ThrowIfCancellationRequested();
                var chars=new List<string>();
                var it=StringInfo.GetTextElementEnumerator(SafeText(cue.text));
                while(it.MoveNext())chars.Add(it.GetTextElement());
                if(chars.Count==0)continue;
                int duration=cue.end-cue.begin;
                int parts=(chars.Count+20)/21;
                for(int part=0;part<parts;part++){
                    int from=part*chars.Count/parts,to=(part+1)*chars.Count/parts;
                    int a=cue.begin+duration*from/chars.Count,b=cue.begin+duration*to/chars.Count;
                    if(b<=a)continue;
                    int n=to-from,left=special?147:58,right=left+Math.Max(380,n*58+32);
                    int x0=left+16+(right-left-32-n*58)/2;
                    var staff=new StringBuilder();
                    for(int j=0;j<5;j++){
                        int y=905+j*23;
                        staff.Append($"m {left} {y} l {right} {y} {right} {y+2} {left} {y+2} ");
                    }
                    Event(0,a,b,@"{\an7\pos(0,0)\p1\shad0\bord1\3c&H251626&\1c"+Bgr(light)+@"\alpha&H52&\fad(60,80)}"+staff);
                    if(special)foreach(int x in new[]{left-50,right+50}){
                        bool near=x<left;
                        int angle=(near?1:-1)*(room=="30858592"?8:14);
                        int top=near?893:910;
                        string pose=@"\\org("+x+","+(top+48)+@")\\frz"+angle;
                        void Draw(string color,string path,int outline=0){
                            Event(1,a,b,@"{\an7\pos("+ (x-48)+","+top+")"+pose+@"\p1\shad0\bord"+outline+@"\3c&H342236&\1c"+Bgr(color)+@"\fad(60,80)}"+path);
                        }
                        const string white="FFFAF6",ink="302B47";
                        void Eyes(int y){Draw(ink,Oval(40,y,2,3)+" "+Oval(56,y,2,3));Draw("F596A5",Oval(35,y+5,3,2)+" "+Oval(61,y+5,3,2));}
                        switch(room){
                            case "22632424":
                                Draw("FF6668","m 48 21 b 39 6 29 -4 24 2 b 18 10 38 18 48 21 m 48 21 b 56 5 68 -4 72 2 b 78 10 57 19 48 21",1);
                                Draw("FFDF58","m 48 19 b 53 18 59 38 65 39 b 94 41 94 47 74 64 b 73 70 85 97 63 86 l 48 80 31 88 b 15 92 24 70 22 64 b 1 47 3 41 31 39 b 36 39 42 18 48 19",3);
                                Draw("613931",Oval(42,41,2,5)+" "+Oval(54,41,2,5));Draw(white,Oval(48,49,2,2));break;
                            case "22637261":
                                Draw("FFB3C9","m 27 27 l 3 17 7 33 2 46 8 61 3 75 26 64 m 69 27 l 93 17 89 34 94 46 88 62 93 75 70 64",2);
                                Draw(white,"m 33 86 l 40 60 56 60 63 86 z",2);
                                Draw("FFEBED","m 6 25 l 29 41 6 35 m 6 54 l 26 47 6 68 m 90 25 l 67 41 90 35 m 90 54 l 70 47 90 68");
                                Draw("FFB4CD","m 48 12 b 5 12 9 72 34 68 b 45 62 51 62 62 68 b 87 72 91 12 48 12",2);Draw(white,Oval(48,41,19,18),1);Eyes(41);Draw("EA7988","m 45 44 l 48 45 51 44 48 47");
                                Draw("FF8758","m 49 61 l 39 72 44 74 48 66 54 74 58 72",1);break;
                            case "22625027":
                                Draw("6474A1","m 20 46 l 76 46 48 92 z",3);
                                Draw(ink,"m 34 55 l 56 75 57 73 36 53 m 61 55 l 40 74 39 72 59 53");
                                Draw("9EC6F1",Oval(30,20,10,10),2);Draw("475988",Oval(68,21,11,10),2);
                                Draw(white,"m 13 48 b 12 36 24 36 24 29 b 26 4 69 6 71 31 b 71 36 89 39 82 53 b 78 64 66 59 61 57 b 54 65 42 64 34 57 b 20 63 11 57 13 48",3);
                                Eyes(33);Draw(ink,"m 43 39 b 44 43 47 42 48 40 b 50 43 53 42 54 39 b 53 45 50 44 48 42 b 45 44 43 43 43 39 m 65 44 l 64 50 66 50 67 44 m 70 44 l 69 50 71 50 72 44 m 75 44 l 74 50 76 50 77 44");
                                Draw(ink,"m 41 61 l 56 76 58 74 43 59 m 53 60 l 39 74 41 76 55 62");
                                Draw("465885",Oval(74,18,6,4));
                                for(int j=0;j<5;j++)Draw("DFEDFF",Oval(24+(int)(8*Math.Sin(j*1.257)),47+(int)(8*Math.Cos(j*1.257)),5,5),1);
                                Draw("9BBBF3",Oval(24,47,4,4));break;
                            case "30858592":
                                Draw("45517C","m 8 54 b 6 43 12 34 19 28 b 35 -19 61 13 61 26 b 85 27 92 69 84 80 b 73 96 26 88 19 69 z",3);
                                Draw("D6E3FF","m 24 26 b 31 6 39 6 50 19 l 24 26");
                                Draw(white,"m 17 47 b 23 31 40 27 60 31 b 70 34 64 41 59 45 b 65 49 58 76 71 80 b 35 86 20 66 17 47",1);
                                Draw("F7F5ED","m 18 36 b 30 25 51 22 55 29 b 42 28 29 31 18 36");
                                Draw(ink,Oval(47,25,2,2)+" "+Oval(52,26,2,2)+" "+Oval(26,61,2,2)+" "+Oval(30,66,2,2)+" m 44 63 l 53 63 49 68");
                                Draw("B7DFF5","m 48 42 l 36 36 37 48 48 44 57 49 57 37",1);Eyes(55);
                                Draw("798EC4",Oval(77,65,5,10));break;
                            default:
                                Draw("FA87A6","m 39 88 l 44 71 55 71 63 88 z",2);
                                Draw("E76688",Oval(44,44,32,32),3);Draw("FFE3EA",Oval(44,44,26,26));
                                Draw("DE6082",Oval(44,44,20,20));Draw(white,Oval(44,44,17,17));
                                Draw("FF92AE","m 40 4 b 100 4 107 88 44 84 b 25 83 16 75 9 67 l 15 61 b 48 96 98 53 68 23 b 60 15 49 12 40 12 z",2);
                                Draw("E76B8D",Oval(56,31,5,5));Eyes(46);Draw("AD526B","m 41 50 l 50 50 46 55");Draw(white,"m 45 7 b 73 8 86 31 84 44 b 80 24 66 12 45 10 m 17 69 b 30 83 60 83 74 67 b 59 79 32 78 17 69");break;
                        }
                    }
                    var times=new int[n+1];times[0]=a;times[n]=b;
                    for(int i=1;i<n;i++){
                        var mid=a+(b-a)*i/n;
                        int radius=Math.Min(9,(b-a)/(3*n));
                        var pause=Enumerable.Range(Math.Max(0,(mid-radius)/4),1+radius/2)
                            .Where(k=>k<pitch.Length && pitch[k]==0 && Math.Abs(k*4-mid)<=radius)
                            .OrderBy(k=>Math.Abs(k*4-mid)).FirstOrDefault();
                        times[i]=pause>0?pause*4:mid;
                    }
                    double prior=0;
                    for(int i=0;i<n;i++){
                        var word=chars[from+i];
                        if(string.IsNullOrWhiteSpace(word))continue;
                        var start=times[i];var end=times[i+1];
                        var group=pitch.Skip(start/4).Take(Math.Max(1,(end-start)/4)).Where(h=>h>0).OrderBy(h=>h).ToArray();
                        double relative=group.Length<2 || center==0?0:Math.Max(-4,Math.Min(4,Math.Log(group[group.Length/2]/center,2)*8));
                        double smooth=group.Length<2?0:.65*relative+.35*prior;
                        prior=smooth;
                        var y=951-(int)Math.Round(smooth*10);
                        int t=(start-a)*10,len=Math.Max(20,(end-start)*10);
                        int pop=group.Length<2?100:110;
                        var tag=@"{\an5\pos("+(x0+i*58+29)+","+y+@")\fsp0\bord4\3c&H261A22&\shad1\4c&H140F18&\1c&HFFFFFF&\2c&HFFFFFF&\fad(55,75)\t("+t+","+(t+len)+@",\1c"+Bgr(light)+@")\t("+t+","+(t+len/3)+@",\fscx"+pop+@"\fscy"+pop+@")\t("+(t+len/3)+","+(t+len)+@",\fscx100\fscy100)}";
                        Event(2,a,b,tag+word);
                    }
                }
            }
            return output.ToString();
        }
    }
}
