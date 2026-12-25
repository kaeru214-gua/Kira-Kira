using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static bool SameArtist(string a,string b)
        {
            if(string.IsNullOrWhiteSpace(a)||string.IsNullOrWhiteSpace(b))return false;
            if(Clean(a)==Clean(b))return true;
            string[] Parts(string value)=>Regex.Split(value,@"(?i)\s+(?:feat\.?|ft\.?|&|x|/)\s+|[,，、;；]")
                .Select(Clean).Where(x=>x.Length>0).ToArray();
            return Parts(a).Intersect(Parts(b)).Any();
        }
        static readonly Regex Stamp=new Regex(@"\[(\d{1,4}):([0-5]?\d)(?:[.:](\d{1,3}))?\]");
        static string LyricText(string row)
        {
            var value=Regex.Replace(row,@"^(?:\[[^\]]+\])+","").Trim();
            if(value.Length>150 || Regex.IsMatch(value,@"(?i)^(作词|作曲|词|曲|编曲|制作人|演唱|混音|原唱|翻唱|歌手|歌词|lyrics?|composer|arranger|vocal|作詞|歌)\s*[:：]"))return "";
            return value;
        }
        static string[] TextLines(string raw)=>raw.Split('\n').Select(LyricText).Where(x=>x.Length>0).Take(400).ToArray();

        static async Task<string> CachedText(string key,Func<Task<string>> get)
        {
            string dir=Path.Combine(CacheFolder,"Lyrics-v2");
            var path=Path.Combine(dir,Digest(key)+".lrc");
            try{
                if(File.Exists(path)&&File.GetLastWriteTimeUtc(path)>DateTime.UtcNow.AddDays(-30)){
                    var saved=File.ReadAllText(path);
                    if(TextLines(saved).Length>=2)return saved;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            var raw=await get().ConfigureAwait(false);
            if(TextLines(raw).Length<2)return raw;
            try{
                Directory.CreateDirectory(dir);
                var tmp=path+"."+Guid.NewGuid().ToString("N");
                try{
                    File.WriteAllText(tmp,raw);
                    if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                }finally{File.Delete(tmp);}
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return raw;
        }

        // User-supplied lyrics are kept separate from disposable API caches.
        string[] LibraryLyrics()
        {
            string dir=Path.Combine(Library,"歌词");
            if(!Directory.Exists(dir))return Array.Empty<string>();
            try{
                var matches=Directory.EnumerateFiles(dir,"*.lrc")
                    .Select(p=>new {Path=p,Parts=Path.GetFileNameWithoutExtension(p).Split(new[]{" - "},StringSplitOptions.None)})
                    .Where(x=>(x.Parts.Length==1 || Artist=="")?Clean(x.Parts.Last())==Clean(Track):SameRelease(Track,Artist,x.Parts.Last(),x.Parts[0]))
                    .OrderByDescending(x=>x.Parts.Length).Take(2).ToArray();
                if(matches.Length==0 || (matches.Length>1 && matches[0].Parts.Length==matches[1].Parts.Length))return Array.Empty<string>();
                return File.ReadAllText(matches[0].Path).Split('\n');
            }catch(IOException){return Array.Empty<string>();}
             catch(UnauthorizedAccessException){return Array.Empty<string>();}
        }

        void ApplySongClock(string raw,int origin)
        {
            var rows=new SortedDictionary<int,string>();
            int.TryParse(Regex.Match(raw,@"(?i)\[offset:([+-]?\d+)\]").Groups[1].Value,out int offset);
            foreach(var line in raw.Split('\n')){
                foreach(Match m in Stamp.Matches(line)){
                    long ms=(int.Parse(m.Groups[1].Value)*60L+int.Parse(m.Groups[2].Value))*1000+
                        int.Parse(m.Groups[3].Value.PadRight(3,'0'))+origin-offset;
                    if(ms>=-15000 && ms<=(End-Start)*1000L+15000)
                        rows[(int)ms]=LyricText(line);
                }
            }
            string At(int t){
                long cs=Start*100L+t/10;
                return $"[{cs/6000:00}:{cs/100%60:00}.{cs%100:00}]";
            }
            var entries=rows.ToArray();
            var output=new List<string>();
            for(int i=0;i<entries.Length;i++){
                var row=entries[i];
                var end=Math.Min((End-Start)*1000, i+1<entries.Length ? entries[i+1].Key : row.Key+6500);
                int begin=Math.Max(row.Key,0);
                if(end-row.Key>20000)end=row.Key+6500;
                if(end-begin<150 || row.Value=="")continue;
                output.Add(At(begin)+row.Value);
                output.Add(At(end));
            }
            if(output.Count>=4){
                Alignment=string.Join("\n",output);
                FingerprintTimed=true;
                Recognition="双点指纹对时 · "+output.Count/2+" 行";
            }
        }
    }
}
