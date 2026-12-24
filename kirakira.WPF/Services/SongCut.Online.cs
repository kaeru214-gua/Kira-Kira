using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        public string Artist="", Alignment="", Recognition="";
        static readonly HttpClient Client=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false,UseCookies=false,SslProtocols=System.Security.Authentication.SslProtocols.Tls12 })
            { Timeout=TimeSpan.FromSeconds(18),MaxResponseContentBufferSize=3000000 };

        int samples;
        async Task<JToken> Recognize(string path,int second,string key,CancellationToken ct)
        {
            if(Interlocked.Increment(ref samples)>2) throw new InvalidDataException("该片段已达两次识曲上限，请手填曲名");
            using(var audio=new MemoryStream())
            using(var form=new MultipartFormDataContent())
            {
                Run(Path.GetDirectoryName(path),$"-ss {second} -i \"{path}\" -t 12 -vn -map 0:a:0 -ac 1 -ar 22050 -f wav -",
                    s=>s.CopyTo(audio),ct);
                if(audio.Length<400000) return null;
                var bytes=audio.ToArray();
                // WAV sent to a pipe has sentinel lengths. Supply actual sizes to the service.
                Array.Copy(BitConverter.GetBytes(bytes.Length-8),0,bytes,4,4);
                int chunk=Encoding.ASCII.GetString(bytes,0,Math.Min(256,bytes.Length)).IndexOf("data",StringComparison.Ordinal);
                if(chunk>0) Array.Copy(BitConverter.GetBytes(bytes.Length-chunk-8),0,bytes,chunk+4,4);
                form.Add(new StringContent(string.IsNullOrWhiteSpace(key)?"test":key.Trim()),"api_token");
                form.Add(new ByteArrayContent(bytes),"file","sample.wav");
                using(var response=await Client.PostAsync("https://api.audd.io/",form,ct).ConfigureAwait(false))
                {
                    if((int)response.StatusCode==429) throw new InvalidDataException("AudD 限流，暂停请求一小时");
                    response.EnsureSuccessStatusCode();
                    var json=JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if((string)json["status"]!="success") throw new InvalidDataException("AudD 未受理，请检查额度或令牌");
                    return json["result"] as JObject;
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int LCMapStringW(uint locale,uint flags,string value,int length,StringBuilder result,int size);

        static string Clean(string s)
        {
            var text=Regex.Replace((s??"").Normalize(NormalizationForm.FormKC).ToLowerInvariant(),@"[^\p{L}\p{N}]","");
            if(!Regex.IsMatch(text,@"[\u4e00-\u9fff]")) return text;
            var buffer=new StringBuilder(text.Length*2+1);
            return LCMapStringW(0x804,0x02000000,text,text.Length,buffer,buffer.Capacity)>0?buffer.ToString():text;
        }
        async Task<string[]> FetchLines(CancellationToken ct)
        {
            string query="https://lrclib.net/api/search?track_name="+Uri.EscapeDataString(Track);
            if(Artist!="") query+="&artist_name="+Uri.EscapeDataString(Artist);
            using(var req=new HttpRequestMessage(HttpMethod.Get,query))
            {
                req.Headers.UserAgent.ParseAdd("kirakira/2.0");
                using(var res=await Client.SendAsync(req,ct).ConfigureAwait(false))
                {
                    res.EnsureSuccessStatusCode();
                    var list=JArray.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                    var best=list.Where(x=>Clean((string)x["trackName"])==Clean(Track) &&
                        (Artist=="" || Clean((string)x["artistName"])==Clean(Artist)) &&
                        !string.IsNullOrWhiteSpace((string)x["plainLyrics"]))
                        .OrderBy(x=>Math.Abs(((double?)x["duration"]??0)-(End-Start))).FirstOrDefault();
                    if(best==null) return Array.Empty<string>();
                    return ((string)best["plainLyrics"]).Split('\n').Select(x=>x.Trim())
                        .Where(x=>x.Length>0 && x.Length<=150 && !x.StartsWith("[")).Take(400).ToArray();
                }
            }
        }

        string Voice(string file,CancellationToken ct)
        {
            var dir=Path.Combine(AppContext.BaseDirectory,"lib","whisper");
            string stem=Path.Combine(Path.GetTempPath(),"kira-"+Guid.NewGuid().ToString("N"));
            try
            {
                Run(Path.GetDirectoryName(file),$"-ss {Start} -i \"{file}\" -t {End-Start} -vn -ar 16000 -ac 1 -c:a pcm_s16le \"{stem}.wav\"",s=>s.CopyTo(Stream.Null),ct);
                using(var p=Process.Start(new ProcessStartInfo(Path.Combine(dir,"whisper-cli.exe"),
                    $"-m ggml-base.bin -f \"{stem}.wav\" -of \"{stem}\" -osrt -l auto -ml 24 -sow -sns -t 4 -np")
                    {WorkingDirectory=dir,CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}))
                using(ct.Register(()=>{try { p.Kill(); } catch(InvalidOperationException) {} }))
                {
                    var stdout=p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                    var stderr=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    p.WaitForExit();
                    ct.ThrowIfCancellationRequested();
                    if(p.ExitCode!=0) throw new IOException();
                    return File.ReadAllText(stem+".srt");
                }
            }
            finally { File.Delete(stem+".wav"); File.Delete(stem+".srt"); }
        }

        // Align in performance order, allowing gaps on either side for interludes and omitted verses.
        public static string Align(string transcript,string[] lyrics,int start)
        {
            var segments=Regex.Matches(transcript.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)")
                .Cast<Match>().Take(600).ToArray();
            var words=segments.Select(m=>Clean(m.Groups[3].Value)).ToArray();
            var lines=lyrics.Select(Clean).ToArray();
            int n=words.Length,mCount=lines.Length;
            var dp=new double[n+1,mCount+1];
            var choices=new int[n+1,mCount+1];
            for(int i=1;i<=n;i++)
            for(int j=1;j<=mCount;j++)
            {
                dp[i,j]=dp[i-1,j];
                if(dp[i,j-1]>dp[i,j]) { dp[i,j]=dp[i,j-1]; choices[i,j]=-1; }
                var b=lines[j-1];
                if(b.Length<2) continue;
                string a="";
                for(int k=1;k<=Math.Min(5,i);k++)
                {
                    a=words[i-k]+a;
                    if(a.Length>b.Length*1.6) break;
                    if(a.Length<b.Length*.6) continue;
                    int[] row=new int[b.Length+1];
                    foreach(char ch in a)
                    {
                        int prev=0;
                        for(int l=1;l<=b.Length;l++)
                        {
                            int old=row[l];
                            row[l]=ch==b[l-1]?prev+1:Math.Max(row[l],row[l-1]);
                            prev=old;
                        }
                    }
                    double score=2.0*row[b.Length]/(a.Length+b.Length);
                    if(score<.70 || row[b.Length]<Math.Min(3,b.Length)) continue;
                    double total=dp[i-k,j-1]+score*score*b.Length;
                    if(total>dp[i,j]) {dp[i,j]=total; choices[i,j]=k;}
                }
            }
            var result=new List<string>();
            string At(string stamp)
            {
                var t=TimeSpan.Parse(stamp.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture)+TimeSpan.FromSeconds(start);
                return $"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds/10:00}]";
            }
            for(int i=n,j=mCount;i>0 && j>0;)
            {
                int k=choices[i,j];
                if(k==0) { i--; continue; }
                if(k<0) { j--; continue; }
                result.Add(At(segments[i-1].Groups[2].Value));
                result.Add(At(segments[i-k].Groups[1].Value)+lyrics[j-1]);
                i-=k; j--;
            }
            result.Reverse();
            return result.Count>=2?string.Join("\n",result):"";
        }

        public async Task Enrich(string file,string key,CancellationToken ct,bool identifyOnly=false)
        {
            Alignment="";
            Recognition="";
            try
            {
                if(Track=="")
                {
                    var hit=await Lookup(file,key,ct).ConfigureAwait(false);
                    if(hit==null) { Recognition="未识别，保留原片"; return; }
                    Track=((string)hit["title"]??"").Trim();
                    neteaseId=(long?)hit["neteaseId"]??0; matchedName=Track;
                    Artist=((string)hit["artist"]??"").Trim();
                    if(Track.Length==0 || Track.Length>100 || Track.Any(char.IsControl)) { Track=""; return; }
                }
                if(identifyOnly || !NeedsLyrics) {Recognition="已识别曲名"; return;}
                var local=Path.ChangeExtension(file,".lrc");
                var lines=new List<string>();
                if(File.Exists(local))
                {
                    foreach(var row in File.ReadLines(local))
                    {
                        var stamp=Regex.Match(row,@"\[(\d{1,4}):(\d\d)(?:\.\d+)?\]");
                        if(!stamp.Success) continue;
                        int second=int.Parse(stamp.Groups[1].Value)*60+int.Parse(stamp.Groups[2].Value);
                        var value=Regex.Replace(row,@"\[[^\]]+\]","").Trim();
                        if(second>=Start && second<End && value.Length>0 && value.Length<=150) lines.Add(value);
                        if(lines.Count>=400) break;
                    }
                }
                if(lines.Count<2){
                    try{lines=(await NcmLines(ct).ConfigureAwait(false)).ToList();}
                    catch(Exception) when(!ct.IsCancellationRequested){}
                }
                if(lines.Count<2) lines=(await FetchLines(ct).ConfigureAwait(false)).ToList();
                if(lines.Count==0) {Recognition="未找到歌词"; return;}
                Alignment=Align(Voice(file,ct),lines.ToArray(),Start);
                Recognition=Alignment==""?"人声匹配不足，未加字幕":"已对齐 "+Alignment.Split('\n').Length/2+" 行";
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(InvalidDataException e) { Recognition=e.Message; }
            catch(Exception) { Recognition=Track==""?"在线识曲失败，保留原片":"歌词查询或人声对时失败"; }
        }
    }
}
