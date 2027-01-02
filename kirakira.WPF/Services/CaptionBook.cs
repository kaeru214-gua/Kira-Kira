#nullable enable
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
    // A book is replaced, never mutated after it is attached to a layer. Undo and
    // queued exports can therefore hold the same snapshot without losing edits.
    internal sealed partial class CaptionBook
    {
        internal const string Id=":dialogue:";
        internal sealed class Cue
        {
            public double Start,End;
            public string Text="",Speaker="";
            public string Ink="";
            public int Effect;
            public int[]? GlyphEndsMs;
            [Newtonsoft.Json.JsonIgnore] public string Alternative="";
            public int Color;
            internal Cue Copy()=> (Cue)MemberwiseClone();
            public override string ToString()=>(Speaker.Length>0?Speaker+"  ·  ":"")+Text.Replace('\n',' ');
        }
        public Cue[] Lines=Array.Empty<Cue>();
        internal string VoiceStatus="";
        public string Font="Microsoft YaHei",BaseInk="FFFFFF";
        public int Outline=-1;
        public int Size=54,Style;
        public bool Highlight,Names,Colors=true;
        internal CaptionBook Copy()=>new(){Font=Font,BaseInk=BaseInk,Outline=Outline,Size=Size,Style=Style,Highlight=Highlight,Names=Names,Colors=Colors,
            Lines=Lines.Select(c=>c.Copy()).ToArray()};
        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string Time(double value){
            var t=TimeSpan.FromMilliseconds(Math.Round(value*100)*10);
            return ((int)t.TotalHours)+t.ToString(@"\:mm\:ss\.ff",Inv);
        }
        internal void Validate(){
            if(string.IsNullOrWhiteSpace(Font)||Font.Length>100||Font.Any(c=>char.IsControl(c)||",{}\\".Contains(c))||
                BaseInk==null||!Regex.IsMatch(BaseInk,@"\A[0-9A-F]{6}\z")||Outline< -1||Outline>10)
                throw new InvalidDataException("字幕字体、颜色或描边无效。");
            if(Size<30||Size>90||Style<0||Style>2||Lines==null||Lines.Length<1||Lines.Length>5000||
                Lines.Any(c=>c==null||!(c.Start>=0&&c.End-c.Start>=.00999&&c.End<86400)||
                string.IsNullOrWhiteSpace(c.Text)||c.Text.Length>600||c.Speaker==null||c.Speaker.Length>32||c.Color<0||c.Color>=Palette.Length||
                c.Effect<0||c.Effect>2||c.Ink==null||c.Ink.Length!=0&&!Regex.IsMatch(c.Ink,@"\A[0-9A-F]{6}\z")))
                throw new InvalidDataException("请检查字幕时间和内容。每句最多 600 字，每轨最多 5000 句。");
        }
        internal static CaptionBook Import(string ass){
            var cues=new List<Cue>();
            bool showNames=ass.Contains("; KiraKira: speaker prefixes");
            foreach(var row in ass.Split('\n')){
                if(!row.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
                var f=row.Split(new[]{','},10);
                if(f.Length!=10||!TimeSpan.TryParse(f[1],Inv,out var a)||!TimeSpan.TryParse(f[2],Inv,out var b)||b<=a||
                    Regex.IsMatch(f[9],@"\\p[1-9]"))continue;
                var text=Regex.Replace(f[9],@"\{[^}]*\}","",RegexOptions.None,TimeSpan.FromMilliseconds(200))
                    .Replace(@"\N","\n").Replace(@"\n","\n").Replace(@"\h"," ").Trim();
                var speaker=f[4].Trim();
                if(showNames && speaker.Length>0 && text.StartsWith(speaker+"  ",StringComparison.Ordinal))
                    text=text.Substring(speaker.Length+2);
                if(text.Length>0)cues.Add(new Cue{Start=a.TotalSeconds,End=b.TotalSeconds,Text=text,Speaker=speaker});
            }
            if(cues.Count==0)throw new InvalidDataException("未找到可编辑的字幕文字。");
            var book=new CaptionBook{Names=showNames,Lines=cues.OrderBy(c=>c.Start).ToArray()};
            book.Validate();return book;
        }
        internal static Func<string,string> DictionaryRule(string rules){
            var table=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string line in rules.Replace("\r","").Split('\n')){
                if(string.IsNullOrWhiteSpace(line))continue;
                var parts=line.Split(new[]{'='},2);
                if(parts.Length!=2||parts.Any(s=>s.Trim().Length==0||s.Length>80))
                    throw new InvalidDataException("词库每行写一组，例如 家然=嘉然。");
                table[parts[0].Trim()]=parts[1].Trim();
            }
            if(table.Count==0)return s=>s;
            var regex=new Regex(string.Join("|",table.Keys.OrderByDescending(x=>x.Length).Select(Regex.Escape)),
                RegexOptions.None,TimeSpan.FromMilliseconds(250));
            return s=>regex.Replace(s,m=>table[m.Value]);
        }
        internal static CaptionBook Recognize(string path,double from,double until,string rules,bool identify,
            CancellationToken token,Action<int,int> report)=>RecognizeWithReview(path,from,until,rules,identify,token,report,false);
        internal static CaptionBook RecognizeWithReview(string path,double from,double until,string rules,bool identify,
            CancellationToken token,Action<int,int> report,bool review,Action? grouping=null){
            var replace=DictionaryRule(rules);
            var all=new List<Cue>();
            int first=(int)Math.Floor(from),last=(int)Math.Ceiling(until);
            for(int start=first;start<last;start+=90){
                token.ThrowIfCancellationRequested();
                int end=last-start<=91?last:start+90;
                double begin=Math.Max(start,from),finish=Math.Min(until,end);
                double lead=begin-start;
                var weak=review?new Dictionary<int,double>():null;
                var audio=new SongCut{Start=start,End=end};
                var raw=audio.RecognizeVocal(path,token,"auto",false,clipFrom:begin,clipUntil:finish,weak:weak);
                var batch=new List<Cue>();
                foreach(Match m in Regex.Matches(raw.Replace("\r","").Trim(),@"(?m)^(\d+:\d\d:\d\d[,.]\d+)\s*-->\s*(\d+:\d\d:\d\d[,.]\d+)[^\n]*\n([\s\S]*?)(?=\n\s*\n|\z)")){
                    if(!TimeSpan.TryParse(m.Groups[1].Value.Replace(',','.'),Inv,out var a)||
                       !TimeSpan.TryParse(m.Groups[2].Value.Replace(',','.'),Inv,out var b))continue;
                    var text=replace(SongCut.SimplifyChinese(m.Groups[3].Value.Trim()));
                    if(text.Length==0||text.Contains("Amara.org")||!text.Any(char.IsLetterOrDigit))continue;
                    audio.SpeechTimes.TryGetValue((int)Math.Round(a.TotalMilliseconds),out var ends);
                    if(text!=SongCut.SimplifyChinese(m.Groups[3].Value.Trim())||ends?.Length!=text.Length)ends=null;
                    batch.Add(new Cue{Start=lead+a.TotalSeconds,End=lead+b.TotalSeconds,Text=text,GlyphEndsMs=ends});
                }
                if(weak!=null&&weak.Count>0){
                    int Offset(Cue cue)=>(int)Math.Round((cue.Start-lead)*1000);
                    foreach(var cue in batch.Where(c=>weak.ContainsKey(Offset(c))&&c.End-c.Start>=1&&c.End-c.Start<=18)
                        .OrderBy(c=>weak[Offset(c)]).Take(2)){
                        token.ThrowIfCancellationRequested();
                        try{
                            var retry=new SongCut{Start=start,End=end}.RecognizeVocal(path,token,"auto",true,
                                band:!ModelDepot.Installed(1),clipFrom:start+cue.Start,clipUntil:Math.Min(finish,start+cue.End),secondPass:true);
                            var text=string.Join(" ",Regex.Split(retry.Trim(),@"\r?\n\r?\n").Select(s=>string.Join("",s.Split('\n').Skip(2)).Trim()));
                            var alt=replace(SongCut.SimplifyChinese(text)).Trim();
                            if(alt.Length<=600&&alt.Any(char.IsLetterOrDigit)&&!alt.Contains("Amara.org")&&alt!=cue.Text)cue.Alternative=alt;
                        }catch(IOException ex){Serilog.Log.Debug(ex,"复听未完成，保留原句");}
                    }
                }
                foreach(var c in batch){
                    c.Start=Math.Max(0,start+c.Start-from);
                    c.End=Math.Min(Math.Min(end,until),start+c.End)-from;
                    if(c.End-c.Start>=.05)all.Add(c);
                }
                report(end-first,last-first);
                if(end==last)break;
            }
            token.ThrowIfCancellationRequested();
            if(all.Count==0)throw new InvalidDataException("没听清这段对话。可以重新选段或手动加一句。");
            var result=new CaptionBook{Lines=all.OrderBy(c=>c.Start).ToArray()};
            if(identify){
                grouping?.Invoke();
                using var priority=VideoCompressService.Recognition(token);
                result.VoiceStatus=SpeakerLibrary.Identify(path,from,result.Lines,true,token);
                token.ThrowIfCancellationRequested();
            }
            result.Lines=JoinFragments(result.Lines,identify);
            result.Validate();return result;
        }

        internal static Cue[] JoinFragments(Cue[] lines,bool grouped){
            var kept=new List<Cue>();
            foreach(var line in lines){
                var last=kept.LastOrDefault();
                if(last!=null && (!grouped || line.Speaker.Length>0 && last.Speaker==line.Speaker) &&
                    last.Alternative=="" && line.Alternative=="" && line.Start>=last.End && line.Start-last.End<=.18 &&
                    line.End-last.Start<=5.8 && line.Text.Length+last.Text.Length<=22 &&
                    (line.Text.Length<=4||last.Text.Length<=3) &&
                    Regex.IsMatch(last.Text,@"[\u3400-\u9fff]$") && Regex.IsMatch(line.Text,@"^[\u3400-\u9fff]")){
                    int shift=(int)Math.Round((line.Start-last.Start)*1000);
                    last.GlyphEndsMs=last.GlyphEndsMs!=null&&line.GlyphEndsMs!=null?
                        last.GlyphEndsMs.Concat(line.GlyphEndsMs.Select(t=>t+shift)).ToArray():null;
                    last.Text+=line.Text;last.End=line.End;
                }else kept.Add(line.Copy());
            }
            return kept.ToArray();
        }

        // Palette values are in ASS BGR order.
        static readonly string[] Palette={"FFFFFF","FFFFFF","BCA3FF","FFE190","A3E3FF","B0F6AB","FFD3DD"};
        static string Clean(string value)=>value.Replace("\\","＼").Replace("{","｛").Replace("}","｝").Replace("\r","").Replace('\0',' ');
        internal static string Paint(string text,int duration,bool highlight,int skip,int[]? boundaries){
            text=Clean(text);
            if(!highlight)return text.Replace("\n",@"\N");
            var split=StringInfo.ParseCombiningCharacters(text);
            int prev=0;
            bool timed=boundaries!=null && boundaries.Length==text.Length && boundaries.Length>0 &&
                boundaries[0]>=0 && boundaries[boundaries.Length-1]<=duration*10+10 &&
                boundaries.SequenceEqual(boundaries.OrderBy(x=>x));
            var result=new StringBuilder();
            for(int i=0;i<split.Length;i++){
                int stop=i+1<split.Length?split[i+1]:text.Length;
                int t=timed && stop<text.Length?Math.Min(duration,(int)Math.Round(boundaries![stop-1]/10d)):
                    (int)Math.Round(duration*(i+1d)/split.Length);
                int delta=t-prev;prev=t;
                int elapsed=Math.Min(skip,delta);
                skip-=elapsed;delta-=elapsed;
                var glyph=text.Substring(split[i],(i+1<split.Length?split[i+1]:text.Length)-split[i]);
                result.Append(@"{\kf").Append(delta).Append("}").Append(glyph=="\n"?@"\N":glyph);
            }
            return result.ToString();
        }
        internal string Ass(){
            Validate();
            return RenderAss(Lines.Select(c=>(c,c.Start,c.End,0)),false);
        }
        string RenderAss(IEnumerable<(Cue cue,double start,double end,int skip)> events,bool standalone){
            var ass=new StringBuilder("[Script Info]\nScriptType: v4.00+\nPlayResX: 1920\nPlayResY: 1080\nWrapStyle: 0\nScaledBorderAndShadow: yes\n[V4+ Styles]\nFormat: Name,Fontname,Fontsize,PrimaryColour,SecondaryColour,OutlineColour,BackColour,Bold,Italic,Underline,StrikeOut,ScaleX,ScaleY,Spacing,Angle,BorderStyle,Outline,Shadow,Alignment,MarginL,MarginR,MarginV,Encoding\n");
            if(standalone&&Names)ass.Insert("[Script Info]\n".Length,"; KiraKira: speaker prefixes\n");
            var border=Outline<0?(Style==1?8:Style==2?6:3):Outline;
            ass.Append("Style: Talk,").Append(Font).Append(",").Append(Size)
                .Append(",&H00FFFFFF,&H00323232,").Append(Style==1?"&H411F191B":"&H001F191B")
                .Append(",&H80161016,-1,0,0,0,100,100,0,0,").Append(Style==1?"3,":"1,").Append(border).Append(Style==1?",0":Style==2?",3":",1")
                .Append(",2,65,65,84,1\n[Events]\nFormat: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text\n");
            var voices=new Dictionary<string,int>{{"嘉然",2},{"乃琳",3},{"贝拉",6}};
            int ColorIndex(Cue c){
                int index=c.Color;
                if(index==0&&c.Speaker.Length>0&&!voices.TryGetValue(c.Speaker,out index))
                    voices[c.Speaker]=index=2+(voices.Count%5);
                return index;
            }
            // Resolve colours in track order even when exporting only the final scenes.
            foreach(var row in Lines)ColorIndex(row);
            foreach(var (c,start,end,skip) in events){
                var color=Colors&&ColorIndex(c)!=0?Palette[ColorIndex(c)]:BaseInk.Substring(4)+BaseInk.Substring(2,2)+BaseInk.Substring(0,2);
                if(Colors&&c.Color==0&&c.Ink.Length==6)color=c.Ink.Substring(4)+c.Ink.Substring(2,2)+c.Ink.Substring(0,2);
                string name=Clean(c.Speaker).Replace("\n"," ").Replace(',','，');
                ass.Append("Dialogue: 0,").Append(Time(start)).Append(",").Append(Time(end)).Append(",Talk,")
                    .Append(standalone&&!Names?"":name).Append(",0,0,0,,");
                if(c.Effect==1)ass.Append(@"{\b1\bord5\shad1}");
                else if(c.Effect==2)ass.Append(@"{\b1\bord3\shad5}");
                if(Names&&name.Length>0)ass.Append(@"{\1c&H").Append(color).Append("&}").Append(name).Append("  ");
                if(Highlight)ass.Append(@"{\1c&H").Append(color=="FFFFFF"?"68DCFF":color).Append(@"&\2c&HE1E1E1&}");
                else ass.Append(@"{\1c&H").Append(color).Append("&}");
                ass.AppendLine(Paint(c.Text,(int)Math.Round(c.End*100)-(int)Math.Round(c.Start*100),Highlight,skip,c.GlyphEndsMs));
                if(standalone && ass.Length>16*1024*1024)
                    throw new InvalidDataException("字幕文件超过 16 MB，请分段导出。");
            }
            return ass.ToString();
        }
    }
}
