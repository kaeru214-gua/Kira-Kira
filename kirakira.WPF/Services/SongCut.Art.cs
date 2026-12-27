using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Globalization;
using System.Text.RegularExpressions;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static string Font(string room)
        {
            switch(room)
            {
                case "22632424": return "KaiTi";
                case "22637261": return "YouYuan";
                case "22625027": return "SimSun";
                case "30849777": return "SimHei";
                case "30858592": return "DengXian";
                default:return "Microsoft YaHei";
            }
        }
        static string Hue(string room)
        {
            if(!Themes.TryGetValue(room,out var rgb)) rgb="FB7299";
            return "&H"+rgb.Substring(4)+rgb.Substring(2,2)+rgb.Substring(0,2)+"&";
        }
        static string SafeText(string text) => Regex.Replace(text??"",@"[{}\\\r\n]"," ").Trim();
        public static string StylePath(string room,bool edit=false)
        {
            string original=Path.Combine(AppContext.BaseDirectory,"Assets","SongStyles","Default.ass");
            string local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                kirakiraVersion.ProfileName,"SongStyles","Default.ass");
            if(edit && !File.Exists(local))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(local));
                File.Copy(original,local);
            }
            return File.Exists(local)?local:original;
        }

        // Estimate the position of a face from compact, contiguous warm skin tones on animated footage.
        static double Subject(string file,out bool right)
        {
            using(var original=new Bitmap(file))
            using(var im=new Bitmap(original,240,135))
            {
                var map=new bool[240*135];
                for(int y=5;y<116;y++)
                for(int x=6;x<234;x++)
                {
                    var p=im.GetPixel(x,y);
                    map[y*240+x]=p.R>145 && p.G>95 && p.R-p.G>=5 && p.R-p.G<76 &&
                        p.R-p.B>9 && p.R-p.B<105 && Math.Abs(p.G-p.B)<44;
                }
                double best=0; right=false;
                int[] q=new int[map.Length];
                for(int i=0;i<map.Length;i++)
                {
                    if(!map[i])continue;
                    int n=1,minX=i%240,maxX=minX,minY=i/240,maxY=minY;
                    q[0]=i;map[i]=false;
                    for(int k=0;k<n;k++)
                    {
                        int v=q[k],x=v%240,y=v/240;
                        minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                        foreach(int u in new[]{v-1,v+1,v-240,v+240})
                            if(map[u]) {map[u]=false;q[n++]=u;}
                    }
                    int w=maxX-minX+1,h=maxY-minY+1;
                    if(n<28 || w<h*.55 || w>h*1.65 || w>104 || n<w*h*.24 || minY>84) continue;
                    double score=Math.Sqrt(n)*(1-Math.Abs((minX+maxX)/2-120)/250.0);
                    if(score>best){best=score;right=minX+maxX<240;}
                }
                return best;
            }
        }

        public static string Poster(string path,string room,string caption,string heading,bool right)
        {
            var ass=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Assets","SongStyles","Default.ass"));
            int side=right?3:1,x=right?1810:110;
            var title=SafeText(heading);
            var label=SafeText(caption);
            if(title.Length>23)title=Truncate(title,22)+"…";
            if(label.Length>33)label=Truncate(label,32)+"…";
            int size=Math.Min(94,Math.Max(43,1040/Math.Max(1,title.Length)));
            string line(int y,int px,string font,string color,string value) =>
                "Dialogue: 0,0:00:00.00,0:00:10.00,Song,,0,0,0,,{\\an"+side+"\\pos("+x+","+y+")\\fn"+font+@"\fs"+px+@"\1c"+color+@"\3c&H201627&\bord4\shad2\fsp2}"+value+"\n";
            return PosterHeader(ass)+
                line(884,38,"Microsoft YaHei","&HFFFFFF&",label)+
                line(997,size,Font(room),"&HFFFFFF&",title)+
                line(826,42,"Microsoft YaHei",Hue(room),"━━━━━━");
        }
        static string Truncate(string s,int len) => new StringInfo(s).SubstringByTextElements(0,Math.Min(len,new StringInfo(s).LengthInTextElements));

        static string PosterHeader(string text)
        {
            int i=text.IndexOf("Dialogue:",StringComparison.Ordinal);
            return (i < 0 ? text : text.Substring(0,i)).TrimEnd()+"\n";
        }

        static readonly SemaphoreSlim CoverGate = new SemaphoreSlim(1, 1);
        public static string MakeCover(string video,string folder,string caption,string title,string room,bool shortClip,CancellationToken token)
        {
            var existing = shortClip ? null : Core.FolderCover.Find(folder);
            if (existing != null) return existing;
            CoverGate.Wait(token);
            try
            {
                if (!shortClip && Core.FolderCover.Find(folder) is string found) return found;
                return RenderCover(video, folder, caption, title, room, shortClip, token);
            }
            finally { CoverGate.Release(); }
        }

        static string RenderCover(string video,string folder,string caption,string title,string room,bool shortClip,CancellationToken token)
        {
            string id=Guid.NewGuid().ToString("N"), bestFile=null;
            string result=Path.Combine(folder,id+".jpg");
            var files=new System.Collections.Generic.List<string>();
            double duration=MediaProbe.Probe(video)?.DurationSec??0;
            double start=shortClip || duration<=600?duration*.14:600;
            double window=Math.Min(900,Math.Max(0,duration-start-3));
            double high=-1;
            bool right=false;
            try
            {
                for(int i=0;i<8;i++)
                {
                    string name=id+i+".jpg",file=Path.Combine(folder,name);
                    files.Add(file);
                    double at=start+window*i/8;
                    try
                    {
                        Run(folder,"-ss "+at.ToString("0.00",CultureInfo.InvariantCulture)+" -skip_frame nokey -i \""+video+"\" -an -frames:v 1 -vf scale=1280:720 -q:v 2 "+name,s=>s.CopyTo(Stream.Null),token);
                        if(!File.Exists(file)) continue;
                        double score=Subject(file,out bool align);
                        if(score>high) {high=score;bestFile=name;right=align;}
                    }
                    catch(IOException) {}
                }
                if(bestFile==null) return null;
                if(high==0) Serilog.Log.Warning("未找到明确人物特征，使用候选关键帧");
                // Clip covers use the selected frame directly, without an added caption or a second JPEG encode.
                token.ThrowIfCancellationRequested();
                if (shortClip) return Core.FolderCover.PublishClip(Path.Combine(folder,bestFile));
                string ass=Path.Combine(folder,id+".ass");
                files.Add(ass);
                File.WriteAllText(ass,Poster(video,room,caption,title,right),Encoding.UTF8);
                Run(folder,"-i "+bestFile+" -vf ass="+id+".ass -frames:v 1 -q:v 2 "+id+".jpg",s=>s.CopyTo(Stream.Null),token);
                return File.Exists(result) ? Core.FolderCover.Publish(result, ".jpg") : null;
            }
            finally {File.Delete(result); foreach(var p in files) File.Delete(p);}
        }
    }
}
