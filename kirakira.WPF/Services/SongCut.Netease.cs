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
            JObject fallback=null;
            foreach(var sample in samples)
            foreach(var item in sample.results.Take(6))
            {
                var song=item["song"];
                long id=(long?)song?["id"]??0;
                var title=(string)song?["name"];
                if(id<=0 || string.IsNullOrWhiteSpace(title))continue;
                var artists=(song["artists"]??song["ar"]) as JArray;
                var hit=new JObject {["title"]=title,["artist"]=string.Join(" / ",
                    (artists??new JArray()).Select(x=>(string)x["name"]).Where(x=>!string.IsNullOrWhiteSpace(x))),["neteaseId"]=id};
                if(fallback==null)fallback=hit;
                int pos=(int?)item["startTime"]??-1;
                if(pos<=0)continue;
                if(prior.TryGetValue(id,out var first)){
                    int elapsed=sample.at-first.at;
                    if(elapsed>=6000 && Math.Abs((pos-first.pos)-elapsed)<=450){
                        hit["confirmed"]=true;
                        hit["originMs"]=((sample.at-pos)+(first.at-first.pos))/2;
                        return hit;
                    }
                }else prior[id]=(sample.at,pos);
            }
            return fallback;
        }

        async Task<JToken> NcmLookup(string file,CancellationToken ct)
        {
            int length=End-Start;
            if(length<4)return null;
            var samples=new List<(int at,JArray results)>();
            foreach(var offset in (length>=12?WindowsFor(file,ct).Select(x=>x+4):new[]{Math.Min(length-3,length/3),Math.Min(length-3,2*length/3)}).Distinct()){
                try {
                    var fp=NcmFingerprint(file,Start+offset,ct);
                    if(string.IsNullOrEmpty(fp))continue;
                    var json=await NcmGet("https://interface.music.163.com/api/music/audio/match?sessionId="+Guid.NewGuid().ToString("N")+
                        "&algorithmCode=shazam_v2&duration=3&rawdata="+Uri.EscapeDataString(fp)+"&times=1&decrypt=1",ct).ConfigureAwait(false);
                    if(json?.SelectToken("data.result") is JArray rows)samples.Add((offset*1000,rows));
                }catch(Exception) when(!ct.IsCancellationRequested){}
            }
            return ChooseVersion(samples);
        }

        async Task<string[]> NcmLines(CancellationToken ct)
        {
            var id=matchedName==Track?neteaseId:0;
            if(id==0 && !string.IsNullOrWhiteSpace(Track)){
                songOriginMs=null;
                var json=await NcmGet("https://music.163.com/api/search/get/web?type=1&limit=12&s="+Uri.EscapeDataString(Track+" "+Artist),ct).ConfigureAwait(false);
                var songs=json?.SelectToken("result.songs") as JArray;
                var candidates=songs?.Where(s=>
                    (s["artists"] as JArray)?.Any(a=>SameRelease(Track,Artist,(string)s["name"],(string)a["name"]))==true ||
                    (Clean((string)s["name"])==Clean(Track) || (s["alias"] as JArray)?.Any(x=>Clean((string)x)==Clean(Track))==true)
                    && (Artist=="" || (s["artists"] as JArray)?.Any(a=>SameArtist((string)a["name"],Artist))==true)).ToList();
                var song=candidates!=null && (Artist!="" || candidates.Count==1)?
                    candidates.OrderByDescending(s=>Clean((string)s["name"])==Clean(Track))
                        .ThenBy(s=>Math.Abs(((double?)s["duration"]??0)/1000-(End-Start))).FirstOrDefault():null;
                if(song==null && backingMatch && candidates!=null)
                    song=candidates.Where(s=>Clean((string)s["name"])==Clean(Track))
                        .OrderBy(s=>Math.Abs(((double?)s["duration"]??0)/1000-(End-Start))).FirstOrDefault();
                if(song!=null){
                    id=(long?)song["id"]??0;
                    var original=(string)song["name"];
                    if(!string.IsNullOrWhiteSpace(original) && original.Length<=100)Track=original;
                    if(Artist=="")Artist=(string)song.SelectToken("artists[0].name")??"";
                }
            }
            if(id<=0)return Array.Empty<string>();
            neteaseId=id;matchedName=Track;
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
