using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static readonly SemaphoreSlim LookupGate=new SemaphoreSlim(1);
        static DateTime acoustWait,auddWait;
        static string CacheFolder=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"SongLookup");
        public string AcoustKey="",Provider="";
        static string KeyFile=>Path.Combine(CacheFolder,"acoustid.dat");
        internal static string ReadAppKey()
        {
            try
            {
                if(File.Exists(KeyFile))
                    return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(KeyFile),null,DataProtectionScope.CurrentUser));
            }
            catch(Exception ex) when(ex is IOException || ex is CryptographicException || ex is UnauthorizedAccessException) {}
            return Environment.GetEnvironmentVariable("ACOUSTID_API_KEY")??"";
        }
        internal static void SaveAppKey(string value)
        {
            value=value.Trim();
            if(value==""){File.Delete(KeyFile);return;}
            if(value.Length>128 || value.Any(char.IsWhiteSpace)) throw new ArgumentException("请只粘贴应用密钥");
            Directory.CreateDirectory(CacheFolder);
            var temp=KeyFile+"."+Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp,ProtectedData.Protect(Encoding.UTF8.GetBytes(value),null,DataProtectionScope.CurrentUser));
                if(File.Exists(KeyFile))File.Replace(temp,KeyFile,null);else File.Move(temp,KeyFile);
            }
            finally{ File.Delete(temp); }
        }
        static string Digest(string value)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","");
        }
        string Fingerprint(string file,CancellationToken ct)
        {
            var wav=Path.Combine(Path.GetTempPath(),"kirakira-"+Guid.NewGuid().ToString("N")+".wav");
            try
            {
                Run(Path.GetDirectoryName(file),$"-ss {Start} -i \"{file}\" -t {Math.Min(120,End-Start)} -vn -ar 11025 -ac 1 -c:a pcm_s16le \"{wav}\"",s=>s.CopyTo(Stream.Null),ct);
                var exe=Path.Combine(AppContext.BaseDirectory,"lib","chromaprint","fpcalc.exe");
                using(var p=Process.Start(new ProcessStartInfo(exe,"-json \""+wav+"\"")
                    {CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true}))
                using(ct.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}}))
                {
                    string data=p.StandardOutput.ReadToEnd();
                    p.WaitForExit(); ct.ThrowIfCancellationRequested();
                    return (string)JObject.Parse(data)["fingerprint"];
                }
            }
            finally {File.Delete(wav);}
        }
        async Task<JObject> LookupFinger(string fp,string key,CancellationToken ct)
        {
            if(string.IsNullOrEmpty(key) || DateTime.UtcNow<acoustWait)return null;
            acoustWait=DateTime.UtcNow.AddMilliseconds(450);
            using(var body=new FormUrlEncodedContent(new Dictionary<string,string>{
                {"client",key},{"duration",(End-Start).ToString()},{"fingerprint",fp},{"meta","recordings"}}))
            using(var response=await Client.PostAsync("https://api.acoustid.org/v2/lookup",body,ct).ConfigureAwait(false))
            {
                if((int)response.StatusCode==429){acoustWait=DateTime.UtcNow.AddMinutes(3);return null;}
                if(!response.IsSuccessStatusCode)return null;
                var json=JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                var hits=(json["results"]??new JArray()).Where(x=>(double?)x["score"]>=.76)
                    .OrderByDescending(x=>(double)x["score"]).ToList();
                if(hits.Count==0)return null;
                var rec=hits[0]["recordings"]?.FirstOrDefault(x=>!string.IsNullOrWhiteSpace((string)x["title"]));
                if(rec==null)return null;
                return new JObject {["title"]=(string)rec["title"],["artist"]=(string)rec["artists"]?.FirstOrDefault()?["name"]??""};
            }
        }
        async Task<JToken> Lookup(string path,string key,CancellationToken ct)
        {
            await LookupGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var ak=string.IsNullOrWhiteSpace(AcoustKey)?ReadAppKey():AcoustKey.Trim();
                string fp=null;
                try {fp=Fingerprint(path,ct);}
                catch(Exception ex) when(!ct.IsCancellationRequested) {Serilog.Log.Warning(ex,"本地指纹不可用");}
                Directory.CreateDirectory(CacheFolder);
                string id=Digest("v5|"+(string.IsNullOrWhiteSpace(fp)?Path.GetFullPath(path):fp)+"|"+Start+"|"+End+"|"+File.GetLastWriteTimeUtc(path).Ticks);
                string cache=Path.Combine(CacheFolder,id+".json");
                if(File.Exists(cache))
                {
                    try {var cached=JObject.Parse(File.ReadAllText(cache));if(!string.IsNullOrWhiteSpace((string)cached["title"])){Provider="本地缓存";return cached;}}
                    catch(Newtonsoft.Json.JsonException){}
                }
                JToken hit=null;
                try{hit=await ShazamLookup(path,ct).ConfigureAwait(false);}
                catch(Exception ex) when(!ct.IsCancellationRequested){Serilog.Log.Debug("Shazam 查询未完成 {Kind}",ex.GetType().Name);}
                if(hit!=null)Provider="Shazam";
                if(hit==null || hit["neteaseId"]==null){
                    JToken other=null;
                    try{other=await NcmLookup(path,ct).ConfigureAwait(false);}
                    catch(Exception) when(!ct.IsCancellationRequested){}
                    if(other!=null){
                        if(hit!=null && SameRelease((string)hit["title"],(string)hit["artist"],(string)other["title"],(string)other["artist"])){
                            other["confirmed"]=true;Provider="Shazam + NetEase";hit=other;
                        }else if(hit==null || ((bool?)hit["confirmed"]!=true && (bool?)other["confirmed"]==true)){
                            Provider="NetEase";hit=other;
                        }
                    }
                }
                if(hit==null && !string.IsNullOrWhiteSpace(fp) && !string.IsNullOrWhiteSpace(ak))
                {
                    try {hit=await LookupFinger(fp,ak,ct).ConfigureAwait(false);}
                    catch(Exception) when(!ct.IsCancellationRequested){}
                    if(hit!=null)Provider="AcoustID";
                }
                if(hit==null)
                {
                    if(string.IsNullOrWhiteSpace(key) || string.Equals(key?.Trim(),"off",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("指纹未匹配，AudD 已关闭");
                    string cap=Path.Combine(CacheFolder,"pause-"+Digest(key??"")+".txt");
                    if(DateTime.UtcNow<auddWait || (File.Exists(cap) && File.GetLastWriteTimeUtc(cap)>DateTime.UtcNow.AddHours(-1)))
                        throw new InvalidDataException("AudD 限流暂停中，已保留片段");
                    string miss=cache+".miss";
                    if(File.Exists(miss) && File.GetLastWriteTimeUtc(miss)>DateTime.UtcNow.AddDays(-1))
                        throw new InvalidDataException("相同片段近期未匹配，已节省重复请求");
                    try
                    {
                        hit=await Recognize(path,Start+(End-Start)/3,key,ct).ConfigureAwait(false);
                        if(hit==null && samples<2)hit=await Recognize(path,Start+(End-Start)*2/3,key,ct).ConfigureAwait(false);
                    }
                    catch(InvalidDataException) when(samples<=2)
                    {
                        auddWait=DateTime.UtcNow.AddHours(1);
                        File.WriteAllText(cap,"");
                        throw;
                    }
                    if(hit==null){File.WriteAllText(miss,"");return null;}
                    Provider="AudD";
                }
                if(!string.IsNullOrWhiteSpace((string)hit["title"]) && (hit["recording"]==null && hit["neteaseId"]==null || (bool?)hit["confirmed"]==true))
                    File.WriteAllText(cache,hit.ToString());
                return hit;
            }
            finally {LookupGate.Release();}
        }
    }
}
