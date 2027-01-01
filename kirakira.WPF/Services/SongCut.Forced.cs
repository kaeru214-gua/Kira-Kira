using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;

namespace kirakira.WPF.Services {
    public sealed partial class SongCut {
        internal bool HasGrades;
        internal int Unmatched;
        internal readonly HashSet<int> CheckTimes=new HashSet<int>();
        internal int LineGrade(int at)=>assistedAt.Contains(at)||CheckTimes.Contains(at)||clockOnly?1:0;
        static string ManualKey(string path,int from,int to)=>RecognitionCache.Key("manual-song-v1|"+RecognitionCache.Version(path)+"|"+from+"|"+to);
        internal void RememberSong(string title){
            if(title.Length>100||title.Any(char.IsControl))throw new InvalidDataException("请核对曲名");
            string path=File.Exists(Source)?Source:Saved;
            if(!File.Exists(path))throw new FileNotFoundException();
            var key=ManualKey(path,path==Source?Start:0,path==Source?End:End-Start);
            var folder=Path.Combine(ModelDepot.Home,"TrackCorrections");
            Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,key+".bin");
            if(string.IsNullOrWhiteSpace(title)){
                if(File.Exists(file))File.Delete(file);
                RecognitionCache.Remove(key);return;
            }
            var data=System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(title.Trim()),Encoding.ASCII.GetBytes(key),System.Security.Cryptography.DataProtectionScope.CurrentUser);
            var temp=file+"."+Guid.NewGuid().ToString("N");
            try{
                File.WriteAllBytes(temp,data);
                if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
            }finally{if(File.Exists(temp))File.Delete(temp);}
            RecognitionCache.Save(key,title.Trim());
        }
        static bool ReadCorrection(string key,out string title){
            try{
                var file=Path.Combine(ModelDepot.Home,"TrackCorrections",key+".bin");
                if(File.Exists(file)&&new FileInfo(file).Length<8192){
                    title=Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(file),Encoding.ASCII.GetBytes(key),System.Security.Cryptography.DataProtectionScope.CurrentUser));
                    if(title.Length>0&&title.Length<=100&&!title.Any(char.IsControl))return true;
                }
            }catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is System.Security.Cryptography.CryptographicException){}
            return RecognitionCache.TryRead(key,out title);
        }
        // One comparison symbol per Han character; keep character offsets for timing.
        static readonly Lazy<char[]> sounds=new Lazy<char[]>(()=>{
            var table=new char[65536];var ids=new Dictionary<string,char>();
            using var f=typeof(SongCut).Assembly.GetManifestResourceStream("Kira.Mandarin");
            if(f==null)return table;
            using var reader=new StreamReader(f,Encoding.UTF8);
            string line;
            while((line=reader.ReadLine())!=null && line.Length>=2){
                string reading=line.Substring(1);
                if(!ids.TryGetValue(reading,out char code))ids[reading]=code=(char)(0xe000+ids.Count);
                table[line[0]]=code;
            }
            return table;
        });
        static string Sounds(string text){
            var map=sounds.Value;
            return new string(text.Select(ch=>map[ch]==0?ch:map[ch]).ToArray());
        }

        // Forced text alignment on observed ASR characters. A lyric clock alone is
        // insufficient. Fit each occurrence to a local interval, then resolve overlaps.
        static string FillFromSpeech(string[] keys,string[] display,string[] phrases,double[] from,double[] until,
            int start,double duration,string first,CancellationToken token,out int added){
            added=0;
            if(keys.Length==0||phrases.Length==0)return first;
            int Cs(System.Text.RegularExpressions.Match m)=>(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value)-start)*100+
                int.Parse(m.Groups[3].Value.PadRight(2,'0').Substring(0,2));
            string Tag(int t)=>$"[{(t+start*100)/6000:00}:{(t+start*100)/100%60:00}.{t%100:00}]";
            var occupied=new List<(int a,int b,string key)>();
            var paired=first.Split('\n');
            for(int i=0;i+1<paired.Length;i+=2)
                occupied.Add((Cs(Stamp.Match(paired[i])),Cs(Stamp.Match(paired[i+1])),Clean(LyricText(paired[i]))));
            var chars=new StringBuilder();var begin=new List<int>();var end=new List<int>();
            for(int i=0;i<phrases.Length&&chars.Length<10000;i++){
                var text=phrases[i];var span=until[i]-from[i];
                if(span<=0||span>18||until[i]>duration+.05||text.Length==0||text.Length>160)continue;
                for(int k=0;k<text.Length;k++){
                    chars.Append(text[k]);
                    begin.Add((int)Math.Round((from[i]+span*k/text.Length)*100));
                    end.Add((int)Math.Round((from[i]+span*(k+1)/text.Length)*100));
                }
            }
            string heard=chars.ToString(),phone=Sounds(heard);
            var candidates=new List<(int a,int b,int index,double score)>();
            var allowed=keys.GroupBy(x=>x).ToDictionary(g=>g.Key,g=>g.Count());
            foreach(var ix in Enumerable.Range(0,keys.Length).GroupBy(i=>keys[i]).Select(g=>g.First())){
                token.ThrowIfCancellationRequested();
                var target=keys[ix];int n=target.Length;
                if(n<5||n>88||target.Distinct().Count()<3||occupied.Count(r=>r.key==target)>=allowed[target])continue;
                string spoken=Sounds(target);
                var dist=new int[n+1];var pos=new int[n+1];var exact=new int[n+1];
                for(int k=1;k<=n;k++)dist[k]=k*4;
                for(int h=1;h<=heard.Length;h++){
                    if(h>1&&begin[h-1]-end[h-2]>150){
                        for(int k=0;k<=n;k++){dist[k]=k*4;pos[k]=h-1;exact[k]=0;}
                    }
                    int diag=0,left=h-1,hits=0;
                    for(int k=1;k<=n;k++){
                        bool same=target[k-1]==heard[h-1];
                        int d=diag+(same?0:spoken[k-1]==phone[h-1]?1:4),lo=left,e=hits+(same?1:0);
                        if(dist[k]+4<d){d=dist[k]+4;lo=pos[k];e=exact[k];}
                        if(dist[k-1]+4<d){d=dist[k-1]+4;lo=pos[k-1];e=exact[k-1];}
                        diag=dist[k];left=pos[k];hits=exact[k];
                        dist[k]=d;pos[k]=lo;exact[k]=e;
                    }
                    pos[0]=h;
                    int a=begin[pos[n]],b=end[h-1];
                    if(b-a<50||b-a>1800||h-pos[n]<n*.72||exact[n]<Math.Max(3,n*.48))continue;
                    double quality=1-dist[n]/(4d*n);
                    if(quality<(n<7?.84:n<10?.73:.69))continue;
                    if(occupied.Any(r=>r.a<b&&r.b>a))continue;
                    candidates.Add((a,b,ix,n*quality*quality));
                    if(candidates.Count>=25000)return first;
                }
            }
            var extra=new List<string>();
            foreach(var c in candidates.OrderByDescending(x=>x.score)){
                var key=keys[c.index];
                if(occupied.Count(r=>r.key==key)>=allowed[key]||
                    occupied.Any(r=>r.a<c.b&&r.b>c.a||r.key==key&&Math.Abs(c.a-r.a)<120))continue;
                occupied.Add((c.a,c.b,key));
                extra.Add(Tag(c.a)+display[c.index]+"\n"+Tag(c.b));
            }
            if(extra.Count==0)return first;
            var merged=MergeEvidence(first,string.Join("\n",extra),out int total);
            added=total-paired.Length/2;
            return merged;
        }
    }
}
