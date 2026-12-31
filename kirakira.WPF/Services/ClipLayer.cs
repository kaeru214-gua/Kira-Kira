#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace kirakira.WPF.Services
{
    // Coordinates are fractions of the video itself (letterbox bars excluded).
    internal sealed partial class ClipLayer
    {
        public string FileName="", Ass="";
        public double X=.06,Y=.08,Width=.22,Aspect=1,Start,End,Loop;
        [Newtonsoft.Json.JsonProperty(NullValueHandling=Newtonsoft.Json.NullValueHandling.Ignore)]
        public double? ToX,ToY;
        public double Fraction(double time)=>End>Start?Math.Min(1,Math.Max(0,(time-Start)/(End-Start))):0;
        public double AtX(double time)=>X+((ToX??X)-X)*Fraction(time);
        public double AtY(double time)=>Y+((ToY??Y)-Y)*Fraction(time);
        string Coordinate(double p,double? target,double start){
            if(target==null||End<=Start)return N(p);
            return "("+N(p)+"+("+N(target.Value-p)+")*clip((t+("+N(start-Start)+"))/"+N(End-Start)+",0,1))";
        }
        internal CaptionBook? Book;
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling=Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public bool SpeechBoost,LevelMix,Vertical;
        public double OriginalGain=1;
        public int OriginalDelayMs;
        internal bool Processing=>SpeechBoost||LevelMix||Vertical||OriginalGain!=1||OriginalDelayMs!=0;
        public bool Caption => Ass.Length!=0;
        public bool Visible(double time)=>time>=Start && (End<=0 || time<End);
        public ClipLayer Copy()=>(ClipLayer)MemberwiseClone();
        public override string ToString() => Book!=null?"对话字幕":Zoom?"局部放大":Path.GetFileName(FileName);
        public static string N(double v)=>v.ToString("0.######",CultureInfo.InvariantCulture);
        public double Phase(double time)=>Loop>0 ? Math.Max(0,time-Start)%Loop : 0;
        public static ClipLayer Read(string file)
        {
            var ext=Path.GetExtension(file).ToLowerInvariant();
            if(IsSound(file))return ReadSound(file);
            if(ext==".ass" || ext==".srt"){
                var script=CaptionScript.Read(file);
                if(!CaptionScript.HasLines(script))throw new InvalidDataException("没有找到带时间的字幕，请导入 ASS 或 SRT。");
                return new ClipLayer{X=0,Y=0,Width=1,FileName=file,Ass=script};
            }
            if(!new[]{".png",".jpg",".jpeg",".gif",".webp",".bmp"}.Contains(ext))
                throw new InvalidDataException("请选择图片、GIF、音频或字幕文件。");
            var meta=MediaProbe.Probe(file);
            if(meta==null || meta.Height<=0 || meta.Width<=0 || (long)meta.Width*meta.Height>40000000 ||
                !new[]{"png","mjpeg","gif","webp","bmp"}.Contains(meta.VideoCodec.ToLowerInvariant()))
                throw new InvalidDataException("无法读取图片，或图片尺寸过大。");
            return new ClipLayer{FileName=file,Aspect=(double)meta.Width/meta.Height,Loop=ext==".gif"?meta.DurationSec:0};
        }

        // Preview and export both take the GIF phase from the source clock.
        public string[] ImageArgs()=>Loop>0
            ?new[]{"-ignore_loop","1","-stream_loop","-1","-i",FileName}:new[]{"-i",FileName};

        public static void Compose(List<string> args,ClipLayer[] layers,string? dm,double start,double end,
            string scratch,List<string> cleanup,string fade="",MediaInfo? original=null,string audioFade="")
        {
            int input=0,n=0;
            var graph=new StringBuilder("[0:v:0]setpts=PTS-STARTPTS");
            foreach(var zoom in layers.Where(l=>l.Zoom&&l.Start<end&&l.End>start))
                zoom.AddZoom(graph,start,original?.Fps??0);
            if(dm!=null)graph.Append(",ass=").Append(Path.GetFileName(dm));
            foreach(var layer in layers.Where(x=>!x.Sound&&!x.Zoom&&!x.Processing&&x.Start<end && (x.End<=0 || x.End>start)).OrderBy(x=>x.Caption)){
                var enable=":enable='gte(t,"+N(Math.Max(0,layer.Start-start))+")*lt(t,"+N(Math.Min(end,layer.End>0?layer.End:end)-start)+")'";
                if(layer.Caption){
                    var path=scratch+"-"+(++n)+".ass";
                    cleanup.Add(path);
                    File.WriteAllText(path,CaptionScript.Shift(layer.Ass,layer.X,layer.Y),Encoding.UTF8);
                    if(layer.End>0)graph.Append(",split[base").Append(n).Append("][cap").Append(n).Append("];[cap").Append(n).Append("]null");
                    graph.Append(",settb=AVTB,setpts=PTS+(").Append(N(start-layer.Start))
                        .Append(")/TB,ass=").Append(Path.GetFileName(path))
                        .Append(",setpts=PTS-STARTPTS");
                    if(layer.End>0)graph.Append("[sub").Append(n).Append("];[base").Append(n).Append("][sub").Append(n).Append("]overlay=0:0").Append(enable);
                }else{
                    args.AddRange(layer.ImageArgs());
                    string id=(++input).ToString(CultureInfo.InvariantCulture);
                    graph.Append("[v").Append(id).Append("];[").Append(id).Append(":v]format=rgba");
                    if(layer.Loop>0)graph.Append(",trim=start=").Append(N(layer.Phase(start)));
                    graph.Append(",setpts=PTS-STARTPTS+").Append(N(Math.Max(0,layer.Start-start)))
                        .Append("/TB[img").Append(id).Append("];[img").Append(id).Append("][v").Append(id)
                        .Append("]scale2ref=w='max(1,round(iw*").Append(N(layer.Width)).Append("))':h=ow/mdar")
                        .Append("[s").Append(id).Append("][b").Append(id).Append("];[b").Append(id).Append("][s").Append(id)
                        .Append("]overlay=x='round(W*").Append(layer.Coordinate(layer.X,layer.ToX,start))
                        .Append(")':y='round(H*").Append(layer.Coordinate(layer.Y,layer.ToY,start)).Append(")'").Append(enable);
                }
            }
            if(layers.Any(l=>l.Vertical)){
                graph.Append(",split[art][front];[art]scale=270:480:force_original_aspect_ratio=increase,crop=270:480,setsar=1,boxblur=12:2,eq=brightness=-0.15,scale=1080:1920[back]")
                    .Append(";[front]scale=1080:1920:force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1[fit];[back][fit]overlay=(W-w)/2:(H-h)/2:shortest=1");
            }
            graph.Append(fade).Append(",format=yuv420p[composed]");
            if(NeedsMix(layers,original))Mix(graph,args,ref input,layers,original,start,end,audioFade);
            args.AddRange(new[]{"-filter_complex_threads","2","-filter_complex",graph.ToString(),"-map","[composed]"});
        }
    }

    internal static class CaptionScript
    {
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static readonly Regex Event=new Regex(@"^Dialogue:\s*",RegexOptions.IgnoreCase|RegexOptions.Multiline);
        internal static bool HasLines(string text)=>Event.IsMatch(text);
        static string[] Fields(string s)=>s.Substring(s.IndexOf(':')+1).TrimStart().Split(new[]{','},10);
        internal static string Read(string path)
        {
            if(new FileInfo(path).Length>16*1024*1024)throw new InvalidDataException("字幕文件超过 16 MB。");
            string text=File.ReadAllText(path,new UTF8Encoding(false,true)).Replace("\r","");
            if(!path.EndsWith(".srt",StringComparison.OrdinalIgnoreCase)){
                if(!Regex.IsMatch(text,@"(?im)^\[V4\+ Styles\]") || !Regex.IsMatch(text,@"(?im)^Style:"))
                    throw new InvalidDataException("请使用包含样式的 ASS 字幕文件。");
                return text;
            }
            var result=new StringBuilder(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Assets","SongStyles","Default.ass")).TrimEnd()+"\n");
            string Stamp(string raw){
                var time=TimeSpan.Parse(raw.Replace(',','.'),Inv);
                return ((int)time.TotalHours)+time.ToString(@"\:mm\:ss\.ff",Inv);
            }
            foreach(string block in Regex.Split(text.Trim(),@"\n[ \t]*\n+")){
                var m=Regex.Match(block,@"(?m)^(\d+:\d\d:\d\d[,.]\d+)\s*-->\s*(\d+:\d\d:\d\d[,.]\d+)[^\n]*\n([\s\S]+)$");
                if(!m.Success)continue;
                var words=Regex.Replace(m.Groups[3].Value,@"</?(?:b|i|u|font)(?: [^>]*)?>","",RegexOptions.IgnoreCase)
                    .Replace("{","｛").Replace("}","｝").Replace("\n",@"\N");
                result.AppendLine("Dialogue: 0,"+Stamp(m.Groups[1].Value)+","+Stamp(m.Groups[2].Value)+",Song,,0,0,0,,"+words);
            }
            return result.ToString();
        }
        // A template supplies styles, optionally the first line's leading ASS effect.
        // Never run macros, import the template's lyrics, or change the original file.
        internal static string Apply(string source,string template)
        {
            var rows=template.Split('\n');
            var styles=rows.Where(r=>r.StartsWith("Style:",StringComparison.OrdinalIgnoreCase)).Select(r=>Fields(r)[0]).ToArray();
            if(styles.Length==0 || !HasLines(source))throw new InvalidDataException("需要带样式的模板和已打轴的歌词。");
            var sample=rows.FirstOrDefault(r=>Event.IsMatch(r));
            string[] example=sample==null?Array.Empty<string>():Fields(sample);
            var style=example.Length==10 && styles.Contains(example[3])?example[3]:styles.Contains("Song")?"Song":styles[0];
            var effect=example.Length==10?Regex.Match(example[9],@"^(?:\{[^}]+\})+").Value:"";
            var header=Regex.Split(template,@"(?im)^\[Events\]")[0].TrimEnd();
            var output=new StringBuilder(header+"\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
            foreach(var row in source.Split('\n').Where(r=>Event.IsMatch(r))){
                var f=Fields(row);
                if(f.Length!=10)continue;
                f[3]=style; f[5]=f[6]=f[7]="0";
                f[9]=effect+Regex.Replace(f[9],@"\{[^}]*\}",m=>string.Concat(Regex.Matches(m.Value,@"\\(?:k[fo]?|K)\d+").Cast<Match>().Select(t=>"{"+t.Value+"}")));
                output.AppendLine("Dialogue: "+string.Join(",",f));
            }
            return output.ToString();
        }

        // Translate positions, motion paths and rotation centres in script coordinates.
        // Keep karaoke timings, colour tags and animation clocks intact.
        internal static string Shift(string text,double dx,double dy)
        {
            if(dx==0 && dy==0)return text;
            double Num(string s)=>double.TryParse(s,NumberStyles.Float,Inv,out var v)?v:0;
            double Res(string axis)=>Num(Regex.Match(text,@"(?im)^PlayRes"+axis+@":\s*(\d+)").Groups[1].Value);
            double w=Res("X"),h=Res("Y");
            if(w<=0)w=h>0?h*4/3:384;
            if(h<=0)h=w*3/4;
            var lines=text.Split('\n');
            var styles=new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in lines.Where(x=>x.StartsWith("Style:",StringComparison.OrdinalIgnoreCase))){
                var s=row.Substring(6).TrimStart().Split(',');
                if(s.Length>=23)styles[s[0]]=s;
            }
            for(int i=0;i<lines.Length;i++){
                if(!Event.IsMatch(lines[i]))continue;
                var f=Fields(lines[i]);
                if(f.Length!=10)continue;
                var body=f[9];
                bool placed=false;
                body=Regex.Replace(body,@"\\(pos|move|org|i?clip)\(([^()]*)\)",m=>{
                    string op=m.Groups[1].Value;
                    var p=m.Groups[2].Value.Split(',');
                    int count=op=="move" || op.EndsWith("clip")?4:2;
                    if(p.Length<count)return m.Value;
                    if(op=="pos"||op=="move")placed=true;
                    for(int j=0;j<count;j++)p[j]=ClipLayer.N(Num(p[j])+(j%2==0?dx*w:dy*h));
                    return "\\"+op+"("+string.Join(",",p)+")";
                });
                if(!placed){
                    if(!styles.TryGetValue(f[3],out var style))style=styles.Values.FirstOrDefault();
                    var tag=Regex.Match(body,@"\\an([1-9])");
                    int a=(int)Num(tag.Success?tag.Groups[1].Value:style?[18]??"2");
                    double Margin(int k)=>Num(f[k])>0?Num(f[k]):Num(style?[k+14]??"0");
                    double x=a%3==1?Margin(5):a%3==0?w-Margin(6):(w+Margin(5)-Margin(6))/2;
                    double y=a<=3?h-Margin(7):a<=6?h/2:Margin(7);
                    body=@"{\pos("+ClipLayer.N(x+dx*w)+","+ClipLayer.N(y+dy*h)+")}"+body;
                }
                f[9]=body; lines[i]="Dialogue: "+string.Join(",",f);
            }
            return string.Join("\n",lines);
        }
    }
}
