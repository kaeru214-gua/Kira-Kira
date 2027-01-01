#nullable disable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace kirakira.WPF.Services {
    public sealed partial class SongCut {
        internal readonly List<string> MissingLines=new List<string>();
        static int TickOf(Match m)=>(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*100+
            int.Parse(m.Groups[3].Value.PadRight(3,'0'))/10;
        static string ClockTag(int t)=>$"[{t/6000:00}:{t/100%60:00}.{t%100:00}]";
        static List<(int a,int b,string key,string raw)> CuePairs(string track,int start){
            var list=new List<(int,int,string,string)>();
            var rows=track.Split('\n');
            for(int i=0;i+1<rows.Length;i+=2){
                var a=Stamp.Match(rows[i]);var b=Stamp.Match(rows[i+1]);if(!a.Success||!b.Success)continue;
                list.Add((TickOf(a)-start*100,TickOf(b)-start*100,Clean(LyricText(rows[i])),rows[i]+"\n"+rows[i+1]));
            }
            return list;
        }
        static IEnumerable<string> EditionRows(string[] source){
            foreach(var row in source.Take(1000)){
                var text=LyricText(row);
                if(text.Length>0)for(int i=0;i<Math.Max(1,Stamp.Matches(row).Count);i++)yield return text;
            }
        }
        void FindMissing(string[] source){
            MissingLines.Clear();
            var used=Rows.GroupBy(x=>Clean(x.text)).ToDictionary(g=>g.Key,g=>g.Count());
            foreach(var line in EditionRows(source)){
                var key=Clean(line);
                if(used.TryGetValue(key,out int count)&&count>0)used[key]--;
                else MissingLines.Add(line);
            }
        }

        // Clock data only bounds a search. Require independent characters, including
        // a contiguous run, then trim to the observed syllables. No filling by clock.
        internal static string RefineLocal(string[] candidate,string first,string[] voices,int start,int seconds,
                int? trustedOrigin,CancellationToken ct,out int added){
            added=0;
            if(seconds<=0||seconds>1800)return first;
            var track=CuePairs(first,start);
            var source=candidate.Take(1000).SelectMany(r=>Stamp.Matches(r).Cast<Match>()
                .Select(m=>(at:TickOf(m),line:LyricText(r)))).Where(r=>r.line.Length>0).OrderBy(r=>r.at)
                .GroupBy(r=>r.at).Take(400).Select(g=>g.First()).ToArray();
            if(source.Length<3)return first;
            var keys=source.Select(r=>Clean(r.line)).ToArray();
            var allowed=keys.GroupBy(k=>k).ToDictionary(g=>g.Key,g=>g.Count());
            var observed=track.GroupBy(r=>r.key).ToDictionary(g=>g.Key,g=>g.ToList());
            var anchors=new List<(int index,int at,int delta)>();
            for(int i=0;i<source.Length;i++){
                if(keys[i].Length<4||allowed[keys[i]]!=1||!observed.TryGetValue(keys[i],out var m)||m.Count!=1)continue;
                anchors.Add((i,source[i].at,m[0].a-source[i].at));
            }
            int? origin=trustedOrigin??InferOrigin(first,candidate,start);

            var evidence=new List<List<(int a,int b,char c)>>();
            foreach(string voice in voices.Where(x=>!string.IsNullOrEmpty(x)).Distinct().Take(6)){
                var chars=new List<(int,int,char)>();
                foreach(Match m in Regex.Matches(voice.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)").Cast<Match>().Take(600)){
                    int Parse(int j)=>(int)(TimeSpan.Parse(m.Groups[j].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10);
                    int a=Parse(1),b=Parse(2);var s=Clean(m.Groups[3].Value);
                    if(s.Length>160||b-a<15||b-a>1800||b>seconds*100+5)continue;
                    for(int k=0;k<s.Length;k++)chars.Add((a+(b-a)*k/s.Length,a+(b-a)*(k+1)/s.Length,s[k]));
                }
                evidence.Add(chars);
            }
            // Seek a stable clock when the fingerprint is absent. Only one vote
            // per unique line, and never trust two readings of the same phrase.
            if(!origin.HasValue){
                var offsets=new List<(int i,int delta)>();
                foreach(var chars in evidence){
                    string heard=Sounds(new string(chars.Select(x=>x.c).ToArray()));
                    for(int i=0;i<keys.Length;i++){
                        ct.ThrowIfCancellationRequested();
                        if(allowed[keys[i]]!=1||keys[i].Length<6||keys[i].Length>86)continue;
                        var term=Sounds(keys[i]);
                        int width=keys[i].Any(ch=>ch>=0x3400)?5:10;
                        for(int k=0;k+width<=term.Length;k++){
                            var part=term.Substring(k,width);
                            if(part.Distinct().Count()<4)continue;
                            int at=heard.IndexOf(part,StringComparison.Ordinal);
                            if(at<0||heard.IndexOf(part,at+1,StringComparison.Ordinal)>=0)continue;
                            int stop=chars[at+width-1].b;
                            if(stop-chars[at].a>700)continue;
                            offsets.Add((i,chars[at].a-source[i].at-(stop-chars[at].a)*k/width));break;
                        }
                    }
                }
                var ranked=offsets.Select(x=>(int)Math.Round(x.delta/50d)*50).Distinct()
                    .Select(d=>(d,n:offsets.Where(x=>Math.Abs(x.delta-d)<=140).Select(x=>x.i).Distinct().Count()))
                    .OrderByDescending(x=>x.n).ToArray();
                if(ranked.Length>0&&ranked[0].n>=3&&!ranked.Any(x=>Math.Abs(x.d-ranked[0].d)>320&&x.n>=ranked[0].n-1))
                    origin=ranked[0].d*10;
            }
            if(!origin.HasValue&&anchors.Count<2)return first;
            var pool=new List<(int a,int b,int i,double strength)>();
            for(int i=0;i<keys.Length;i++){
                ct.ThrowIfCancellationRequested();
                var word=keys[i];int n=word.Length;
                if(n<3||n>86||word.Distinct().Count()<3||track.Count(r=>r.key==word)>=allowed[word])continue;
                int at=source[i].at;
                var before=anchors.LastOrDefault(x=>x.index<i&&at-x.at<2400);
                var after=anchors.FirstOrDefault(x=>x.index>i&&x.at-at<2400);
                bool bounded=after.index>i&&anchors.Any(x=>x.index<i&&at-x.at<2400)&&Math.Abs(after.delta-before.delta)<=250;
                bool nearBefore=anchors.Any(x=>x.index<i&&at-x.at<2400);
                bool nearAfter=after.index>i;
                if(!origin.HasValue&&!bounded)continue;
                int offset=bounded?before.delta+(after.delta-before.delta)*(at-before.at)/(after.at-before.at):origin.Value/10;
                if(!bounded&&origin.HasValue){
                    if(nearBefore&&Math.Abs(before.delta-offset)<=160&&at-before.at<1000)offset=before.delta;
                    else if(nearAfter&&Math.Abs(after.delta-offset)<=160&&after.at-at<1000)offset=after.delta;
                }
                int expected=at+offset;
                if(expected< -100||expected>=seconds*100)continue;
                if(track.Any(r=>word==r.key&&Math.Abs(expected-r.a)<160))continue;
                int length=i+1<keys.Length?Math.Min(950,source[i+1].at-at):500;
                if(length<40)continue;
                var phone=Sounds(word);
                foreach(var chars in evidence){
                    var scope=chars.Where(x=>x.b>=expected-150&&x.a<=expected+length+115).Take(160).ToArray();
                    if(scope.Length==0)continue;
                    var heard=new string(scope.Select(c=>c.c).ToArray());var sounds=Sounds(heard);
                    var d=new int[n+1];var pos=new int[n+1];var hits=new int[n+1];
                    for(int k=0;k<=n;k++)d[k]=k*4;
                    for(int j=0;j<scope.Length;j++){
                        if(j>0 && scope[j].a-scope[j-1].b>125)
                            for(int k=0;k<=n;k++){d[k]=k*4;pos[k]=j;hits[k]=0;}
                        int diag=0,lo=j,ok=0;
                        for(int k=1;k<=n;k++){
                            bool same=word[k-1]==heard[j];
                            int value=diag+(same?0:sounds[j]==phone[k-1]?1:4),idx=lo,exact=ok+(same?1:0);
                            if(d[k]+4<value){value=d[k]+4;idx=pos[k];exact=hits[k];}
                            if(d[k-1]+4<value){value=d[k-1]+4;idx=pos[k-1];exact=hits[k-1];}
                            diag=d[k];lo=pos[k];ok=hits[k];d[k]=value;pos[k]=idx;hits[k]=exact;
                        }
                        double score=1-d[n]/(4d*n);
                        bool weak=score<(n<=4?1:n<=7?.64:n<=12?.53:.49)||hits[n]<Math.Max(3,n*.43);
                        if(weak&&(!bounded||n<7||score<.42||hits[n]<Math.Max(4,n*.38)))continue;
                        int l=pos[n],a=Math.Max(0,scope[l].a),b=Math.Min(seconds*100,scope[j].b);
                        if(b-a<36||Math.Abs(a-expected)>185||b-a>length+190)continue;
                        bool run=false;
                        for(int k=l;k+2<=j&&!run;k++)run=phone.Contains(sounds.Substring(k,3));
                        if(!run)continue;
                        if(weak){
                            // Secondary support must come from a different pass at
                            // the same instant, not just another occurrence of the chorus.
                            bool second=false;
                            foreach(var other in evidence){
                                if(other==chars||Math.Abs(a-expected)>110)continue;
                                var probe=Sounds(new string(other.Where(x=>x.a>=a-60&&x.b<=b+60).Select(x=>x.c).ToArray()));
                                if(probe.Length<4||probe==sounds.Substring(l,j-l+1))continue;
                                var matching=new HashSet<int>();
                                for(int q=0;q+3<=phone.Length;q++){
                                    if(!probe.Contains(phone.Substring(q,3)))continue;
                                    matching.Add(q);matching.Add(q+1);matching.Add(q+2);
                                }
                                if(matching.Count>=Math.Max(4,n*.38)){second=true;break;}
                            }
                            if(!second)continue;
                        }
                        pool.Add((a,b,i,n*score*score/(1+Math.Abs(a-expected)/260d)));
                    }
                }
            }
            var taken=new HashSet<int>();
            foreach(var x in pool.OrderByDescending(c=>c.strength)){
                string key=keys[x.i];
                if(taken.Contains(x.i)||track.Count(r=>r.key==key)>=allowed[key]||track.Any(r=>r.key==key&&Math.Abs(r.a-x.a)<120))continue;
                int a=x.a,b=x.b;
                foreach(var r in track){
                    if(r.a<=a)a=Math.Max(a,r.b);else b=Math.Min(b,r.a);
                }
                if(b-a<Math.Max(36,(x.b-x.a)*.65))continue;
                taken.Add(x.i);
                track.Add((a,b,key,ClockTag(start*100+a)+source[x.i].line+"\n"+ClockTag(start*100+b)));
                added++;
            }
            // A lone short match cannot establish a new edition on its own.
            if(added>0 && track.Select(x=>x.key).Distinct().Take(2).Count()<2){
                added=0;return first;
            }
            return added==0?first:string.Join("\n",track.OrderBy(x=>x.a).Select(x=>x.raw));
        }
    }
}
