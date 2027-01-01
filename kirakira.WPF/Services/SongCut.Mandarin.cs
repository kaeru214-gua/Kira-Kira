#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace kirakira.WPF.Services {
    public sealed partial class SongCut {
        // The text always comes from the selected edition. ASR only locates the
        // performance on that timeline. All times below are relative centiseconds.
        internal static string FollowMandarin(string[] edition,string first,string[] voices,int start,
            int seconds,int? fingerprint,bool[] active,CancellationToken ct,out int[] review){
            review=Array.Empty<int>();
            if(seconds<4||seconds>1800)return first;
            var ticks=edition.Take(1000).SelectMany(r=>Stamp.Matches(r).Cast<Match>()
                .Select(m=>(at:TickOf(m),text:LyricText(r)))).OrderBy(r=>r.at)
                .GroupBy(r=>r.at).Take(500).Select(g=>g.First()).ToArray();
            int length=seconds*100;
            var lines=ticks.Select((r,i)=>(r.at,r.text,key:Clean(r.text),
                span:Math.Min(800,i+1<ticks.Length?ticks[i+1].at-r.at:450)))
                .Where(r=>r.key.Length>0&&r.key.Length<=80&&r.span>=32).ToArray();
            if(lines.Length<3)return first;
            var streams=new List<List<(int at,char phone)>>();
            foreach(var voice in voices.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().Take(12)){
                var stream=new List<(int at,char phone)>();
                foreach(Match m in Regex.Matches(voice.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)").Cast<Match>().Take(1200)){
                    int Read(int j)=>(int)(TimeSpan.Parse(m.Groups[j].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10);
                    int a=Read(1),b=Read(2);
                    var text=Sounds(Clean(m.Groups[3].Value));
                    if(text.Length<1||text.Length>110||b<=a||b-a>1600||b>length+5)continue;
                    for(int j=0;j<text.Length;j++)stream.Add((a+j*(b-a)/text.Length,text[j]));
                }
                if(stream.Count!=0)streams.Add(stream.OrderBy(p=>p.at).ToList());
            }
            if(streams.Count==0)return first;
            var phrases=lines.Select(x=>Sounds(x.key)).ToArray();
            var anchors=new List<(int row,int shift,int strength)>();
            foreach(var stream in streams){
                ct.ThrowIfCancellationRequested();
                var heard=new string(stream.Select(x=>x.phone).ToArray());
                for(int i=0;i<lines.Length;i++){
                    string term=phrases[i];
                    if(term.Length<3||term.Distinct().Count()<3)continue;
                    var matches=new Dictionary<int,int>();
                    for(int k=0;k<=term.Length-3;k++){
                        string part=term.Substring(k,3);
                        int pos=-1;
                        for(int repeat=0;repeat<12;repeat++){
                            pos=heard.IndexOf(part,pos+1,StringComparison.Ordinal);
                            if(pos<0)break;
                            int n=3;
                            while(k+n<term.Length&&pos+n<heard.Length&&term[k+n]==heard[pos+n])n++;
                            if(stream[pos+n-1].at-stream[pos].at>lines[i].span+140)continue;
                            int shift=stream[pos].at-lines[i].at-k*lines[i].span/term.Length;
                            if(!matches.TryGetValue(shift,out int best)||n>best)matches[shift]=n;
                        }
                    }
                    foreach(var pair in matches.OrderByDescending(x=>x.Value).Take(8))
                        anchors.Add((i,pair.Key,pair.Value));
                }
            }
            // One vote per line, even with repeated choruses and multiple decoders.
            if(anchors.Count<2)return first;
            var bins=new Dictionary<int,Dictionary<int,int>>();
            foreach(var p in anchors){
                int center=(int)Math.Round(p.shift/50d);
                for(int k=center-2;k<=center+2;k++){
                    if(!bins.TryGetValue(k,out var votes))bins[k]=votes=new Dictionary<int,int>();
                    if(!votes.TryGetValue(p.row,out int n)||n<p.strength)votes[p.row]=p.strength;
                }
            }
            int hint=fingerprint.GetValueOrDefault()/10;
            var modes=bins.Select(x=>(shift:x.Key*50,n:x.Value.Count,score:x.Value.Values.Sum(v=>Math.Min(7,v))))
                .Where(x=>x.n>=2&&x.score>=7&&(!fingerprint.HasValue||Math.Abs(x.shift-hint)<=350))
                .OrderByDescending(x=>x.score).ThenBy(x=>Math.Abs(x.shift-hint)).ToArray();
            if(modes.Length==0)return first;
            var top=modes[0];
            // A clip of a repeated chorus can fit two places in the song. Keep
            // only phrases common to all plausible occurrences at this moment.
            var alternatives=new List<int>();
            if(!fingerprint.HasValue){
                foreach(var mode in modes.Where(x=>Math.Abs(x.shift-top.shift)>350&&x.score>=top.score*.88)){
                    if(alternatives.All(x=>Math.Abs(x-mode.shift)>250))alternatives.Add(mode.shift);
                    if(alternatives.Count>5)return first;
                }
            }
            var stable=anchors.Where(x=>Math.Abs(x.shift-top.shift)<=130).GroupBy(x=>x.row)
                .Select(g=>g.OrderByDescending(x=>x.strength).ThenBy(x=>Math.Abs(x.shift-top.shift)).First())
                .OrderBy(x=>x.shift).ToArray();
            int origin=stable[stable.Length/2].shift;
            var existing=CuePairs(first,start);
            var fitted=new HashSet<int>();
            var result=new List<(int a,int b,string key,string raw)>();

            for(int i=0;i<lines.Length;i++){
                ct.ThrowIfCancellationRequested();
                var line=lines[i];
                int nominal=line.at+origin;
                if(nominal < -200||nominal>=length+120)continue;
                var near=stable.Where(p=>Math.Abs(lines[p.row].at-line.at)<=2200).ToArray();
                if(near.Length<2&&stable.Length>=5)
                    near=stable.Where(p=>Math.Abs(lines[p.row].at-line.at)<=3800).ToArray();
                if(near.Length<2)continue;
                int local=near[near.Length/2].shift;
                int shift=fingerprint.HasValue&&Math.Abs(local-hint)<150?(local+hint)/2:local;
                int a=line.at+shift,b=Math.Min(length,a+line.span);
                if(a< -30||b-Math.Max(a,0)<32)continue;
                a=Math.Max(a,0);
                if(alternatives.Any(delta=>!lines.Any(other=>other.key==line.key&&Math.Abs(other.at+delta-a)<150)))continue;
                if(active!=null){
                    int n=0;
                    for(int j=a/4;j<Math.Min(active.Length,b/4);j++)if(active[j])n++;
                    if(n<Math.Max(4,(b-a)/36))continue;
                }
                bool localHit=near.Any(p=>p.row==i);
                bool surrounded=near.Any(p=>p.row<i)&&near.Any(p=>p.row>i);
                int evidence=0,heard=0;
                foreach(var stream in streams){
                    var target=phrases[i];int vocal=0;
                    var d=new int[target.Length+1];
                    int lo=0,hi=stream.Count;
                    while(lo<hi){
                        int mid=(lo+hi)/2;
                        if(stream[mid].at<a-55)lo=mid+1;
                        else hi=mid;
                    }
                    for(int k=lo;k<stream.Count&&stream[k].at<=b+45;k++){
                        var sample=stream[k];
                        if(sample.at>=a&&sample.at<b)vocal++;
                        int prev=0;
                        for(int j=1;j<d.Length;j++){
                            int tmp=d[j];d[j]=sample.phone==target[j-1]?prev+1:Math.Max(d[j],d[j-1]);prev=tmp;
                        }
                    }
                    evidence=Math.Max(evidence,d[target.Length]);
                    heard=Math.Max(heard,vocal);
                }
                // At a clip boundary only the beginning of the line may be audible.
                int audible=(int)Math.Ceiling(line.key.Length*(b-a)/(double)line.span);
                bool edge=b==length&&evidence>=2&&near.Length>=3&&a>=0;
                bool bridge=surrounded&&line.key.Length<=4&&near.Any(p=>p.row==i-1&&p.strength>=5)
                    &&near.Any(p=>p.row==i+1&&p.strength>=5)
                    &&heard>=2;
                // A weak line can inherit a verified tempo between two distinct sung phrases.
                // Require voice in that interval; never extrapolate across a long silent section.
                bool agrees=near.Length>=3&&near.Count(p=>Math.Abs(p.shift-local)<=100)>=3;
                bool inVerse=surrounded||fingerprint.HasValue&&Math.Abs(local-hint)<=135&&
                    near.Any(p=>Math.Abs(p.row-i)<=3);
                bool supported=inVerse&&agrees&&heard>=Math.Min(3,line.key.Length)&&
                    (evidence>0||active!=null&&fingerprint.HasValue);
                if(!localHit&&!edge&&!bridge&&!supported&&evidence<Math.Max(2,Math.Min(4,audible/3))&&
                   !(surrounded&&evidence>=1&&line.key.Length<=5))continue;

                if(i+1<lines.Length)b=Math.Min(b,lines[i+1].at+shift);
                if(result.Count>0)a=Math.Max(a,result.Last().b);
                if(b-a<32)continue;
                if(localHit&&near.Any(p=>p.row==i&&p.strength>=5))fitted.Add(a);
                var original=existing.FirstOrDefault(x=>x.key==line.key&&Math.Abs(x.a-a)<=100&&x.a>=a&&x.b<=b);
                if(original.raw!=null){result.Add(original);continue;}
                result.Add((a,b,line.key,ClockTag(start*100+a)+line.text+"\n"+ClockTag(start*100+b)));

            }
            // Do not discard evidence outside the fitted verse or accept a net loss.
            foreach(var old in existing){
                if(result.Any(x=>x.key==old.key&&Math.Abs(x.a-old.a)<=200))continue;
                if(result.Any(x=>x.a<old.b&&x.b>old.a)){
                    // Old ASR sometimes splits a full line into two unrelated chorus fragments.
                    // Prefer the complete phrase only when it has direct local support.
                    if(result.Any(x=>fitted.Contains(x.a)&&x.a<=old.a+60&&x.b>=old.b-60))continue;
                    if(stable.Length>=5&&result.Count>existing.Count&&
                       result.Any(x=>x.key==old.key&&Math.Abs(x.a-old.a)<450))continue;
                    // Resolve the collision in this interval only. A single bad
                    // boundary should not discard other verses in the same song.
                    result.RemoveAll(x=>x.a<old.b&&x.b>old.a);
                }
                result.Add(old);
            }
            if(result.Count<=existing.Count||result.Count<2)return first;
            var merged=LimitRepeats(edition,string.Join("\n",result.OrderBy(x=>x.a).Select(x=>x.raw)),start,fingerprint,out int count);
            if(count<=existing.Count)return first;
            var kept=new HashSet<string>(CuePairs(merged,start).Select(x=>x.raw));
            var originals=new HashSet<string>(existing.Select(x=>x.raw));
            review=result.Where(x=>kept.Contains(x.raw)&&!originals.Contains(x.raw)).Select(x=>x.a).ToArray();
            return merged;
        }
    }
}

