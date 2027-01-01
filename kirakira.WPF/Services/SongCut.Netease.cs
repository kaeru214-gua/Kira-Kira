using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        long neteaseId;
        string matchedName;
        static async Task<JObject> NcmGet(string url,CancellationToken ct)
        {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
            using(var req=new HttpRequestMessage(HttpMethod.Get,url)){
                timeout.CancelAfter(6500);
                req.Headers.Referrer=new Uri("https://music.163.com/");
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
                using(var response=await Client.SendAsync(req,timeout.Token).ConfigureAwait(false)){
                    response.EnsureSuccessStatusCode();
                    var data=JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if((int?)data["code"]!=200)throw new InvalidDataException("NetEase code "+(int?)data["code"]);
                    return data;
                }
            }
        }
        string NcmFingerprint(string file,int start,CancellationToken ct)
        {
            var node=Path.Combine(AppContext.BaseDirectory,"Assets","NodeRuntime","node.exe");
            if(!File.Exists(node))return null;
            var dir=Path.Combine(AppContext.BaseDirectory,"Assets","NcmFingerprint");
            if(!File.Exists(Path.Combine(dir,"recognize.cjs")))return null;
            using(var samples=new MemoryStream()){
                Run(Path.GetDirectoryName(file),$"-ss {start} -i \"{file}\" -t 3 -vn -ac 1 -ar 8000 -f f32le pipe:1",s=>s.CopyTo(samples),ct);
                if(samples.Length<95360 || samples.Length%4!=0)return null;
                // Keep the 3 s fingerprint input fixed, padding sub-20ms rounding gaps with silence.
                samples.SetLength(96000);
                using(var process=Process.Start(new ProcessStartInfo(node,"recognize.cjs"){
                    WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
                using(timeout.Token.Register(()=>{try{process.Kill();}catch(InvalidOperationException){}})){
                    timeout.CancelAfter(15000);
                    var result=process.StandardOutput.ReadToEndAsync();
                    var error=process.StandardError.ReadToEndAsync();
                    samples.Position=0;
                    samples.CopyTo(process.StandardInput.BaseStream);
                    process.StandardInput.Close();
                    process.WaitForExit();
                    ct.ThrowIfCancellationRequested();
                    return process.ExitCode==0?result.GetAwaiter().GetResult().Trim():null;
                }
            }
        }
        // Milliseconds from the clip start to song time zero, never shared across different clips.
        int? songOriginMs;
        public bool FingerprintTimed { get; private set; }
        static JObject ChooseVersion(IEnumerable<(int at,JArray results)> samples)
        {
            var prior=new Dictionary<long,(int at,int pos)>();
            JObject fallback=null, repeat=null;
            var repeated=new HashSet<long>();
            var leaders=new HashSet<long>();
            var ranks=new Dictionary<long,int>();
            int bestRank=int.MaxValue;
            bool tied=false;
            foreach(var sample in samples)
            for(int rank=0;rank<Math.Min(6,sample.results.Count);rank++)
            {
                var item=sample.results[rank];
                if(!(item is JObject))continue;
                var song=item["song"];
                long id=(long?)song?["id"]??0;
                var title=TrackName((string)song?["name"]);
                if(id<=0 || string.IsNullOrWhiteSpace(title))continue;
                var artists=(song["artists"]??song["ar"]) as JArray;
                var hit=new JObject {["title"]=title,["artist"]=string.Join(" / ",
                    (artists??new JArray()).Select(x=>(string)x["name"]).Where(x=>!string.IsNullOrWhiteSpace(x))),["neteaseId"]=id};
                if(fallback==null)fallback=hit;
                int pos=(int?)item["startTime"]??-1;
                if(rank==0)leaders.Add(id);
                if(prior.TryGetValue(id,out var first)){
                    int elapsed=sample.at-first.at;
                    if(elapsed<6000 || !repeated.Add(id))continue;
                    bool timed=pos>=0 && first.pos>=0 && Math.Abs((long)pos-first.pos-elapsed)<=450;
                    int score=(timed?0:20)+rank+ranks[id];
                    if(score>bestRank)continue;
                    if(score==bestRank){tied=true;continue;}
                    bestRank=score;tied=false;repeat=hit;
                    if(timed){
                        hit["confirmed"]=true;
                        hit["originMs"]=(int)(((long)sample.at-pos+first.at-first.pos)/2);
                    }
                }else {prior[id]=(sample.at,pos);ranks[id]=rank;}
            }
            if(repeat!=null)return tied?null:repeat;
            return leaders.Count>1?null:fallback;
        }

        async Task<JToken> NcmLookup(string file,CancellationToken ct)
        {
            int length=End-Start;
            if(length<4)return null;
            var samples=new List<(int at,JArray results)>();
            var offsets=length>=24?WindowsFor(file,ct).Select(x=>x+4):
                length>=9?(freshLookup?new[]{0,length-3}:new[]{Math.Max(0,(length-9)/4),length-3-(length-9)/4}):
                new[]{freshLookup?length-3:(length-3)/2};
            foreach(var offset in offsets.Distinct()){
                try {
                    var fp=NcmFingerprint(file,Start+offset,ct);
                    if(string.IsNullOrEmpty(fp))continue;
                    var json=await NcmGet("https://interface.music.163.com/api/music/audio/match?sessionId="+Guid.NewGuid().ToString("N")+
                        "&algorithmCode=shazam_v2&duration=3&rawdata="+Uri.EscapeDataString(fp)+"&times=1&decrypt=1",ct).ConfigureAwait(false);
                    if(json?.SelectToken("data.result") is JArray rows)samples.Add((offset*1000,rows));
                }catch(Exception ex) when(!ct.IsCancellationRequested){
                    Serilog.Log.Debug("网易云识曲采样未完成 {Kind}",ex.GetType().Name);
                }
            }
            return ChooseVersion(samples);
        }

        readonly System.Collections.Generic.HashSet<long> queriedIds=new System.Collections.Generic.HashSet<long>();
        async Task<string[]> NcmLines(CancellationToken ct)
        {
            var known=matchedName==Track?neteaseId:0;
            var seen=queriedIds;
            bool found=false;
            Exception last=null;
            async Task<string[]> Try(long id){
                if(id<=0||seen.Count>=6||!seen.Add(id))return Array.Empty<string>();
                found=true;
                try{
                    var lines=await NcmById(id,ct).ConfigureAwait(false);
                    if(TextLines(string.Join("\n",lines)).Length>=2){
                        if(id!=known){songOriginMs=null;FingerprintTimed=false;}
                        neteaseId=id;matchedName=Track;
                        return lines;
                    }
                }catch(Exception ex)when(!ct.IsCancellationRequested){last=ex;}
                return Array.Empty<string>();
            }
            var direct=await Try(known);
            if(direct.Length>0)return direct;
            var titles=TitleQueries(Track,ct);
            if(Artist!="" && titles.Length>0)titles=titles.Concat(new[]{titles[0]+" "+Artist}).ToArray();
            foreach(var title in titles){
                if(seen.Count>=6)break;
                try{
                    var json=await NcmGet("https://music.163.com/api/search/get/web?type=1&limit=20&s="+Uri.EscapeDataString(title),ct).ConfigureAwait(false);
                    if(!(json?.SelectToken("result.songs") is JArray songs))continue;
                    var candidates=songs.Where(s=>{
                        var name=(string)s["name"]??"";
                        return !Regex.IsMatch(name,@"(?i)instrumental|karaoke|伴奏|纯音乐|オルゴール|口琴版|guitar ver") &&
                            (titles.Any(t=>SameTitle(name,t)) || new[]{"alias","transNames","alia"}.Any(field=>(s[field] as JArray)?.Any(a=>titles.Any(t=>SameTitle((string)a,t)))==true));
                    }).Select(s=>new{Song=s,Id=(long?)s["id"]??0,
                        Singer=((s["artists"]??s["ar"]) as JArray)?.Any(a=>SameArtist((string)a["name"],Artist))==true,
                        Delta=Math.Abs(((double?)(s["duration"]??s["dt"])??0)/1000-(End-Start))})
                    .OrderByDescending(s=>StarTitle(Track)&&s.Id==730669)
                    .ThenByDescending(s=>s.Singer).ThenBy(s=>s.Delta).Take(3);
                    foreach(var c in candidates){
                        if(seen.Contains(c.Id))continue;
                        var result=await Try(c.Id);

                        var original=(string)c.Song["name"];
                        if(!string.IsNullOrWhiteSpace(original))alternateTitles.Add(original);
                        foreach(var alias in new[]{"alias","transNames","alia"})
                            if(c.Song[alias] is JArray names)
                                alternateTitles.AddRange(names.Select(x=>(string)x).Where(x=>!string.IsNullOrWhiteSpace(x)&&x!.Length<80));
                        if(result.Length==0)continue;
                        if(!c.Singer)uncertainEdition=true;
                        return result;
                    }
                }catch(Exception ex)when(!ct.IsCancellationRequested){last=ex;}
            }
            ct.ThrowIfCancellationRequested();
            if(last!=null)throw last;
            throw new InvalidDataException(found?"找到曲目但无有效歌词":"原名、别名和可用读音均未命中");
        }
        async Task<string[]> NcmById(long id,CancellationToken ct)
        {
            var raw=await CachedText("netease-"+id,async ()=>{
                var response=await NcmGet("https://music.163.com/api/song/lyric?id="+id+"&lv=-1&kv=-1&tv=-1",ct).ConfigureAwait(false);
                return (string)response?.SelectToken("lrc.lyric")??"";
            });
            if(id==neteaseId && matchedName==Track && songOriginMs.HasValue)
                FingerprintTimed=true; // Timing hint only. Enrich still requires vocal matches.
            return raw.Split('\n');
        }
    }
}
