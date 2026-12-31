#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace kirakira.WPF.Services
{
    internal sealed partial class CaptionBook
    {
        static string SrtTime(double value){
            var t=TimeSpan.FromMilliseconds(Math.Round(value*1000));
            return ((int)t.TotalHours).ToString("00",Inv)+t.ToString(@"\:mm\:ss\,fff",Inv);
        }

        internal string ExportText(ClipLayer layer,(double Start,double End)[] cuts,bool styled){
            Validate();
            if(cuts.Length==0||cuts.Length>500)throw new InvalidDataException("请选择 1 到 500 个片段。");
            // Advance by whole cuts, including silent sections. Never sort the edit list by source time.
            var events=new List<(Cue cue,double start,double end,int skip)>();
            double position=0;
            int unit=styled?100:1000;
            var lines=Lines.OrderBy(c=>c.Start).ToArray();
            foreach(var cut in cuts){
                var length=cut.End-cut.Start;
                if(!(cut.Start>=0 && length>0 && position+length<86400))
                    throw new InvalidDataException("请检查片段时间，字幕总时长须小于 24 小时。");
                double limit=layer.End>0?Math.Min(cut.End,layer.End):cut.End;
                foreach(var line in lines){
                    double source=layer.Start+line.Start;
                    if(source>=limit)break;
                    double a=Math.Max(source,cut.Start),b=Math.Min(layer.Start+line.End,limit);
                    if(b<=a)continue;
                    double begin=Math.Round((position+(a-cut.Start))*unit)/unit;
                    double end=Math.Round((position+(b-cut.Start))*unit)/unit;
                    if(end<=begin)continue;
                    if(events.Count==5000)throw new InvalidDataException("超过 5000 句，请分段导出。");
                    events.Add((line,begin,end,(int)Math.Round((a-source)*100)));
                }
                position+=length;
            }
            if(events.Count==0)throw new InvalidDataException("所选范围没有可显示的字幕，请检查选段和字幕轨时长。");
            string text;
            if(styled){
                text=CaptionScript.Shift(RenderAss(events,true),layer.X,layer.Y);
            }else{
                var srt=new StringBuilder();
                int n=0;
                foreach(var (cue,start,end,_) in events){
                    srt.AppendLine((++n).ToString(Inv));
                    srt.Append(SrtTime(start)).Append(" --> ").AppendLine(SrtTime(end));
                    if(Names&&cue.Speaker.Length>0)srt.Append(cue.Speaker.Replace('\n',' ').Replace('\r',' ')).Append("  ");
                    // Empty lines delimit SRT blocks, so collapse blank paragraphs within a cue.
                    string words=Regex.Replace(cue.Text.Replace("\r","").Trim(),@"\n(?:[ \t]*\n)+","\n");
                    srt.AppendLine(words.Replace("\n","\r\n")).AppendLine();
                }
                text=srt.ToString();
            }
            if(Encoding.UTF8.GetByteCount(text)>16*1024*1024)
                throw new InvalidDataException("字幕文件超过 16 MB，请分段导出。");
            return text;
        }
    }
}
