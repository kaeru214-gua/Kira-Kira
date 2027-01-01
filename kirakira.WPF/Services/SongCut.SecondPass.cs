#nullable disable
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services {
    public sealed partial class SongCut {
        static string QHome=>Path.Combine(ModelDepot.Home,"Qwen3-06");
        static readonly SemaphoreSlim QInstall=new SemaphoreSlim(1);
        static readonly string[] Engines={"Qwen3-ASR-0.6B","Qwen3-ForcedAligner-0.6B"};
        static readonly string[] Revisions={"5eb144179a02acc5e5ba31e748d22b0cf3e303b0","c7cbfc2048c462b0d63a45797104fc9db3ad62b7"};
        static IEnumerable<(string path,string url,string digest)> QFiles(){
            for(int i=0;i<2;i++){
                var url="https://huggingface.co/Qwen/"+Engines[i]+"/resolve/"+Revisions[i]+"/";
                var dir=Path.Combine(QHome,i==0?"asr":"align");
                yield return (Path.Combine(dir,"config.json"),url+"config.json",i==0?"76D3AE4601CE939830B2517F4A6CADB86CC51316C3900AF6B020B051C21A478C":"D616C65D46C4B90BDC651B0A0963EA932732241140F337F9BB6B0335A9C8EF09");
                yield return (Path.Combine(dir,"merges.txt"),url+"merges.txt","8831E4F1A044471340F7C0A83D7BD71306A5B867E95FD870F74D0C5308A904D5");
                yield return (Path.Combine(dir,"vocab.json"),url+"vocab.json","CA10D7E9FB3ED18575DD1E277A2579C16D108E32F27439684AFA0E10B1440910");
                yield return (Path.Combine(dir,"weights.safetensors"),url+"model.safetensors",i==0?"79D6CBD4C98C7BBFFE9DB2EDAC07F56CD6637D0D5944B27F6C2B8353840323EA":"47831D0E82F96B20E9034DBA01A075EE06436654719F6A68289E49F1B65CE0E7");
            }
        }
        // Both weight files exceed ModelDepot's 1.5 GB ceiling. Request bounded ranges and
        // verify the complete pinned digest before exposing a download to the worker.
        static async Task FetchQWeights(string url,string digest,string file,Action<string> show,CancellationToken ct){
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp=file+".partial";
            int index=url.Contains("ForcedAligner")?1:0;
            long length=index==0?1876091704L:1835544544L;
            string alt="https://www.modelscope.cn/models/Qwen/"+Engines[index]+"/resolve/master/model.safetensors";
            using var client=new HttpClient{Timeout=TimeSpan.FromSeconds(65),MaxResponseContentBufferSize=8388608};
            using(var output=new FileStream(tmp,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,81920,true)){
                if(output.Length>length)output.SetLength(0);
                output.Position=output.Length;
                int source=0;
                while(output.Position<length){
                    ct.ThrowIfCancellationRequested();
                    long start=output.Position,end=Math.Min(length,start+8388608)-1;
                    byte[] bytes=null;
                    for(int attempt=0;attempt<4;attempt++){
                        try{
                            using var req=new HttpRequestMessage(HttpMethod.Get,source==0?url:alt);
                            req.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(start,end);
                            using var res=await client.SendAsync(req,ct).ConfigureAwait(false);
                            var r=res.Content.Headers.ContentRange;
                            if((int)res.StatusCode!=206||r?.From!=start||r.To!=end||r.Length!=length)throw new IOException("分段位置不符");
                            bytes=await res.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            if(bytes.Length!=end-start+1)throw new IOException("分段不完整");
                            break;
                        }catch(Exception e)when(!ct.IsCancellationRequested&&(e is HttpRequestException||e is IOException||e is TaskCanceledException)){
                            if(attempt==3)throw new IOException("千问模型下载中断，重试时会继续下载。",e);
                            source=1-source;
                            await Task.Delay(500,ct).ConfigureAwait(false);
                        }
                    }
                    await output.WriteAsync(bytes,0,bytes.Length,ct).ConfigureAwait(false);
                    show((output.Position>>20)+" MiB · "+(output.Position*100/length)+"%");
                }
            }
            show("正在校验…");
            using var sha=SHA256.Create();
            string actual;
            using(var input=File.OpenRead(tmp))actual=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
            if(actual!=digest){File.Delete(tmp);throw new InvalidDataException("千问模型校验失败，请重试。");}
            ct.ThrowIfCancellationRequested();
            File.Move(tmp,file);
        }
        static string QPython{
            get {
                string custom=Path.Combine(QHome,"python-path.txt");
                if(File.Exists(custom)){
                    var path=File.ReadAllText(custom).Trim();
                    if(Path.IsPathRooted(path)&&Path.GetFileName(path).Equals("python.exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path))return path;
                }
                return ModelDepot.Python;
            }
        }
        internal static bool QReady=>File.Exists(QPython)&&File.Exists(Path.Combine(QHome,"verified-v1"))&&QFiles().All(x=>File.Exists(x.path));
        internal static async Task InstallQwen(Action<string> show,CancellationToken ct){
            await QInstall.WaitAsync(ct).ConfigureAwait(false);
            try{
                if(!File.Exists(QPython))await ModelDepot.Install(4,show,ct).ConfigureAwait(false);
                Directory.CreateDirectory(QHome);
                int index=0;
                foreach(var item in QFiles()){
                    ct.ThrowIfCancellationRequested();index++;
                    string label="千问 "+index+"/8 · ";
                    show(label+"校验中");
                    if(File.Exists(item.path)){
                        using var h=SHA256.Create();
                        using var stream=File.OpenRead(item.path);
                        if(BitConverter.ToString(h.ComputeHash(stream)).Replace("-","")==item.digest)continue;
                        throw new InvalidDataException("千问模型校验失败，请移走损坏文件后重试："+item.path);
                    }
                    if(item.path.EndsWith(".safetensors",StringComparison.OrdinalIgnoreCase))await FetchQWeights(item.url,item.digest,item.path,s=>show(label+s),ct).ConfigureAwait(false);
                    else await ModelDepot.Download(item.url,item.digest,item.path,s=>show(label+s),ct).ConfigureAwait(false);
                }
                File.WriteAllText(Path.Combine(QHome,"verified-v1"),"ok");
            }finally{QInstall.Release();}
        }
        internal static string MergeQwen(string first,string extra,string[] edition,int start,int? origin,out int count){
            count=CuePairs(first,start).Count;
            var extraRows=CuePairs(extra,start);
            if(extraRows.Count<2||extraRows.Select(x=>x.key).Distinct().Count()<2)return first;
            var both=MergeEvidence(first,extra,out _);
            var checkedRows=LimitRepeats(edition,both,start,origin,out int n);
            var keys=new HashSet<string>(CuePairs(checkedRows,start).Select(x=>x.raw));
            if(n<=count||CuePairs(first,start).Any(x=>!keys.Contains(x.raw)))return first;
            count=n;return checkedRows;
        }
        internal bool UseQwen;
        internal string QwenPass(string file,string language,CancellationToken ct){
            if(!QReady||End-Start<3||End-Start>600)return "";
            string cache=RecognitionCache.Key("qwen06-v1|"+RecognitionCache.Version(file)+"|"+Start+"|"+End+"|"+language);
            if(RecognitionCache.TryRead(cache,out string existing))return existing;
            if(!Regex.IsMatch(language??"","^[a-z]{2,5}$"))language="auto";
            using var priority=VideoCompressService.Recognition(ct);
            var script=Path.Combine(AppContext.BaseDirectory,"lib","perform","qwen_voice.py");
            var wav=Path.Combine(Path.GetTempPath(),"kk-q-"+Guid.NewGuid().ToString("N")+".wav");
            try{
                Run(Path.GetDirectoryName(file),$"-ss {Start} -i \"{file}\" -t {End-Start} -vn -ar 16000 -ac 1 -c:a pcm_s16le \"{wav}\"",s=>s.CopyTo(Stream.Null),ct);
                using var p=Process.Start(new ProcessStartInfo(QPython,$"-I -B \"{script}\" \"{QHome}\" \"{wav}\" {language}"){
                    WorkingDirectory=Path.GetDirectoryName(script),UseShellExecute=false,CreateNoWindow=true,
                    StandardOutputEncoding=Encoding.UTF8,RedirectStandardError=true,RedirectStandardOutput=true});
                using var stop=ct.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}});
                var output=p.StandardOutput.ReadToEndAsync();var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                p.WaitForExit();Task.WaitAll(output,errors);ct.ThrowIfCancellationRequested();
                if(p.ExitCode!=0)throw new IOException("千问复听失败");
                RecognitionCache.Save(cache,output.Result);
                return output.Result;
            }finally{if(File.Exists(wav))File.Delete(wav);}
        }
        static readonly SemaphoreSlim CatalogLock=new SemaphoreSlim(1);
        static DateTime nextQuery;
        internal static IEnumerable<(string title,string artist,string source)> CatalogRead(JToken response,bool apple){
            var results=response[apple?"results":"recordings"] as JArray;
            if(results==null)yield break;
            foreach(var row in results.OfType<JObject>().Take(12)){
                string title=(string)row[apple?"trackName":"title"];
                var credit=(row["artist-credit"] as JArray)?.OfType<JObject>().FirstOrDefault();
                string artist=apple?(string)row["artistName"]:(string)credit?["name"]??(string)credit?["artist"]?["name"];
                if(string.IsNullOrWhiteSpace(title)||title.Length>100||title.Any(char.IsControl)||string.IsNullOrWhiteSpace(artist)||artist.Length>100||artist.Any(char.IsControl))continue;
                yield return (title.Trim(),artist.Trim(),apple?"iTunes":"MusicBrainz");
            }
        }
        internal static async Task<List<SongCut>> SearchCatalog(string title,CancellationToken ct){
            var matches=new List<SongCut>();int ok=0;
            await CatalogLock.WaitAsync(ct).ConfigureAwait(false);
            try{
                if(nextQuery>DateTime.UtcNow)await Task.Delay(Math.Max(1,(int)(nextQuery-DateTime.UtcNow).TotalMilliseconds),ct);
                nextQuery=DateTime.UtcNow.AddSeconds(1.1);
                bool appleFound=false;
                foreach(var region in new[]{"","CN","US"}){
                    if(appleFound)break;
                    bool apple=region.Length!=0;
                    var uri=apple?"https://itunes.apple.com/search?media=music&entity=song&limit=12&country="+region+"&term="+Uri.EscapeDataString(title):
                        "https://musicbrainz.org/ws/2/recording?fmt=json&limit=12&query="+Uri.EscapeDataString("recording:\""+title.Replace("\\"," ").Replace("\""," ")+"\"");
                    try{
                        using var req=new HttpRequestMessage(HttpMethod.Get,uri);
                        req.Headers.UserAgent.ParseAdd("KiraKira/2.0 (https://github.com/kaeru214-gua/Kira-Kira)");
                        using var res=await Client.SendAsync(req,ct).ConfigureAwait(false);
                        if(!res.IsSuccessStatusCode)continue;
                        var data=JObject.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                        foreach(var row in CatalogRead(data,apple)){
                            if(apple)appleFound=true;
                            var seen=matches.FirstOrDefault(x=>SameRelease(x.Track,x.Artist,row.title,row.artist));
                            if(seen==null)matches.Add(new SongCut{Track=row.title,Artist=row.artist,Provider=row.source});
                            else if(!seen.Provider.Contains(row.source))seen.Provider+=" + "+row.source;
                        }
                        ok++;
                    }catch(Exception ex)when(!ct.IsCancellationRequested&&(ex is HttpRequestException||ex is Newtonsoft.Json.JsonException||ex is TaskCanceledException)){}
                }
                if(ok==0)throw new IOException("曲目目录暂时不可用，保留当前曲名。");
                return matches.OrderByDescending(x=>SameTitle(title,x.Track)).ThenByDescending(x=>x.Provider.Contains("+")).ToList();
            }finally{CatalogLock.Release();}
        }
        internal static SongCut ReadAcr(JObject obj){
            foreach(var type in new[]{"music","cover_songs","humming"}){
                var row=(obj["metadata"]?[type] as JArray)?.OfType<JObject>().FirstOrDefault();
                var name=(string)row?["title"];
                var artist=(string)(row?["artists"] as JArray)?.OfType<JObject>().FirstOrDefault()?["name"]??"";
                if(string.IsNullOrWhiteSpace(name)||name.Length>100||name.Any(char.IsControl)||artist.Length>100||artist.Any(char.IsControl))continue;
                return new SongCut{Track=name.Trim(),Artist=artist.Trim(),Provider=type=="music"?"ACRCloud":"ACRCloud 翻唱候选"};
            }
            return null;
        }
        internal async Task<SongCut> AcrOnce(string host,string key,string secret,CancellationToken ct){
            if(!Regex.IsMatch(host,@"\Aidentify-[a-z0-9-]+\.acrcloud\.com\z")||string.IsNullOrWhiteSpace(key)||string.IsNullOrWhiteSpace(secret))
                throw new InvalidDataException("请填写 ACRCloud 项目的识别域名和两项密钥。");
            var source=AnalysisCopy(out var file);
            int len=Math.Min(12,source.End-source.Start);
            if(len<3)throw new InvalidDataException("音频过短");
            int pos=source.Start+(source.End-source.Start-len)/2;
            using var clip=new MemoryStream();
            Run(Path.GetDirectoryName(file),$"-ss {pos} -i \"{file}\" -t {len} -vn -ar 16000 -ac 1 -f wav -",s=>s.CopyTo(clip),ct);
            if(clip.Length<10000)throw new IOException("未找到音轨");
            var bytes=clip.ToArray();
            int data=Encoding.ASCII.GetString(bytes,0,Math.Min(256,bytes.Length)).IndexOf("data",StringComparison.Ordinal);
            if(data<12||data+8>=bytes.Length)throw new InvalidDataException("音频格式无效");
            Array.Copy(BitConverter.GetBytes(bytes.Length-8),0,bytes,4,4);
            Array.Copy(BitConverter.GetBytes(bytes.Length-data-8),0,bytes,data+4,4);
            var ts=DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            using var mac=new HMACSHA1(Encoding.UTF8.GetBytes(secret));
            var sign=Convert.ToBase64String(mac.ComputeHash(Encoding.UTF8.GetBytes("POST\n/v1/identify\n"+key+"\naudio\n1\n"+ts)));
            using var form=new MultipartFormDataContent();
            void Field(string k,string v)=>form.Add(new StringContent(v),k);
            Field("access_key",key);Field("timestamp",ts);Field("signature",sign);Field("signature_version","1");
            Field("data_type","audio");Field("sample_bytes",clip.Length.ToString());
            form.Add(new ByteArrayContent(bytes),"sample","sample.wav");
            using var res=await Client.PostAsync("https://"+host+"/v1/identify",form,ct).ConfigureAwait(false);
            res.EnsureSuccessStatusCode();
            var obj=JObject.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            var code=(int?)obj["status"]?["code"];
            if(code!=0&&code!=1001)throw new IOException("ACRCloud 查询失败，状态码 "+code);
            return ReadAcr(obj);
        }
    }
}
