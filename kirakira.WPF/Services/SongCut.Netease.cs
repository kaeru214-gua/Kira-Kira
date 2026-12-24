using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
                    return (int?)data["code"]==200?data:null;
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
                if(samples.Length!=96000)return null;
                using(var process=Process.Start(new ProcessStartInfo(node,"recognize.cjs"){
                    WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
                using(timeout.Token.Register(()=>{try{process.Kill();}catch(InvalidOperationException){}})){
                    timeout.CancelAfter(6000);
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
        async Task<JToken> NcmLookup(string file,CancellationToken ct)
        {
            if(End-Start<4)return null;
            foreach(var offset in new[]{(End-Start)/3,2*(End-Start)/3}.Distinct()){
                var fp=NcmFingerprint(file,Math.Min(End-3,Start+offset),ct);
                if(string.IsNullOrEmpty(fp))return null;
                var json=await NcmGet("https://interface.music.163.com/api/music/audio/match?sessionId="+Guid.NewGuid().ToString("N")+
                    "&algorithmCode=shazam_v2&duration=3&rawdata="+Uri.EscapeDataString(fp)+"&times=1&decrypt=1",ct).ConfigureAwait(false);
                var song=json?.SelectToken("data.result[0].song");
                if(song==null || ((long?)song["id"]??0)<=0 || string.IsNullOrWhiteSpace((string)song["name"]))continue;
                return new JObject{["title"]=song["name"],["artist"]=(string)song.SelectToken("artists[0].name")??(string)song.SelectToken("ar[0].name")??"",["neteaseId"]=song["id"]};
            }
            return null;
        }
        async Task<string[]> NcmLines(CancellationToken ct)
        {
            var id=matchedName==Track?neteaseId:0;
            if(id==0 && !string.IsNullOrWhiteSpace(Artist)){
                var json=await NcmGet("https://music.163.com/api/search/get/web?type=1&limit=12&s="+Uri.EscapeDataString(Track+" "+Artist),ct).ConfigureAwait(false);
                var songs=json?.SelectToken("result.songs") as JArray;
                var song=songs?.FirstOrDefault(s=>
                    (Clean((string)s["name"])==Clean(Track) || (s["alias"] as JArray)?.Any(x=>Clean((string)x)==Clean(Track))==true)
                    && (s["artists"] as JArray)?.Any(a=>Clean((string)a["name"])==Clean(Artist))==true);
                if(song!=null){
                    id=(long?)song["id"]??0;
                    var original=(string)song["name"];
                    if(!string.IsNullOrWhiteSpace(original) && original.Length<=100 && Regex.IsMatch(original,@"[\u3040-\u30ff]"))Track=original;
                }
            }
            if(id<=0)return Array.Empty<string>();
            var response=await NcmGet("https://music.163.com/api/song/lyric?id="+id+"&lv=-1&kv=-1&tv=-1",ct).ConfigureAwait(false);
            var raw=(string)response?.SelectToken("lrc.lyric")??"";
            return raw.Split('\n').Where(x=>Regex.IsMatch(x,@"^\[\d+:\d+")).Select(x=>Regex.Replace(x,@"^(?:\[[^\]]+\])+","").Trim())
                .Where(x=>x.Length>0 && x.Length<=150).Take(400).ToArray();
        }
    }
}
