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
            for(int k=tail+1;k<Math.Min(limit/4,b+12) && k-hi<=5;k++)
                if(RunAt(k))hi=k;
            int start=cue.begin,end=cue.end;
            if(lo>a || (lo>a-22 && lo>previous/4))start=Math.Max(previous,lo*4-6);
            end=Math.Min(Math.Min(limit,cue.end+32),hi*4+16);
            if(end-start<Math.Min(36,cue.end-cue.begin))return cue;
            return (start,end,cue.text);
        }
        static string[] ImageRuns(string file)
        {
            if(!File.Exists(file))return Array.Empty<string>();
            try{
                using(var src=new System.Drawing.Bitmap(file))
                using(var thumb=new System.Drawing.Bitmap(96,96)){
                    using(var g=System.Drawing.Graphics.FromImage(thumb)){
                        double scale=96d/Math.Max(src.Width,src.Height);
                        int w=(int)(src.Width*scale),h=(int)(src.Height*scale);
                        g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src,(96-w)/2,(96-h)/2,w,h);
                    }
                    var colors=new Dictionary<int,StringBuilder>();
                    // Only mask the light backdrop connected to the outer edge, keeping white interior details.
                    var globe=Path.GetFileName(file).StartsWith("04_");
                    var shell=Path.GetFileName(file).StartsWith("05_");
                    var outside=new bool[96,96];
                    var q=new Queue<int>();
                    void Visit(int x,int y){
                        if(x<0||x>=96||y<0||y>=96||outside[x,y])return;
                        var c=thumb.GetPixel(x,y);
                        if(c.A>=40){
                            // The shell already has an alpha channel. The globe has a neutral paper backdrop.
                            if(shell)return;
                            if(globe ? (c.R-c.G>16 || c.R<145) : Math.Min(c.R,Math.Min(c.G,c.B))<243)return;
                        }
                        outside[x,y]=true;q.Enqueue(y*96+x);
                    }
                    for(int i=0;i<96;i++){Visit(i,0);Visit(i,95);Visit(0,i);Visit(95,i);}
                    while(q.Count>0){
                        int i=q.Dequeue(),x=i%96,y=i/96;
                        Visit(x-1,y);Visit(x+1,y);Visit(x,y-1);Visit(x,y+1);
                    }
                    int Pixel(int x,int y){
                        if(outside[x,y])return -1;
                        var c=thumb.GetPixel(x,y);

                        return c.A<40?-1:(c.R>>5)*64+(c.G>>5)*8+(c.B>>5);
                    }
                    for(int y=0;y<96;y++)for(int x=0;x<96;){
                        int k=Pixel(x,y),start=x++;
                        while(x<96 && Pixel(x,y)==k)x++;
                        if(k<0)continue;
                        if(!colors.TryGetValue(k,out var path))colors[k]=path=new StringBuilder();
                        int a=start,b=x,t=y,u=y+1;
                        path.Append($"m {a} {t} l {b} {t} {b} {u} {a} {u} ");
                    }
                    int C(int n)=>Math.Min(255,(n&7)*36+3);
                    return colors.Select(pair=>@"\1c&H"+C(pair.Key).ToString("X2")+C(pair.Key>>3).ToString("X2")+C(pair.Key>>6).ToString("X2")+"&}"+pair.Value).ToArray();
                }
            }catch(Exception e){Serilog.Log.Warning(e,"Subtitle PNG unavailable");return Array.Empty<string>();}
        }

        string StaffLyrics(string room,List<(int begin,int end,string text)> lines,string file,CancellationToken ct)
        {
            if(lines.Count==0)return "";
            var template=StylePath(room);
            var header=File.ReadAllLines(template).TakeWhile(x=>!x.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)).ToArray();
            if(!header.Any(x=>x.StartsWith("Style: Song,")))throw new InvalidDataException("请保留 Song 字幕样式");
            var output=new StringBuilder(string.Join("\n",header)+"\n");
            bool special=Path.GetFileNameWithoutExtension(template)!="Default";
            var style=header.First(x=>x.StartsWith("Style: Song,")).Split(',');
            var glow=style.Length>5 && style[5].Length>=10?"&H"+style[5].Substring(4,6)+"&":"&HFFC764&";
            var original=special && (room=="30849777" || room=="30858592");
            var vector=Path.ChangeExtension(template,".vector");
            var shapes=new List<string>();
            if(original && File.Exists(vector)){
                foreach(var row in File.ReadLines(vector)){
                    if(!Regex.IsMatch(row,@"^[0-9A-F]{6} m [0-9mlb -]+$"))continue;
                    shapes.Add(@"\1c"+Bgr(row.Substring(0,6))+"}"+row.Substring(7));
                }
            }
            var icon=original && shapes.Count==0?ImageRuns(Path.ChangeExtension(template,".png")):Array.Empty<string>();
            string light=special && Themes.TryGetValue(room,out var rgb)?rgb:"41B7FF";
            // Lift the foreground on dark footage while keeping the original accent in the halo.
            string sung=light=="576690"?"A7BDF2":light=="7252C0"?"B399FF":light=="C93773"?"FF75AB":light=="DB7D74"?"FF9B90":light;
            var audible=singingActivity;
            var pitch=stemSource==file && stemStart==Start && stemEnd==End && singingPitch!=null
                ? singingPitch : Contour(file,ct,out audible);
            var pitches=pitch.Where(x=>x>0).OrderBy(x=>x).ToArray();
            double center=pitches.Length==0?0:pitches[pitches.Length/2];
            void Event(int layer,int a,int b,string value){
                if(b>a)output.AppendLine($"Dialogue: {layer},{Time(a)},{Time(b)},Song,,0,0,0,,{value}");
            }
            int lastEnd=0;
            for(int line=0;line<lines.Count;line++){
                var cue=lines[line];
                var limit=line+1<lines.Count?lines[line+1].begin:(End-Start)*100;
                var adjusted=Refine(cue,pitch,lastEnd,limit);
                // An unvoiced consonant or a sustained note can lose pitch while still audible.
                bool SoundBetween(int x,int y){
                    int count=0;
                    for(int tick=x/4;tick<Math.Min(audible.Length,(y+3)/4);tick++)
                        if(audible[tick] && ++count>=2)return true;
                    return false;
                }
                if(adjusted.begin>cue.begin && SoundBetween(cue.begin,adjusted.begin))adjusted.begin=cue.begin;
                // A single instrumental attack in the gap must not extend the entire line.
                if(adjusted.end<cue.end && SoundBetween(adjusted.end,cue.end)){
                    int last=Math.Min(audible.Length-1,(cue.end-1)/4);
                    while(last>=0 && !audible[last])last--;
                    adjusted.end=Math.Max(adjusted.end,Math.Min(cue.end,last*4+12));
                }
                cue=adjusted;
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
                    // Native ASS curves stay smooth at fractional rotations and different output sizes.
                    if(special)foreach(int x in new[]{left-50,right+50}){
                        bool near=x<left;
                        int angle=(near?1:-1)*(room=="30858592"?12:room=="30849777"?18:14);
                        int top=near?893:910;
                        if(original){
                            if(room=="30858592"){angle=-angle;top+=near?10:-13;}
                            if(!near)angle=angle*2/3;
                        }
                        string pose=$@"\org({x},{top+48})\frz{angle}";
                        if(original){
                            if(shapes.Count>0){
                                bool shell=room=="30858592";
                                int zoom=shell?136:94;
                                int originX=x-(shell?41:60),originY=top-(shell?0:12);
                                foreach(var shape in shapes)
                                    Event(1,a,b,$@"{{\an7\pos({originX},{originY})"+pose+$@"\p5\fscx{zoom}\fscy{zoom}\bord0\shad0\fad(80,100)"+shape);
                            }
                            foreach(var run in icon)
                                Event(1,a,b,$@"{{\an7\pos({x-48},{top})"+pose+@"\p1\bord0\shad0\fad(80,100)"+run);
                            continue;
                        }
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
                    int lastCrest=904;
                    for(int i=0;i<n;i++){
                        var word=chars[from+i];
                        if(string.IsNullOrWhiteSpace(word))continue;
                        var start=times[i];var end=times[i+1];
                        var group=pitch.Skip(start/4).Take(Math.Max(1,(end-start)/4)).Where(h=>h>0).OrderBy(h=>h).ToArray();
                        double relative=group.Length<2 || center==0?0:Math.Max(-8,Math.Min(8,Math.Log(group[group.Length/2]/center,2)*12));
                        double smooth=group.Length<2?prior*.8:.78*relative+.22*prior;
                        prior=smooth;
                        var y=951-(int)Math.Round(smooth*3.6);
                        int cx=x0+i*58+29;
                        string accent=Bgr(sung);
                        int ms=Math.Max(1,(end-start)*10);
                        int size=special && room=="22637261"?56:special && room=="22625027"?52:54;
                        int width=special && room=="22632424"?103:special && room=="30858592"?97:100;
                        string anchor=$@"\an5\pos({cx},{y})\fnMicrosoft YaHei\b1\fs{size}\fscx{width}\fsp0";
                        string face=@"\bord3.2\3c&H271C26&\shad2\4c&H140F18&";
                        // Keep the glyphs steady. The colour edge and its luminous crest follow the syllable.
                        Event(2,a,b,"{"+anchor+face+@"\1c&HFFFAFC&\fad(90,110)}"+word);
                        string Clip(int l,int r)=>$@"\clip({cx+l},830,{cx+r},1060)";
                        string Travel(int l,int r,int u,int v)=>Clip(l,r)+$@"\t(0,{ms},"+Clip(u,v)+")";
                        Event(3,start,b,"{"+anchor+@"\bord0\shad0\1c"+accent+Travel(-36,-35,-36,36)+@"\fad(0,90)}"+word);
                        Event(4,start,end,"{"+anchor+@"\bord0\shad0\blur1.5\1c&HFFFFFF&"+Travel(-47,-35,24,36)+"}"+word);
                        Event(0,start,end,"{"+anchor+@"\blur10\bord8\shad0\1c"+accent+@"\3c"+glow+$@"\fad({ms/3},{ms/2})"+"}"+word);
                        if(ms<60)continue;
                        int crest=904-(int)Math.Round(smooth*4.8);
                        int prev=i==0?crest:lastCrest;
                        lastCrest=crest;
                        string star="m 8 0 b 9 7 9 9 16 10 b 9 11 9 13 8 20 b 7 13 7 11 0 10 b 7 9 7 7 8 0";
                        // Trace sustained notes in 80 ms steps. Medians suppress single-frame octave errors.
                        int px=cx-29,py=prev;
                        for(int tick=start;tick<end;){
                            int next=Math.Min(end,tick+8);
                            int stop=Math.Min(pitch.Length,(next+3)/4);
                            var local=pitch.Skip(Math.Max(start/4,stop-4)).Take(Math.Min(4,Math.Max(0,stop-start/4)))
                                .Where(h=>h>0).OrderBy(h=>h).ToArray();
                            double tone=local.Length<2 || center<=0?smooth:
                                Math.Max(-8,Math.Min(8,12*Math.Log(local[local.Length/2]/center,2)));
                            int nx=cx-29+58*(next-start)/(end-start);
                            int ny=Math.Min(y-42,(int)Math.Round(.36*py+.64*(904-tone*5.8)));
                            string slide=$@"\an5\move({px},{py},{nx},{ny})\p1\shad0";
                            Event(5,tick,next,"{"+slide+@"\bord4\blur6\3c"+accent+@"\1c"+accent+"}"+star);
                            Event(6,tick,next,"{"+slide+@"\bord0\1c&HFFFFFF&}"+star);
                            px=nx;py=ny;tick=next;
                        }
                        lastCrest=py;
                        int trail=Math.Min(b,end+22);
                        Event(5,start,trail,$@"{{\an5\move({cx-29},{prev},{cx-40},{prev-15})\p1\shad0\bord0\1c"+accent+
                            @"\fscx45\fscy45\fad(65,180)\t(\fscx8\fscy8\frz60)}"+star);
                    }
                }
            }
            return output.ToString();
        }
    }
}
