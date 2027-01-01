using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static DateTime shazamWait;
        static string Signature(string path,int at,CancellationToken ct)
        {
            var folder=Path.Combine(AppContext.BaseDirectory,"lib","perform");
            if(!File.Exists(Python()) || !File.Exists(Path.Combine(folder,"signature.py")))throw new IOException("Python "+File.Exists(Python())+" script "+File.Exists(Path.Combine(folder,"signature.py")));
            using(var pcm=new MemoryStream()){
                Run(Path.GetDirectoryName(path),$"-ss {at} -i \"{path}\" -t 12 -vn -ar 16000 -ac 1 -f s16le pipe:1",s=>s.CopyTo(pcm),ct);
                // AAC seeking and resampling can add a few samples at the cut boundary.
                if(pcm.Length<383360 || pcm.Length%2!=0)return null;
                if(pcm.Length>384000)pcm.SetLength(384000);
                var info=new ProcessStartInfo(Python(),"-B -E -s signature.py"){
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                using(var proc=Process.Start(info))
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(ct))
                using(limit.Token.Register(()=>{try{proc.Kill();}catch(InvalidOperationException){}})){
                    limit.CancelAfter(20000);
                    var output=proc.StandardOutput.ReadToEndAsync();
                    var errors=proc.StandardError.ReadToEndAsync();
                    pcm.Position=0;
                    try{pcm.CopyTo(proc.StandardInput.BaseStream);}
                    catch(IOException) when(limit.IsCancellationRequested){ct.ThrowIfCancellationRequested();return null;}
                    proc.StandardInput.Close();
                    proc.WaitForExit();
                    ct.ThrowIfCancellationRequested();
                    if(proc.ExitCode!=0)throw new IOException("Shazam 指纹生成失败 "+proc.ExitCode);
                    var data=JObject.Parse(output.GetAwaiter().GetResult());
                    string uri=(string)data["signature"]?["uri"];
                    if(uri==null || uri.Length>32000 || !uri.StartsWith("data:audio/vnd.shazam.sig",StringComparison.Ordinal))throw new IOException("sig size "+uri?.Length);
                    return new JObject{["timezone"]=(string)data["timezone"],["timestamp"]=(long)data["timestamp"],
                        ["signature"]=new JObject{["uri"]=uri,["samplems"]=(int?)data["signature"]?["samplems"]??throw new InvalidDataException("缺少识曲采样时长")}}.ToString();
                }
            }
        }

        static JObject ShazamTrack(JObject reply)
        {
            if(!(reply["matches"] is JArray matches) || matches.Count==0)return null;
            var track=reply["track"];
            string title=TrackName((string)track?["title"]);
            if(title.Length==0 || title.Length>150)return null;
            string name=Regex.Replace(title,@"(?i)\s*(?:full\s+ver\.?\s*)?[\(\[（]?\s*(?:less\s+vocals?|off\s+vocals?|instrumental|伴奏版?|カラオケ)\s*[\)\]）]?(?:\s*\[bonus track\])?\s*$","").TrimEnd(' ','-');
            if(name.Length==0)return null;
            return new JObject{["title"]=name,["artist"]=(string)track["subtitle"]??"",["backing"]=name!=title,["recording"]=title};
        }

        // Choose one sustained music window per half, staying within the existing two-sample budget.
        int[] sampleWindows;
        int[] WindowsFor(string file,CancellationToken ct){
            if(sampleWindows!=null)return sampleWindows;
            int length=End-Start;
            if(length<24)return sampleWindows=new[]{Math.Max(0,freshLookup?length-12:(length-12)/2)};
            int[] fallback={length/3-6,2*length/3-6};
            if(length>1800)return sampleWindows=fallback;
            try{
                using(var pcm=new MemoryStream()){
                    Run(Path.GetDirectoryName(file),$"-ss {Start} -i \"{file}\" -t {length} -vn -ar 2000 -ac 1 -af lowpass=f=150 -f s16le pipe:1",s=>s.CopyTo(pcm),ct);
                    var bytes=pcm.ToArray();
                    int n=Math.Min(length,bytes.Length/4000);
                    if(n<24)return sampleWindows=fallback;
                    var energy=new double[n];
                    for(int i=0;i<n;i++){
                        for(int j=0;j<2000;j++){
                            double x=BitConverter.ToInt16(bytes,4000*i+j*2);
                            energy[i]+=x*x;
                        }
                        energy[i]=Math.Log(1+energy[i]/2000);
                    }
                    int Pick(int a,int b,int center){
                        var ranked=Enumerable.Range(a,b-a-11)
                            .OrderByDescending(i=>energy.Skip(i).Take(12).OrderBy(x=>x).Skip(1).Take(8).Average()
                                -.8*Math.Abs(i-center)/n).ToArray();
                        // On explicit retry prefer different material, within the same two-request budget.
                        if(freshLookup){
                            int gap=Math.Min(12,(b-a-12+1)/2);
                            foreach(int i in ranked)
                                if(Math.Abs(i-ranked[0])>=gap && energy.Skip(i).Take(12).Count(x=>x>1)>=8)return i;
                        }
                        return ranked[0];
                    }
                    return sampleWindows=new[]{Pick(0,n/2,fallback[0]),Pick(n/2,n,fallback[1])};
                }
            }catch(Exception) when(!ct.IsCancellationRequested){return sampleWindows=fallback;}
        }

        async Task<JObject> ShazamLookup(string path,CancellationToken ct)
        {
            int length=End-Start;
            if(length<12 || DateTime.UtcNow<shazamWait)return null;
            JObject first=null;
            foreach(int at in WindowsFor(path,ct).Select(x=>Start+x)){
                if(at<Start || at+12>End)return null;
                try{
                string data=Signature(path,at,ct);
                if(data==null){if(length<24)break;continue;}
                string url="https://amp.shazam.com/discovery/v5/en/US/iphone/-/tag/"+Guid.NewGuid()+"/"+Guid.NewGuid()+"?sync=true&webv3=true&sampling=true&shazamapiversion=v3";
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct))
                using(var body=new StringContent(data,Encoding.UTF8,"application/json")){
                    timeout.CancelAfter(8000);
                    using(var req=new HttpRequestMessage(HttpMethod.Post,url){Content=body}){
                        req.Headers.UserAgent.ParseAdd("kirakira/2.0");
                        using(var response=await Client.SendAsync(req,timeout.Token).ConfigureAwait(false)){
                            if((int)response.StatusCode==429){shazamWait=DateTime.UtcNow.AddMinutes(10);return first;}
                            response.EnsureSuccessStatusCode();
                            var hit=ShazamTrack(JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false)));
                            if(hit==null){if(length<24)break;continue;}
                            if(first!=null){
                                if(!SameTitle((string)first["title"],(string)hit["title"]))return null;
                                if(!SameArtist((string)first["artist"],(string)hit["artist"]))return first;
                                first["confirmed"]=true;
                            }else first=hit;
                        }
                    }
                }
                }catch(Exception ex) when(!ct.IsCancellationRequested && (ex is HttpRequestException || ex is OperationCanceledException || ex is IOException || ex is Newtonsoft.Json.JsonException)){
                    Serilog.Log.Debug("Shazam 采样未完成 {Kind}",ex.GetType().Name);
                }
                if(length<24)break;
            }
            return first;
        }
    }
}
