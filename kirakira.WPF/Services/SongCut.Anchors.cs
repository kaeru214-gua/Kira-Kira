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

        // Preserve one code unit per character so the original timestamps still apply.
        static string VocalSounds(string text){
            var value=Sounds(text);
            if(!value.Any(c=>c>=0x30A1&&c<=0x30F6||c>=0xc0&&c<=0x17f))return value;
            var letters=value.ToCharArray();
            for(int i=0;i<letters.Length;i++){
                var c=letters[i];
                if(c>=0x30A1&&c<=0x30F6)letters[i]=(char)(c-96);
                else if(c>=0xc0&&c<=0x17f)letters[i]=c.ToString().Normalize(System.Text.NormalizationForm.FormD)[0];
            }
            return new string(letters);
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
            foreach(string voice in voices.Where(x=>!string.IsNullOrEmpty(x)).Distinct().Take(9)){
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
                    string heard=VocalSounds(new string(chars.Select(x=>x.c).ToArray()));
                    for(int i=0;i<keys.Length;i++){
                        ct.ThrowIfCancellationRequested();
                        if(allowed[keys[i]]!=1||keys[i].Length<6||keys[i].Length>86)continue;
                        var term=VocalSounds(keys[i]);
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
            // Repeated lines must be attached to a specific occurrence, not just
            // counted. Only borrow an offset when the neighbouring phrase repeats.
            var chorus=new Dictionary<int,int>();
            if(origin.HasValue||anchors.Count>=2){
                for(int i=0;i<keys.Length;i++){
                    var key=keys[i];
                    if(key.Length<3||allowed[key]<2||!observed.TryGetValue(key,out var examples))continue;
                    foreach(var example in examples){
                        int predicted=source[i].at+origin.GetValueOrDefault()/10;
                        if(origin.HasValue&&Math.Abs(example.a-predicted)>180)continue;
                        if(!origin.HasValue&&!anchors.Any(a=>Math.Abs(a.at-source[i].at)<2000&&
                           Math.Abs(example.a-source[i].at-a.delta)<=140))continue;
                        foreach(int dir in new[]{-1,1}){
                            int j=i+dir;
                            if(j<0||j>=keys.Length||keys[j]==key||allowed[keys[j]]<2)continue;
                            bool pair=false;
                            for(int k=0;k<keys.Length;k++){
                                if(k==i||keys[k]!=key||k+dir<0||k+dir>=keys.Length||keys[k+dir]!=keys[j])continue;
                                if(Math.Abs(source[k].at-source[i].at)<1200||
                                    Math.Abs((source[k+dir].at-source[k].at)-(source[j].at-source[i].at))>95)continue;
                                if(!observed.TryGetValue(keys[j],out var others))continue;
                                if(others.Any(o=>Math.Abs(o.a-example.a)>1000&&(!origin.HasValue||
                                   Math.Abs(o.a-source[k+dir].at-origin.Value/10)<175))){pair=true;break;}
                            }
                            if(pair)chorus[j]=source[j].at+example.a-source[i].at;
                        }
                    }
                }
            }
            // A fingerprint locates the recording, not each syllable. Fit the local
            // clock only to ordered neighbours. Never interpolate across an edit.
            (int center,bool supported) Project(int i){
                int at=source[i].at;
                var close=anchors.Where(x=>x.index!=i&&Math.Abs(x.at-at)<=3600).ToList();
                var prev=close.LastOrDefault(x=>x.index<i);
                var next=close.FirstOrDefault(x=>x.index>i);
                bool left=close.Any(x=>x.index<i),right=next.index>i;
                int baseDelta=origin.GetValueOrDefault()/10;
                if(left&&right&&next.at>prev.at){
                    int span=next.at-prev.at,drift=next.delta-prev.delta;
                    if(Math.Abs(drift)<=Math.Min(650,105+span*.15)){
                        int shift=prev.delta+(int)Math.Round(drift*(double)(at-prev.at)/span);
                        if(!origin.HasValue||Math.Abs(shift-baseDelta)<=200||
                            close.Count(x=>Math.Abs(x.delta-shift)<=180)>=3){
                            // Preserve the recording clock when both local anchors are noisy.
                            if(origin.HasValue&&Math.Abs(shift-baseDelta)<=135)shift=(2*baseDelta+shift)/3;
                            return (at+shift,true);
                        }
                    }
                }
                var deltas=close.Where(x=>Math.Abs(at-x.at)<1800).Select(x=>x.delta).OrderBy(x=>x).ToArray();
                if(deltas.Length>=2 && deltas.Last()-deltas.First()<=135){
                    int local=(deltas.First()+deltas.Last())/2;
                    if(!origin.HasValue||Math.Abs(local-baseDelta)>180&&deltas.Length>=3)return(at+local,true);
                }
                return (origin.HasValue?at+baseDelta:int.MinValue,false);
            }
            var pool=new List<(int a,int b,int i,double strength)>();
            for(int i=0;i<keys.Length;i++){
                ct.ThrowIfCancellationRequested();
                var word=keys[i];int n=word.Length;
                if(n<3||n>86||word.Distinct().Count()<3||track.Count(r=>r.key==word)>=allowed[word])continue;
                int at=source[i].at;
                var (expected,bounded)=Project(i);
                bool repeat=chorus.TryGetValue(i,out int repeatAt);
                if(repeat){
                    expected=expected==int.MinValue?repeatAt:(expected+repeatAt)/2;
                    bounded=true;
                }
                if(expected< -100||expected>=seconds*100)continue;
                if(track.Any(r=>word==r.key&&Math.Abs(expected-r.a)<160))continue;
                int length=i+1<keys.Length?Math.Min(950,source[i+1].at-at):500;
                if(length<40)continue;
                var phone=VocalSounds(word);
                // Two distinct decodes can hear different parts of a noisy line.
                // Combine only nearby, ordered runs. Repeated decodes are not votes.
                if((bounded||trustedOrigin.HasValue)&&n>=7&&word.Distinct().Count()>=5&&evidence.Count>=2){
                    var runs=new List<(int lo,int hi,int a,int b,int pass,int exact)>();
                    int width=word.Any(c=>c>=0x3040)?3:5;
                    for(int p=0;p<evidence.Count;p++){
                        var local=evidence[p].Where(x=>x.b>=expected-90&&x.a<=expected+length+80).Take(140).ToArray();
                        var heard=new string(local.Select(x=>x.c).ToArray());
                        var reading=VocalSounds(heard);
                        for(int k=0;k+width<=n;k++){
                            string part=phone.Substring(k,width);
                            if(part.Distinct().Count()<3||phone.LastIndexOf(part,StringComparison.Ordinal)!=k)continue;
                            int j=reading.IndexOf(part,StringComparison.Ordinal);
                            if(j<0||reading.LastIndexOf(part,StringComparison.Ordinal)!=j)continue;
                            int len=width;
                            while(k+len<n&&j+len<reading.Length&&phone[k+len]==reading[j+len])len++;
                            int a=local[j].a,b=local[j+len-1].b;
                            if(b<=a||b-a>length+90||Math.Abs(a-expected-length*k/n)>190)continue;
                            int exact=0;bool gap=false;
                            for(int r=0;r<len;r++){
                                if(heard[j+r]==word[k+r])exact++;
                                if(r>0&&local[j+r].a-local[j+r-1].b>90)gap=true;
                            }
                            if(!gap&&exact>=len*.6)runs.Add((k,k+len,a,b,p,exact));
                            k+=len-width;
                        }
                    }
                    foreach(var head in runs.Where(x=>x.lo<=n/4&&Math.Abs(x.a-expected)<=130))
                    foreach(var tail in runs.Where(x=>x.pass!=head.pass&&x.hi>=n*.75&&x.lo>head.lo&&x.hi>head.hi)){
                        int overlap=Math.Max(0,head.hi-tail.lo);
                        int covered=head.hi-head.lo+tail.hi-tail.lo-overlap;
                        if(covered<Math.Max(2*width,n*.53)||head.exact+tail.exact-overlap<n*.42||
                           tail.a<head.a||tail.b<=head.b||tail.b-head.a<48||tail.b-head.a>length+110||
                           tail.a-head.b>Math.Min(235,length*.54)||tail.a<head.b-90)continue;
                        pool.Add((head.a,tail.b,i,covered*.55/(1+Math.Abs(head.a-expected)/180d)));
                    }
                }
                foreach(var chars in evidence){
                    var scope=chars.Where(x=>x.b>=expected-195&&x.a<=expected+length+165).Take(200).ToArray();
                    if(scope.Length==0)continue;
                    var heard=new string(scope.Select(c=>c.c).ToArray());var sounds=VocalSounds(heard);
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
                        bool punctual=(bounded||trustedOrigin.HasValue)&&n>=7&&pos[n]<=j&&Math.Abs(scope[pos[n]].a-expected)<=105;
                        if(weak&&repeat&&pos[n]<=j&&Math.Abs(scope[pos[n]].a-expected)<100&&
                            score>=.44&&hits[n]>=Math.Max(3,n*.35)&&word.Distinct().Count()>=4)weak=false;
                        if(weak&&punctual&&hits[n]>=Math.Max(4,n*.38)&&score>=.44&&word.Distinct().Count()>=5){
                            // Require a distinctive contiguous part, not scattered common letters.
                            int runSize=word.Any(c=>c>=0x3400)?4:Math.Min(n,6);
                            for(int k=pos[n];k+runSize<=j+1;k++){
                                string piece=heard.Substring(k,runSize);
                                if(piece.Distinct().Count()>=3&&word.Contains(piece)){weak=false;break;}
                            }
                        }
                        if(weak&&(!bounded||n<7||score<.42||hits[n]<Math.Max(4,n*.38)))continue;
                        int l=pos[n],a=Math.Max(0,scope[l].a),b=Math.Min(seconds*100,scope[j].b);
                        if(b-a<36||Math.Abs(a-expected)>(score>.8&&n>=7?210:175)||b-a>length+190)continue;
                        bool run=false;
                        for(int k=l;k+2<=j&&!run;k++)run=phone.Contains(sounds.Substring(k,3));
                        if(!run)continue;
                        if(weak){
                            // Secondary support must come from a different pass at
                            // the same instant, not just another occurrence of the chorus.
                            bool second=false;
                            foreach(var other in evidence){
                                if(other==chars||Math.Abs(a-expected)>110)continue;
                                var probe=VocalSounds(new string(other.Where(x=>x.a>=a-60&&x.b<=b+60).Select(x=>x.c).ToArray()));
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
