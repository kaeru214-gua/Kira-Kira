#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Linq;

namespace kirakira.WPF.Services
{
    // One clock and one lane assignment for both the editor and libass.
    internal sealed class LiveClipComments
    {
        internal const int Width=1920, Height=1080;
        internal readonly int Font,Pitch,Speed,Opacity;
        readonly ChatOptions settings;
        readonly string[] blocks;
        readonly HashSet<string> hidden;
        readonly Dictionary<string,double> recent=new(StringComparer.OrdinalIgnoreCase);
        readonly Queue<(string Text,double Time)> window=new();
        const int Gap=42;
        readonly double[] free;
        readonly int density;
        int credit;
        int next;
        double longest;
        internal int Bottom { get; }
        internal double Aspect { get; }
        internal readonly List<Line> Lines=new();
        internal sealed class Line
        {
            internal readonly double Start,End;
            internal readonly int Y,Travel;
            internal readonly string Text,Color;
            readonly int Speed;
            internal Line(double start,int lane,int travel,string text,string color,int speed,int pitch){
                Color=color;Speed=speed;
                Start=start;
                Travel=travel;
                End=start+travel/(double)Speed;
                Y=lane*pitch+4;
                Text=text;
            }
            internal double X(double at)=>Width-Speed*(at-Start);
        }
        internal LiveClipComments(int area,int percent,double aspect):this(new ChatOptions{Area=area,Density=percent},aspect){}
        internal LiveClipComments(ChatOptions options,double aspect){
            settings=options;
            int area=settings.Area,percent=settings.Density;
            Font=settings.Size;Pitch=Font+20;Speed=settings.Speed;Opacity=settings.Opacity;
            blocks=settings.Blocks();hidden=new HashSet<string>(settings.Hidden);
            Aspect=aspect>0?aspect:16d/9;
            Bottom=Height*Math.Min(100,Math.Max(10,area))/100;
            free=new double[Bottom/Pitch];
            density=Math.Max(1,Math.Min(100,percent));
            credit=100-density;
        }
        internal void Add(double seconds,string message)=>Append(new ClipMessage(seconds,message));
        internal void Append(ClipMessage entry){
            double seconds=entry.Time;
            string message=entry.Display;
            if(!(seconds>=0 && seconds<86400) || string.IsNullOrWhiteSpace(message) || hidden.Contains(entry.Key) ||
                (entry.Sc?settings.HideSc:settings.OnlySc) ||
                blocks.Any(w=>message.IndexOf(w,StringComparison.OrdinalIgnoreCase)>=0))return;
            if(!entry.Sc){
                if(settings.Unique){
                    while(window.Count>0&&seconds-window.Peek().Time>=5)recent.Remove(window.Dequeue().Text);
                    if(recent.ContainsKey(message))return;
                    recent[message]=seconds;window.Enqueue((message,seconds));
                }
                credit+=density;
                if(credit<100)return;
                credit-=100;
            }
            double start=Math.Floor(seconds*100)/100;
            int lane=next;
            for(int i=0;free[lane]>start;i++){
                if(i+1==free.Length)return; // No backlog: never move a comment to a later scene.
                lane=(lane+1)%free.Length;
            }
            next=(lane+1)%free.Length;
            var clean=new StringBuilder(message.Length);
            int length=0;
            foreach(char c in message){
                char ch=c switch {'{'=>'（','}'=>'）','\\'=>'＼','\u2028' or '\u2029'=>' ',_=>char.IsControl(c)?' ':c};
                clean.Append(ch);
                // One em plus a safety margin per UTF-16 code unit, including
                // wide glyphs. A common speed prevents a later line catching up.
                length+=Font+(ch<128?8:12);
            }
            // Positions are relative to frame width, while font size follows
            // frame height. Portrait sources need more horizontal clearance.
            length=(int)Math.Ceiling(length*Math.Max(1,Width/(Height*Aspect)));
            free[lane]=start+(length+Gap)/(double)Speed;
            int step=Speed/100;
            int travel=((Width+length+Gap+step-1)/step)*step;
            var line=new Line(start,lane,travel,clean.ToString(),entry.Color,Speed,Pitch);
            longest=Math.Max(longest,line.End-start);
            Lines.Add(line);
        }
        internal IEnumerable<Line> At(double time){
            int lo=0,hi=Lines.Count;
            while(lo<hi){
                int mid=(lo+hi)/2;
                if(Lines[mid].Start<=time)lo=mid+1;else hi=mid;
            }
            for(int i=lo-1;i>=0 && time-Lines[i].Start<=longest;i--)
                if(time<Lines[i].End)yield return Lines[i];
        }
        static string Stamp(double seconds)=>TimeSpan.FromMilliseconds(Math.Round(seconds*100)*10).ToString(@"h\:mm\:ss\.ff",CultureInfo.InvariantCulture);
        internal IEnumerable<string> Rows(Line[] snapshot){
            var alpha=((int)Math.Round(255*(100-Opacity)/100d)).ToString("X2");
            yield return "[Script Info]\nScriptType: v4.00+\nPlayResX: 1920\nPlayResY: 1080\nWrapStyle: 2\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\nStyle: Chat,Microsoft YaHei,"+Font+",&H"+alpha+"FFFFFF,&H00FFFFFF,&H"+alpha+"202020,&H00000000,-1,0,0,0,100,100,0,0,1,2,0,7,0,0,0,1\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text";
            foreach(var m in snapshot){
                var color=m.Color=="FFFFFF"?"":@"\c&H"+m.Color.Substring(4,2)+m.Color.Substring(2,2)+m.Color.Substring(0,2)+"&";
                yield return $@"Dialogue: 0,{Stamp(m.Start)},{Stamp(m.End)},Chat,,0,0,0,,{{{color}\q2\clip(0,0,{Width},{Bottom})\move({Width},{m.Y},{Width-m.Travel},{m.Y})}}{m.Text}";
            }
        }
    }
}
