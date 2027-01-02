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
                form.Add(new StringContent(key.Trim()),"api_token");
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
        static extern int LCMapStringW(uint locale,uint flags,string value,int length,[System.Runtime.InteropServices.Out] char[] result,int size);

        internal static string Clean(string s)
        {
            var text=Regex.Replace((s??"").Normalize(NormalizationForm.FormKC).ToLowerInvariant(),@"[^\p{L}\p{N}]","");
            return SimplifyChinese(text);
        }
        internal static string SimplifyChinese(string text)
        {
            if(!Regex.IsMatch(text,@"[\u4e00-\u9fff]")) return text;
            // Explicit source length means Windows does not append a NUL terminator.
            var buffer=new char[text.Length*2+1];
            int written=LCMapStringW(0x804,0x02000000,text,text.Length,buffer,buffer.Length);
            return written>0?new string(buffer,0,written):text;
        }
        string preferredScript;
        static string ScriptOf(string[] rows){
            string code=LanguageOf(rows);
            return code=="ko" || code=="ja" || code=="zh"?code:null;
        }
        internal static string[] TitleQueries(string title,CancellationToken ct)
        {
            var raw=TrackName(title);
            if(StarTitle(raw))return new[]{"星の在り処","Hoshi no Arika","星之所在","星のありか"};
            var names=new List<string>{raw};
            var simplified=Clean(raw);
            if(simplified.Length>1 && simplified!=raw && Regex.IsMatch(raw,@"[一-龥]"))names.Add(simplified);
            var main=Regex.Replace(raw,@"[（(【\[].*?[）)】\]]"," ").Trim();
            if(main.Length>0)names.Add(main);
            foreach(Match hint in Regex.Matches(raw,@"[（(【\[]([^）)】\]]+)[）)】\]]")){
                var value=hint.Groups[1].Value.Trim();
                if(value.Length>2 && !Regex.IsMatch(value,@"(?i)live|cover|ver\.|伴奏|纯音乐|翻唱|remix|acoustic|instrumental|karaoke|feat\.|version|edit|piano|guitar|official"))names.Add(value);
            }
            foreach(var token in Regex.Split(main,@"\s+(?:/|／|\||–|—)\s+"))
                if(token.Trim().Length>1)names.Add(token.Trim());
            if(Regex.IsMatch(raw,@"[ぁ-ヿ一-龥]") && File.Exists(Python())){
                var roman=Readings(new[]{main},"ja",ct,true)[0];
                if(Regex.IsMatch(roman,"[A-Za-z]")){
                    names.Add(roman);names.Add(roman.Replace(" ",""));
                }
            }
            return names.Where(x=>x.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(7).ToArray();
        }
        readonly List<string> alternateTitles=new List<string>();
        bool uncertainEdition;
        async Task<string[]> FetchLines(CancellationToken ct)
        {
            Exception last=null;
            foreach(var title in TitleQueries(Track,ct).Concat(alternateTitles).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)){
                try{
                    var rows=await FetchTitle(title,ct).ConfigureAwait(false);
                    if(rows.Length>0)return rows;
                }catch(Exception ex) when(!ct.IsCancellationRequested){last=ex;}
            }
            if(last!=null)throw last;
            return Array.Empty<string>();
        }
        async Task<string[]> FetchTitle(string title,CancellationToken ct)
        {
            bool genie=SameRelease(Track,Artist,"Genie","Girls' Generation");
            string query="https://lrclib.net/api/search?track_name="+Uri.EscapeDataString(genie?"Genie":title);
            if(genie) query+="&artist_name="+Uri.EscapeDataString(genie?"Girls' Generation":Artist);
            using(var req=new HttpRequestMessage(HttpMethod.Get,query))
            {
                req.Headers.UserAgent.ParseAdd("kirakira/2.0");
                using(var res=await Client.SendAsync(req,ct).ConfigureAwait(false))
                {
                    res.EnsureSuccessStatusCode();
                    var list=JArray.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                    string[] Lines(JToken x)=>(!string.IsNullOrWhiteSpace((string)x["syncedLyrics"])?(string)x["syncedLyrics"]!:((string)x["plainLyrics"]??"")).Split('\n');
                    var best=list.Where(x=>(SameTitle((string)x["trackName"],title) && (Artist=="" || SameArtist(Artist,(string)x["artistName"]) || StarTitle(title)) || SameRelease(Track,Artist,(string)x["trackName"],(string)x["artistName"])) &&
                        (!string.IsNullOrWhiteSpace((string)x["plainLyrics"]) || !string.IsNullOrWhiteSpace((string)x["syncedLyrics"])))
                        .OrderByDescending(x=>preferredScript!=null && ScriptOf(Lines(x))==preferredScript).ThenByDescending(x=>!string.IsNullOrWhiteSpace((string)x["syncedLyrics"])).ThenBy(x=>Math.Abs(((double?)x["duration"]??0)-(End-Start))).FirstOrDefault();
                    if(best==null) return Array.Empty<string>();
                    if(!SameArtist(Artist,(string)best["artistName"]))uncertainEdition=true;
                    return Lines(best);
                }
            }
        }

        string Voice(string file,CancellationToken ct,string language="auto")
            =>RecognizeVocal(file,ct,language,false);

        internal static Dictionary<int,double> Uncertain(string json)
        {
            var scores=new Dictionary<int,double>();
            foreach(var row in JObject.Parse(json)["transcription"]??new JArray()){
                var words=(row["tokens"]??new JArray()).Where(t=>
                    !((string?)t["text"]??"").StartsWith("[_")&&Regex.IsMatch((string?)t["text"]??"",@"[\p{L}\p{N}\uFFFD]"))
                    .Select(t=>(double?)t["p"]??1).ToArray();
                if(words.Length>=2&&(words.Average()<.64||words.Count(p=>p<.40)>=2)&&
                    int.TryParse(row["offsets"]?["from"]?.ToString(),out var offset))scores[offset]=words.Average();
            }
            return scores;
        }
        // Millisecond word boundaries for editable speech only. Invalid or split byte tokens
        // fall back to even spacing instead of attaching timings to different text.
        internal Dictionary<int,int[]> SpeechTimes=new Dictionary<int,int[]>();
        internal static Dictionary<int,int[]> ReadSpeechTimes(string json){
            var result=new Dictionary<int,int[]>();
            foreach(var row in JObject.Parse(json)["transcription"]??new JArray()){
                int from=(int?)row["offsets"]?["from"]??-1,to=(int?)row["offsets"]?["to"]??-1;
                if(from<0||to<=from)continue;
                var words=(row["tokens"]??new JArray()).Where(x=>!((string)x["text"]??"").StartsWith("[_")).ToList();
                string combined=string.Concat(words.Select(x=>(string)x["text"]));
                if(combined.Contains("\uFFFD")||combined.Trim()!=((string)row["text"]??"").Trim())continue;
                int skip=combined.Length-combined.TrimStart().Length;
                var ends=new List<int>();
                int cursor=0,valid=0;
                foreach(var word in words){
                    string part=(string)word["text"]??"";
                    int start=Math.Max(cursor,((int?)word["offsets"]?["from"]??from)-from);
                    int end=Math.Min(to-from,((int?)word["offsets"]?["to"]??from)-from);
                    if(end>start)valid++;
                    for(int i=1;i<=part.Length;i++)
                        ends.Add(end>start?start+(end-start)*i/part.Length:cursor);
                    cursor=Math.Max(cursor,end);
                }
                if(valid>=2 && cursor>=(to-from)*.55)result[from]=ends.Skip(skip).Take(combined.Trim().Length).ToArray();
            }
            return result;
        }
        internal string RecognizeVocal(string file,CancellationToken ct,string language,bool isolated,bool quick=false,bool band=false,double? clipFrom=null,double? clipUntil=null,Dictionary<int,double>? weak=null,bool secondPass=false)
        {
            var dir=Path.Combine(AppContext.BaseDirectory,"lib","whisper");
            var model=(!quick && isolated && (End-Start>=3||secondPass) && ModelDepot.Installed(1))?ModelDepot.Existing(1):
                !quick && (End-Start>=12||secondPass) && ModelDepot.Installed(0)?ModelDepot.Existing(0):Path.Combine(dir,"ggml-base.bin");
            string stem=Path.Combine(Path.GetTempPath(),"kira-"+Guid.NewGuid().ToString("N"));
            try
            {
                var from=clipFrom??Start;
                var length=(clipUntil??End)-from;
                ct.ThrowIfCancellationRequested();
                var engine=Path.Combine(dir,"whisper-cli.exe");
                var options=(clipFrom.HasValue?"whisper-speech-v2|":"whisper-v1|")+RecognitionCache.Version(model)+"|"+
                    RecognitionCache.Version(engine)+"|"+language+"|"+quick+"|"+clipFrom.HasValue+"|";
                string SegmentKey()=>RecognitionCache.Key("segment-index-v1|"+options+RecognitionCache.Version(file)+"|"+
                    ClipLayer.N(from)+"|"+ClipLayer.N(length)+"|"+band);
                // The pointer is written last. A crashed or expired batch is recomputed.
                var segment=SegmentKey();
                bool Recall(string key,out string text){
                    if(!RecognitionCache.TryRead(key,out text))return false;
                    try{
                        if(clipFrom.HasValue){
                            if(!RecognitionCache.TryRead(RecognitionCache.Key("words-v1|"+key),out var times))return false;
                            SpeechTimes=Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<int,int[]>>(times)??new Dictionary<int,int[]>();
                        }
                        if(weak!=null){
                            if(!RecognitionCache.TryRead(RecognitionCache.Key("weak-v1|"+key),out var scores))return false;
                            var values=Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<int,double>>(scores);
                            if(values==null)return false;
                            foreach(var pair in values)weak[pair.Key]=pair.Value;
                        }
                        return true;
                    }catch(Newtonsoft.Json.JsonException){SpeechTimes.Clear();return false;}
                }
                if(RecognitionCache.TryRead(segment,out var pointer)){
                    if(pointer=="silent")return "";
                    if(pointer.Length==64&&Recall(pointer,out var complete))return complete;
                }
                Run(Path.GetDirectoryName(file),$"-ss {ClipLayer.N(from)} -i \"{file}\" -t {ClipLayer.N(length)} -vn {(band?"-af highpass=f=120,lowpass=f=4200":"")} -ar 16000 -ac 1 -c:a pcm_s16le \"{stem}.wav\"",s=>s.CopyTo(Stream.Null),ct);
                string cacheKey;
                using(var hash=System.Security.Cryptography.SHA256.Create())
                using(var audio=File.OpenRead(stem+".wav")){
                    ct.ThrowIfCancellationRequested();
                    if(RecognitionCache.Silent(audio)){
                        if(segment==SegmentKey())RecognitionCache.Save(segment,"silent");
                        return "";
                    }
                    audio.Position=0;
                    cacheKey=RecognitionCache.Key(options+BitConverter.ToString(hash.ComputeHash(audio)));
                }
                var timesKey=RecognitionCache.Key("words-v1|"+cacheKey);
                var scoresKey=RecognitionCache.Key("weak-v1|"+cacheKey);
                if(Recall(cacheKey,out var saved)){
                    if(segment==SegmentKey())RecognitionCache.Save(segment,cacheKey);
                    return saved;
                }
                using var priority=VideoCompressService.Recognition(ct);
                using(var p=Process.Start(new ProcessStartInfo(Path.Combine(dir,"whisper-cli.exe"),
                    $"-m \"{Path.GetFileName(model)}\" -bs {(quick?1:3)} -bo {(quick?1:3)} -f \"{stem}.wav\" -of \"{stem}\" -osrt {(clipFrom.HasValue?"-ojf":"")} -l {language} -ml 24 {(clipFrom.HasValue?"":"-sow")} -sns -t {LocalInference.SpeechThreads(quick)} -np")
                    {WorkingDirectory=Path.GetDirectoryName(model),CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}))
                using(ct.Register(()=>{try { p.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} }))
                {
                    if(LocalInference.Recording)LocalInference.Background(p,true);
                    var stdout=p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                    var stderr=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    p.WaitForExit();
                    System.Threading.Tasks.Task.WhenAll(stdout,stderr).GetAwaiter().GetResult();
                    ct.ThrowIfCancellationRequested();
                    if(p.ExitCode!=0 || !File.Exists(stem+".srt")) throw new IOException("语音识别失败，请检查本机模型和临时目录。错误码 "+p.ExitCode);
                    var result=File.ReadAllText(stem+".srt");
                    ct.ThrowIfCancellationRequested();
                    if(clipFrom.HasValue&&File.Exists(stem+".json")){
                        try{
                            var detail=File.ReadAllText(stem+".json");
                            var scores=Uncertain(detail);
                            if(weak!=null)foreach(var pair in scores)weak[pair.Key]=pair.Value;
                            RecognitionCache.Save(scoresKey,Newtonsoft.Json.JsonConvert.SerializeObject(scores));
                            SpeechTimes=ReadSpeechTimes(detail);
                            RecognitionCache.Save(timesKey,Newtonsoft.Json.JsonConvert.SerializeObject(SpeechTimes));
                        }catch(Newtonsoft.Json.JsonException){ /* SRT remains usable without token scores. */ }
                    }
                    if(result.Contains("-->")){
                        RecognitionCache.Save(cacheKey,result);
                        if(segment==SegmentKey())RecognitionCache.Save(segment,cacheKey);
                    }
                    return result;
                }
            }
            finally { File.Delete(stem+".wav"); File.Delete(stem+".srt"); File.Delete(stem+".json"); }
        }

        // Align in performance order, allowing gaps on either side for interludes and omitted verses.
        public static string Align(string transcript,string[] lyrics,int start)
            =>AlignTimed(transcript,lyrics,start,TimeSpan.MaxValue.TotalSeconds,out _);

        static string AlignTimed(string transcript,string[] lyrics,int start,double duration,out int direct,double threshold=.78,CancellationToken token=default,bool phonetic=false)
        {
            return AlignEvidence(transcript,lyrics,start,duration,out direct,out _,threshold,token,phonetic);
        }

        static string AlignEvidence(string transcript,string[] lyrics,int start,double duration,out int direct,out bool splitReview,double threshold,CancellationToken token,bool phonetic)
        {
            direct=0;splitReview=false;
            var clock=new SortedDictionary<int,string>();
            foreach(var row in lyrics)
                foreach(Match stamp in Stamp.Matches(row))
                    clock[(int.Parse(stamp.Groups[1].Value)*60+int.Parse(stamp.Groups[2].Value))*1000+
                        int.Parse(stamp.Groups[3].Value.PadRight(3,'0'))]=LyricText(row);
            var timed=clock.Where(x=>x.Value.Length>0).Take(400).ToArray();
            lyrics=timed.Length>=3?timed.Select(x=>x.Value).ToArray():TextLines(string.Join("\n",lyrics));
            var segments=Regex.Matches(transcript.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)")
                .Cast<Match>().Take(600).ToArray();
            var words=segments.Select(m=>Clean(m.Groups[3].Value)).ToArray();
            for(int i=2;i<words.Length;i++){
                if(words[i].Length>0 && words[i]==words[i-1] && words[i]==words[i-2]){
                    int end=i+1;
                    while(end<words.Length && words[end]==words[i])end++;
                    for(int r=i-2;r<end;r++)words[r]="";
                    i=end-1;
                }
            }
            var lines=lyrics.Select(Clean).ToArray();
            if(phonetic){
                var keys=Readings(words.Concat(lines).ToArray(),"ja",token);
                words=keys.Take(words.Length).ToArray();
                lines=keys.Skip(words.Length).ToArray();
            }
            string Kana(string value)=>new string(value.Select(ch=>ch>=0x30A1 && ch<=0x30F6?(char)(ch-96):ch).ToArray());
            words=words.Select(Kana).ToArray();
            lines=lines.Select(Kana).ToArray();
            int n=words.Length,mCount=lines.Length;
            double Seconds(string stamp)=>TimeSpan.Parse(stamp.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalSeconds;
            var begins=segments.Select(x=>Seconds(x.Groups[1].Value)).ToArray();
            var ends=segments.Select(x=>Seconds(x.Groups[2].Value)).ToArray();

            // Compute all prefix scores once per candidate, in both directions. A split
            // inside a speech segment must have independent support on BOTH sides.
            int[] Prefixes(string text,string target,bool reverse){
                var lcs=new int[target.Length+1];
                var scores=new int[text.Length+1];
                for(int u=1;u<=text.Length;u++){
                    char ch=text[reverse?text.Length-u:u-1];
                    int prev=0;
                    for(int v=1;v<=target.Length;v++){
                        int old=lcs[v];
                        lcs[v]=ch==target[reverse?target.Length-v:v-1]?prev+1:Math.Max(old,lcs[v-1]);
                        prev=old;
                    }
                    scores[u]=lcs[target.Length];
                }
                return scores;
            }
            // Free prefix/suffix only. Every internal edit costs a character. Never
            // credit an adjacent line, the backing track timestamp, or a short catchword.
            var cropped=new Dictionary<(int,int),(double begin,double end)>();
            (int lo,int hi,double confidence) Inside(string text,string target){
                if(target.Length<5 || target.Length>96 || text.Length>150 ||
                    text.Length<target.Length*.82 || text.Length>target.Length*3)return default;
                int at=text.IndexOf(target,StringComparison.Ordinal);
                if(at>=0)return (at,at+target.Length,1);
                if(target.Length<7)return default;
                int budget=target.Length/5;
                int best=budget+1,left=0,right=0;
                var dist=new int[target.Length+1];var from=new int[dist.Length];
                for(int j=1;j<dist.Length;j++)dist[j]=j;
                for(int h=1;h<=text.Length;h++){
                    int prev=0,startAt=h-1;
                    from[0]=h;
                    for(int j=1;j<dist.Length;j++){
                        int cost=prev+(text[h-1]==target[j-1]?0:1),lo=startAt;
                        if(dist[j]+1<cost){cost=dist[j]+1;lo=from[j];}
                        if(dist[j-1]+1<cost){cost=dist[j-1]+1;lo=from[j-1];}
                        prev=dist[j];startAt=from[j];
                        dist[j]=cost;from[j]=lo;
                    }
                    if(dist[target.Length]<best){
                        best=dist[target.Length];left=from[target.Length];right=h;
                    }
                }
                return best>budget?default:(left,right,1.0-best/(double)target.Length);
            }
            var boundaries=new Dictionary<(int,int),double>();
            // A speech segment may cross the boundary between two consecutive lines.
            var dp=new double[n+1,mCount+1];
            var choices=new int[n+1,mCount+1];
            for(int i=1;i<=n;i++)
            for(int j=1;j<=mCount;j++)
            {
                if(j==1)token.ThrowIfCancellationRequested();
                dp[i,j]=dp[i-1,j];
                if(dp[i,j-1]>dp[i,j]) { dp[i,j]=dp[i,j-1]; choices[i,j]=-1; }
                var b=lines[j-1];
                if(b.Length<2) continue;
                string a="";
                for(int k=1;k<=Math.Min(5,i);k++)
                {
                    int first=i-k;
                    if(words[first].Length==0 || (k>1 && begins[first+1]-ends[first]>1.2))break;
                    a=words[first]+a;
                    double span=ends[i-1]-begins[first];
                    if(span>18 || ends[i-1]>duration+.05)break;
                    if(span<=0)continue;
                    if(j>=2 && span>=1 && lines[j-2].Length>=2){
                        string left=lines[j-2];
                        int length=left.Length+b.Length;
                        bool exact=k==1 && a.Length==length && a==left+b;
                        if(exact || (left.Length>=4 && b.Length>=4 && a.Length<=160 &&
                            a.Length>=length*.8 && a.Length<=length*1.25 && span>=1.5 &&
                            dp[first,j-2]+length>dp[i,j])){
                            int split=left.Length;
                            double quality=exact?1:0;
                            if(!exact){
                                var prefix=Prefixes(a,left,false);
                                var suffix=Prefixes(a,b,true);
                                for(int cut=4;cut<=a.Length-4;cut++){
                                    double min=Math.Max(.84,threshold);
                                    if(2d*prefix[cut]/(cut+left.Length)<min ||
                                       2d*suffix[a.Length-cut]/(a.Length-cut+b.Length)<min)continue;
                                    double ratio=2d*(prefix[cut]+suffix[a.Length-cut])/(a.Length+length);
                                    if(ratio>=Math.Max(.88,threshold)&&ratio>quality){quality=ratio;split=cut;}
                                }
                            }
                            double combined=dp[first,j-2]+quality*quality*length;
                            if(quality>0 && combined>dp[i,j]){
                                int part=first,chars=split;
                                while(part<i-1 && chars>words[part].Length)chars-=words[part++].Length;
                                // A split already on a segment boundary is handled by the normal path.
                                if(chars<words[part].Length && ends[part]>begins[part]){
                                    double mid=begins[part]+(ends[part]-begins[part])*chars/words[part].Length;
                                    if(timed.Length>=3){
                                        double suggested=begins[first]+(timed[j-1].Key-timed[j-2].Key)/1000d;
                                        if(suggested>begins[first]+.35 && suggested<ends[i-1]-.35 &&
                                            (exact||Math.Abs(suggested-mid)<=.8))mid=suggested;
                                    }
                                    if(mid>=begins[first]+.35 && mid<=ends[i-1]-.35){
                                        dp[i,j]=combined;choices[i,j]=-k-1;boundaries[(i,j)]=mid;
                                    }
                                }
                            }
                        }
                    }
                    if(!phonetic && a.Length>=b.Length+1 && b.Length>=5 &&
                        dp[first,j-1]+b.Length*.94>dp[i,j] && span>=.6){
                        var piece=Inside(a,b);
                        int tail=a.Length-piece.hi;
                        if(piece.confidence>=Math.Max(.8,threshold) && piece.lo<words[first].Length &&
                           tail<words[i-1].Length && (piece.lo>0||tail>0)){
                            double begin=begins[first]+(ends[first]-begins[first])*piece.lo/words[first].Length;
                            double end=ends[i-1]-(ends[i-1]-begins[i-1])*tail/words[i-1].Length;
                            double combined=dp[first,j-1]+piece.confidence*piece.confidence*b.Length*.94;
                            if(end-begin>=.55 && combined>dp[i,j]){
                                dp[i,j]=combined;choices[i,j]=k;cropped[(i,j)]=(begin,end);
                            }
                        }
                    }
                    if(a.Length>b.Length*1.6)continue;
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
                    if(score<threshold || row[b.Length]<Math.Min(3,b.Length)) continue;
                    double total=dp[i-k,j-1]+score*score*b.Length;
                    if(total>dp[i,j]) {dp[i,j]=total; choices[i,j]=k;cropped.Remove((i,j));}
                }
            }
            var result=new List<string>();
            var anchors=new List<(int line,double delta)>();
            string At(string stamp)
            {
                var t=TimeSpan.Parse(stamp.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture)+TimeSpan.FromSeconds(start);
                return $"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds/10:00}]";
            }
            for(int i=n,j=mCount;i>0 && j>0;)
            {
                int k=choices[i,j];
                if(k==0) { i--; continue; }
                if(k<=-2){
                    int consumed=-k-1;
                    if(consumed>1 || words[i-1]!=lines[j-2]+lines[j-1])splitReview=true;
                    string first=segments[i-consumed].Groups[1].Value,last=segments[i-1].Groups[2].Value;
                    var from=TimeSpan.FromSeconds(begins[i-consumed]);
                    var mid=TimeSpan.FromSeconds(boundaries[(i,j)]);
                    if(timed.Length>=3){
                        anchors.Add((j-1,mid.TotalMilliseconds-timed[j-1].Key));
                        anchors.Add((j-2,from.TotalMilliseconds-timed[j-2].Key));
                    }
                    string boundary=At(mid.ToString(@"hh\:mm\:ss\,fff"));
                    result.Add(At(last));result.Add(boundary+lyrics[j-1]);
                    result.Add(boundary);result.Add(At(first)+lyrics[j-2]);
                    i-=consumed;j-=2;continue;
                }
                if(k<0) { j--; continue; }
                if(cropped.TryGetValue((i,j),out var cut)){
                    splitReview=true;
                    if(timed.Length>=3)anchors.Add((j-1,cut.begin*1000-timed[j-1].Key));
                    result.Add(At(TimeSpan.FromSeconds(cut.end).ToString(@"hh\:mm\:ss\,fff")));
                    result.Add(At(TimeSpan.FromSeconds(cut.begin).ToString(@"hh\:mm\:ss\,fff"))+lyrics[j-1]);
                    i-=k;j--;continue;
                }
                if(timed.Length>=3)
                    anchors.Add((j-1,TimeSpan.Parse(segments[i-k].Groups[1].Value.Replace(',','.'),
                        System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds-timed[j-1].Key));
                result.Add(At(segments[i-1].Groups[2].Value));
                result.Add(At(segments[i-k].Groups[1].Value)+lyrics[j-1]);
                i-=k; j--;
            }
            result.Reverse();
            direct=result.Count/2;
            // The song clock locates candidates only. Never emit unobserved verses.
            if(anchors.Count>=3){
                var median=anchors.Select(x=>x.delta).OrderBy(x=>x).ElementAt(anchors.Count/2);
                anchors.Reverse();
                for(int i=anchors.Count-1;i>=0;i--)
                    if(Math.Abs(anchors[i].delta-median)>3000 &&
                        !anchors.Any(x=>x.line!=anchors[i].line && Math.Abs(x.line-anchors[i].line)<=3 &&
                            Math.Abs(x.delta-anchors[i].delta)<1600))result.RemoveRange(i*2,2);
                direct=result.Count/2;
            }
            string output=result.Count>=2?string.Join("\n",result):"";
            if(!phonetic && threshold<=.78 && direct<lines.Length){
                output=FillFromSpeech(lines,lyrics,words,begins,ends,start,duration,output,token,out int more);
                if(more>0){splitReview=true;direct+=more;}
            }
            return output;
        }

        // Long musical passages sometimes collapse into repeated tokens. Restart the
        // decoder on short independent windows, preserving the original cue clock.
        internal static bool SparseVoice(string text,int duration){
            if(duration<52||duration>600)return false;
            var lines=Regex.Matches(text.Replace("\r",""),@"(?m) --> [^\n]+\n([^\n]+)")
                .Cast<Match>().Select(x=>Clean(x.Groups[1].Value)).Where(x=>x.Length>=2).Take(600).ToArray();
            return lines.Length*7<duration||lines.Distinct().Count()*2<lines.Length;
        }

        bool detailedReview;
        string[][] suppliedEditions;
        internal static string LimitRepeats(string[] candidate,string aligned,int start,int? origin,out int hits){
            var limit=EditionRows(candidate).GroupBy(Clean).ToDictionary(g=>g.Key,g=>g.Count());
            var times=candidate.SelectMany(r=>Stamp.Matches(r).Cast<Match>().Select(m=>(key:Clean(LyricText(r)),at:TickOf(m)+(origin??0)/10)))
                .GroupBy(r=>r.key).ToDictionary(g=>g.Key,g=>g.Select(x=>x.at).ToArray());
            var keep=CuePairs(aligned,start).GroupBy(r=>r.key).SelectMany(g=>{
                if(!limit.TryGetValue(g.Key,out var count))return g.Take(0);
                return origin.HasValue&&times.TryGetValue(g.Key,out var stamps)?
                    g.OrderBy(r=>stamps.Min(t=>Math.Abs(r.a-t))).Take(count):g.Take(count);
            }).OrderBy(r=>r.a).ToList();
            hits=keep.Count;return string.Join("\n",keep.Select(r=>r.raw));
        }
        string SeparateForRecognition(string file,CancellationToken token){
            if(!File.Exists(Python())||!ModelDepot.Installed(3))return null;
            using var priority=VideoCompressService.Recognition(token);
            return Separate(file,token);
        }
        internal string ShortPass(string file,string language,CancellationToken token){
            var buffer=new System.Text.StringBuilder();
            for(int left=Start;left<End;left+=26){
                token.ThrowIfCancellationRequested();
                var part=new SongCut{Start=left,End=Math.Min(End,left+26)};
                if(part.End-left<3)break;
                var raw=part.RecognizeVocal(file,token,language,false,true);
                foreach(Match m in Regex.Matches(raw.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)")){
                    TimeSpan Read(int i)=>TimeSpan.Parse(m.Groups[i].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                    var a=Read(1);var b=Read(2);
                    if(b<=a||b.TotalSeconds>part.End-left+.05)continue;
                    var offset=TimeSpan.FromSeconds(left-Start);
                    buffer.AppendLine((a+offset).ToString(@"hh\:mm\:ss\,fff")+" --> "+(b+offset).ToString(@"hh\:mm\:ss\,fff"));
                    buffer.AppendLine(m.Groups[3].Value).AppendLine();
                }
            }
            return buffer.ToString();
        }

        // Rank complete editions, never pool different translations. A high
        // count from a long duplicate-heavy release is not by itself a better fit.
        internal static double EditionFit(string track,int start,int total,int assisted){
            var list=CuePairs(track,start);
            if(total<=0||list.Count==0)return double.NegativeInfinity;
            int unique=list.Select(x=>x.key).Distinct().Count();
            double reliable=Math.Max(0,list.Count-assisted);
            double coverage=Math.Min(1,(reliable+.3*assisted)/total);
            return reliable+.24*assisted+.12*unique+Math.Min(8,reliable*.45)*coverage;
        }

        internal static List<(int first,int last)> GapBatches(double[] times,double[] known,double until){
            var groups=new List<(int first,int last)>();
            for(int i=0;i<times.Length;){
                bool Missing(int k)=>times[k]>=0&&times[k]<until&&!known.Any(x=>Math.Abs(x-times[k])<.75);
                if(!Missing(i)){i++;continue;}
                int last=i;
                while(last+1<times.Length&&Missing(last+1)&&times[last+1]-times[i]<=12&&times[last+1]-times[last]<7)last++;
                groups.Add((i,last));i=last+1;
            }
            return groups;
        }

        // Retry missing lines in isolation. The LRC clock bounds the search, never authorizes text.
        string RetryMissing(string file,string[] candidate,string first,CancellationToken ct,out int count,string stem=null,bool localClock=false,int? offsetMs=null)
        {
            var cues=first.Split('\n');
            count=cues.Length/2;
            if(count<3 && !localClock && !offsetMs.HasValue)return first;
            double Seconds(Match m)=>int.Parse(m.Groups[1].Value)*60+
                int.Parse(m.Groups[2].Value)+int.Parse(m.Groups[3].Value.PadRight(3,'0'))/1000.0;
            var rows=candidate.SelectMany(row=>Stamp.Matches(row).Cast<Match>()
                .Select(m=>(time:Seconds(m),text:LyricText(row)))).Where(x=>x.text!="")
                .OrderBy(x=>x.time).Take(400).ToArray();
            if(rows.Length<=count)return first;
            var found=new SortedDictionary<int,(double a,double b,string text)>();
            for(int i=0;i+1<cues.Length;i+=2){
                var a=Stamp.Match(cues[i]);
                var b=Stamp.Match(cues[i+1]);
                found[i/2]=(Seconds(a),Seconds(b),cues[i].Substring(a.Length));
            }
            var offsets=new List<double>();
            foreach(var cue in found.Values){
                var hits=rows.Where(x=>x.text==cue.text).Take(2).ToArray();
                if(hits.Length==1)offsets.Add(cue.a-hits[0].time);
            }
            if(offsets.Count<3 && !localClock && !offsetMs.HasValue)return first;
            offsets.Sort();
            double shift=localClock?0:offsetMs.HasValue?Start+offsetMs.Value/1000d:offsets[offsets.Count/2];
            if(!localClock && !offsetMs.HasValue && offsets.Count(x=>Math.Abs(x-shift)<1.6)<3)return first;
            var merged=found.Values.ToList();
            // Re-open adjacent holes together. This preserves musical context and
            // avoids launching a model for each short line in a silent passage.
            double[] clock=rows.Select(r=>r.time+shift-Start).ToArray();
            var groups=GapBatches(clock,merged.Select(x=>x.a-Start).ToArray(),End-Start);
            var language=LanguageOf(candidate);
            foreach(var gap in groups.Take(detailedReview?32:12)){
                int i=gap.first;
                if(gap.last>i){
                    int begin=Math.Max(0,(int)Math.Floor(clock[i]-.8));
                    double stop=gap.last+1<rows.Length?clock[gap.last+1]:End-Start;
                    int finish=Math.Min(End-Start,(int)Math.Ceiling(Math.Min(stop+.6,clock[gap.last]+8)));
                    if(finish-begin<3)continue;
                    int shiftSource=stem==null?Start:0;
                    var retry=new SongCut{Start=begin+shiftSource,End=finish+shiftSource};
                    string voiceGroup;
                    try{voiceGroup=retry.RecognizeVocal(stem??file,ct,language,false,true);}
                    catch(IOException){ct.ThrowIfCancellationRequested();continue;}
                    var alignedGroup=AlignEvidence(voiceGroup,rows.Skip(i).Take(gap.last-i+1).Select(x=>x.text).ToArray(),
                        Start+begin,finish-begin,out _,out _,.78,ct,false);
                    foreach(var cue in CuePairs(alignedGroup,Start)){
                        double l=cue.a/100d,r=cue.b/100d;
                        if(r-l<.4||l<0||r>End-Start||!Enumerable.Range(i,gap.last-i+1)
                            .Any(j=>Clean(rows[j].text)==cue.key&&Math.Abs(clock[j]-l)<=1.65))continue;
                        if(merged.Any(x=>x.a<Start+r&&x.b>Start+l||Clean(x.text)==cue.key&&Math.Abs(x.a-Start-l)<2))continue;
                        merged.Add((Start+l,Start+r,LyricText(cue.raw.Split('\n')[0])));
                        assistedAt.Add(cue.a);
                    }
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                var row=rows[i];
                double expected=row.time+shift;
                if(expected<Start || expected>=End || merged.Any(x=>Math.Abs(x.a-expected)<.35 || (x.text==row.text && Math.Abs(x.a-expected)<2)))continue;
                double until=i+1<rows.Length?rows[i+1].time+shift:End;
                int left=Math.Max(Start,(int)Math.Floor(expected-.5));
                int right=Math.Min(End,(int)Math.Ceiling(Math.Min(until+.25,expected+11)));
                if(right-left<2)continue;
                int origin=stem==null?0:Start;
                var slice=new SongCut{Start=left-origin,End=right-origin};
                string voice;
                try{voice=slice.Voice(stem??file,ct,language);}
                catch(IOException){continue;}
                var match=AlignEvidence(voice,new[]{row.text},left,right-left,out int hits,out bool estimate,.78,ct,false);
                if(hits!=1)continue;
                var times=Stamp.Matches(match);
                double a=Seconds(times[0]),b=Seconds(times[1]);
                if(Math.Abs(a-expected)>1.8 || b-a<.4)continue;
                // Short recognizer windows commonly include silence on both sides.
                foreach(var prev in merged){
                    if(prev.a<expected)a=Math.Max(a,prev.b);
                    else b=Math.Min(b,prev.a);
                }
                if(b-a<.4 || a>expected+1.8)continue;
                assistedAt.Add((int)Math.Round((a-Start)*100));
                merged.Add((a,b,row.text));
            }
            count=merged.Count;
            string Tag(double seconds){
                long t=(long)Math.Round(seconds*100);
                return $"[{t/6000:00}:{t/100%60:00}.{t%100:00}]";
            }
            return string.Join("\n",merged.OrderBy(x=>x.a).Select(x=>Tag(x.a)+x.text+"\n"+Tag(x.b)));
        }

        // Each input consists of start/text + end pairs from the same lyric edition.
        // Never invent text for a missing verse or replace an existing interval.
        internal static string MergeEvidence(string primary,string extra,out int count){
            int Tick(Match m)=>(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*1000+
                int.Parse(m.Groups[3].Value.PadRight(3,'0'));
            var rows=new List<(int a,int b,string key,string pair)>();
            foreach(var track in new[]{primary,extra}){
                var lines=track.Split('\n');
                for(int i=0;i+1<lines.Length;i+=2){
                    var l=Stamp.Match(lines[i]);var r=Stamp.Match(lines[i+1]);
                    if(!l.Success || !r.Success)continue;
                    int a=Tick(l),b=Tick(r);
                    var key=Clean(lines[i].Substring(l.Length));
                    if(b<=a || key.Length==0)continue;
                    if(track!=primary && rows.Any(x=>(x.a<b && x.b>a) ||
                        (x.key==key && Math.Abs(a-x.a)<1200)))continue;
                    rows.Add((a,b,key,lines[i]+"\n"+lines[i+1]));
                }
                if(primary==extra)break;
            }
            count=rows.Count;
            return string.Join("\n",rows.OrderBy(x=>x.a).Select(x=>x.pair));
        }

        // Add only voiced gaps on an anchored clock. These cues always require review.
        string ReviewGaps(string aligned, int limit, out int count)
        {
            int Tick(Match m)=>(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value)-Start)*100+
                int.Parse(m.Groups[3].Value.PadRight(3,'0'))/10;
            string Tag(int t)=>ClockTag(Start*100+t);
            var lines=aligned.Split('\n');
            var rows=new List<(int a,int b,string key,string pair)>();
            for(int i=0;i+1<lines.Length;i+=2)
                rows.Add((Tick(Stamp.Match(lines[i])),Tick(Stamp.Match(lines[i+1])),Clean(LyricText(lines[i])),lines[i]+"\n"+lines[i+1]));
            assistedAt.RemoveAll(t=>!rows.Any(r=>r.a==t));
            var anchors=rows.Where(r=>!assistedAt.Contains(r.a) && draftRows.Any(d=>
                Clean(d.text)==r.key && Math.Abs(d.begin-r.a)<=150)).ToArray();
            if(anchors.Select(r=>r.key).Distinct().Count()>=3){
                foreach(var d in draftRows){
                    if(rows.Count>=limit)break;
                    var key=Clean(d.text);
                    if(key.Length==0 || rows.Any(r=>r.key==key && r.b>d.begin-75 && r.a<d.end+75))continue;
                    if(!anchors.Any(r=>Math.Abs(r.a-d.begin)<=2000))continue;
                    int a=d.begin,b=Math.Min(d.end,(End-Start)*100);
                    foreach(var r in rows){
                        if(r.a<=a)a=Math.Max(a,r.b);
                        else b=Math.Min(b,r.a);
                    }
                    if(b-a<Math.Max(45,(d.end-d.begin)/2))continue;
                    rows.Add((a,b,key,Tag(a)+d.text+"\n"+Tag(b)));
                    assistedAt.Add(a);
                }
            }
            count=rows.Count;
            return string.Join("\n",rows.OrderBy(r=>r.a).Select(r=>r.pair));
        }

        bool backingMatch, singleSignature;
        // Only an already confirmed, time-consistent song ID can supply a review
        // clock. These rows never count as words heard in the recording.
        static List<(int begin,int end,string text)> ClockReview(string[] source,int originMs,int seconds){
            var rows=new SortedDictionary<int,string>();
            foreach(var line in source.Take(1000)){
                string text=LyricText(line);
                foreach(Match m in Stamp.Matches(line)){
                    int ms=(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*1000+
                        int.Parse(m.Groups[3].Value.PadRight(3,'0'));
                    long at=(long)originMs+ms;
                    if(at<0||at>=seconds*1000L)continue;
                    rows[(int)(at/10)]=text;
                }
            }
            var cues=rows.ToArray();
            var result=new List<(int,int,string)>();
            for(int i=0;i<cues.Length;i++){
                var item=cues[i];
                if(item.Value.Length==0)continue;
                int end=Math.Min(seconds*100,Math.Min(item.Key+800,i+1<cues.Length?cues[i+1].Key:item.Key+450));
                if(end-item.Key>=35)result.Add((item.Key,end,item.Value));
            }
            return result;
        }
        bool clockOnly;
        bool vocalCheckStarted;
        internal bool VocalReviewRequired {get;private set;} = true;

        public async Task Enrich(string file,string key,CancellationToken ct,bool identifyOnly=false)
        {
            string stem=null;
            var reports=new List<string>();
            preferredScript=null;uncertainEdition=false;alternateTitles.Clear();queriedIds.Clear();
            supportedLines=0;draftRows.Clear();sampleWindows=null;singingPitch=null; singingActivity=null;screenChecks=0;
            clockOnly=false;
            vocalCheckStarted=!identifyOnly && MatchLyrics;
            VocalReviewRequired=true;
            Alignment="";
            FingerprintTimed=false;
            Recognition="";
            try
            {
                if(Track=="")
                {
                    var hit=await Lookup(file,key,ct).ConfigureAwait(false);
                    if(hit==null) { Recognition="未识别，保留原片"; return; }
                    Track=TrackName((string)hit["title"]);
                    neteaseId=(long?)hit["neteaseId"]??0; matchedName=Track; songOriginMs=(int?)hit["originMs"];
                    backingMatch=(bool?)hit["backing"]==true;
                    if(hit["alternative"]!=null){
                        var otherArtist=(string)hit["alternativeArtist"];
                        reports.Add("另一来源为「"+(string)hit["alternative"]+
                            (string.IsNullOrWhiteSpace(otherArtist)?"":" · "+otherArtist)+"」，请核对版本");
                        Conflicting=true;
                    }
                    ConfirmedTrack=(bool?)hit["confirmed"]==true;
                    singleSignature=(hit["recording"]!=null || hit["neteaseId"]!=null) && (bool?)hit["confirmed"]!=true;
                    Artist=backingMatch?"":((string)hit["artist"]??"").Trim();
                    if(Track.Length==0 || Track.Length>100 || Track.Any(char.IsControl)) { Track=""; Recognition="识曲返回的名称无效"; return; }
                }
                if(identifyOnly || !MatchLyrics) {Recognition=Provider+(Conflicting?" · 版本冲突，待复核":singleSignature?" · 仅单点命中，待复核":backingMatch?" · 伴奏版本，待核对人声":" · 已识别曲名"); return;}
                if(suppliedEditions==null&&matchedName!=Track && End-Start>=12)
                {
                    // Never override a manually chosen song with a different fingerprint result.
                    await LookupGate.WaitAsync(ct).ConfigureAwait(false);
                    try{
                        var evidence=await NcmLookup(file,ct).ConfigureAwait(false);
                        if(evidence!=null && (Artist==""?SameTitle((string)evidence["title"],Track):SameRelease(Track,Artist,(string)evidence["title"],(string)evidence["artist"]))){
                            ConfirmedTrack=(bool?)evidence["confirmed"]==true;
                            matchedName=Track; neteaseId=(long?)evidence["neteaseId"]??0;
                            songOriginMs=(int?)evidence["originMs"];
                            if(Artist=="")Artist=(string)evidence["artist"]??"";
                        }
                    }catch(Exception) when(!ct.IsCancellationRequested){reports.Add("指纹复核失败，继续按曲名匹配");}finally{LookupGate.Release();}
                }
                var local=Path.ChangeExtension(file,".lrc");
                var lines=new List<string>();
                if(suppliedEditions==null&&File.Exists(local))
                {
                    foreach(var row in File.ReadLines(local))
                    {
                        var stamp=Regex.Match(row,@"\[(\d{1,4}):(\d\d)(?:\.\d+)?\]");
                        if(!stamp.Success) continue;
                        int second=int.Parse(stamp.Groups[1].Value)*60+int.Parse(stamp.Groups[2].Value);
                        var value=Regex.Replace(row,@"\[[^\]]+\]","").Trim();
                        if(second>=Start && second<End && value.Length<=150) lines.Add(row);
                        if(lines.Count>=400) break;
                    }
                }
                var reviewClock=System.Diagnostics.Stopwatch.StartNew();
                var transcripts=new Dictionary<string,string>();
                bool triedStem=false;
                string transcript=null;
                // Searching an alternate edition must not overwrite identification evidence.
                var identifiedId=neteaseId;
                var identifiedName=matchedName;
                var identifiedOrigin=songOriginMs;
                int direct=0;
                int expectedLines=0,availableLines=0;
                bool bestVerified=false;
                double bestFit=double.NegativeInfinity;
                var bestEdition=Array.Empty<string>();MissingLines.Clear();HasGrades=false;
                var bestDraft=draftRows.ToArray();
                var bestAssisted=Array.Empty<int>();
                List<(int begin,int end,string text)> byTime=null;
                CheckTimes.Clear();Unmatched=0;
                string bestLang="";bool bestSplit=false,bestShort=false;
                void Match(string[] candidate,bool localClock=false,int? offsetMs=null)
                {
                    if(!TextLines(string.Join("\n",candidate)).Any())return;
                    EditionCount++;
                    availableLines=Math.Max(availableLines,TextLines(string.Join("\n",candidate)).Length);
                    if(!triedStem){
                        triedStem=true;
                        try{stem=SeparateForRecognition(file,ct);}
                        catch(Exception)when(!ct.IsCancellationRequested){reports.Add("分离失败，使用原声");}
                    }
                    draftRows.Clear();assistedAt.Clear();
                    bool ownClock=localClock || offsetMs.HasValue;
                    if(ownClock)DraftTimeline(candidate,localClock?-Start*1000:offsetMs.GetValueOrDefault());
                    string lang=LanguageOf(candidate);
                    if(!transcripts.TryGetValue(lang,out transcript)){
                        transcript=stem==null?RecognizeVocal(file,ct,lang,false,true):new SongCut{End=End-Start}.RecognizeVocal(stem,ct,lang,false,true);
                        transcripts[lang]=transcript;
                    }
                    bool split=false;
                    string Compare(string voice,out int count,bool kana=false){
                        string alignedText=AlignEvidence(voice,candidate,Start,End-Start,out count,out bool estimated,kana ? .84 : .78,ct,kana);
                        split|=estimated;
                        return alignedText;
                    }
                    var aligned=Compare(transcript,out var hits);
                    if(lang=="ja" && hits<candidate.Length && File.Exists(Python())){
                        var kana=Compare(transcript,out int kanaHits,true);
                        if(kanaHits>hits){hits=kanaHits;aligned=kana;uncertainEdition=true;reports.Add("采用日文读音复核");}
                    }
                    string mixedKey=lang+"-mix";
                    if(stem!=null && hits<TextLines(string.Join("\n",candidate)).Length){
                        if(!transcripts.TryGetValue(mixedKey,out string original)){
                            original=RecognizeVocal(file,ct,lang,false,true);
                            transcripts[mixedKey]=original;
                        }
                        var other=Compare(original,out int alternate);
                        aligned=alternate>hits?MergeEvidence(other,aligned,out hits):MergeEvidence(aligned,other,out hits);
                        }
                    if(hits < TextLines(string.Join("\n",candidate)).Length && End-Start>=3){
                        string bandKey=lang+"-band-mix";
                        if(!transcripts.TryGetValue(bandKey,out var band)){
                            try { band=RecognizeVocal(file,ct,lang,false,true,true); }
                            catch(IOException){ct.ThrowIfCancellationRequested();band="";reports.Add("频段复核不可用");}
                            transcripts[bandKey]=band;
                        }
                        var filtered=Compare(band,out var bandHits);
                        int prior=hits;
                        aligned=bandHits>hits?MergeEvidence(filtered,aligned,out hits):MergeEvidence(aligned,filtered,out hits);
                        if(hits>prior)reports.Add($"频段复核新增 {hits-prior} 行");
                    }
                    bool usedShort=false;
                    // Keep routine scans light. A user-requested review also retries
                    // dense ASR that recognized little of the selected version.
                    int lyricCount=TextLines(string.Join("\n",candidate)).Length;
                    bool sparse=SparseVoice(transcript,End-Start) ||
                       (transcripts.TryGetValue(mixedKey,out var mixed)&&SparseVoice(mixed,End-Start));
                    if(!Conflicting && ((hits<3 && sparse) ||
                        (detailedReview && hits*2<lyricCount && End-Start<=600))){
                        string shortKey=lang+"-short-mix";
                        if(!transcripts.TryGetValue(shortKey,out var retry)){
                            try{retry=ShortPass(file,lang,ct);}
                            catch(IOException){ct.ThrowIfCancellationRequested();retry="";reports.Add("短段复听未完成");}
                            transcripts[shortKey]=retry;
                        }
                        var extra=Compare(retry,out int extraCount);
                        if(extraCount>=2){
                            int merged;
                            var joined=extraCount>hits?MergeEvidence(extra,aligned,out merged):MergeEvidence(aligned,extra,out merged);
                            if(merged>hits && merged<=lyricCount){
                                hits=merged;aligned=joined;usedShort=true;
                            }else if(extraCount>hits){
                                hits=extraCount;aligned=extra;usedShort=true;
                            }
                        }
                    }
                    // A forced language can produce a blank transcription on mixed-language
                    // performances. Keep the original pass, never switch the selected song.
                    if(detailedReview&&!Conflicting&&lang!="auto"&&hits*4<lyricCount&&
                       End-Start>=30&&End-Start<=600&&sparse){
                        if(!transcripts.TryGetValue("auto",out string detected)){
                            try{detected=RecognizeVocal(file,ct,"auto",false,true);}
                            catch(IOException){ct.ThrowIfCancellationRequested();detected="";}
                            transcripts["auto"]=detected;
                        }
                        var autoAlignment=Compare(detected,out int autoHits);
                        if(autoHits>=2){
                            var mergedAuto=MergeEvidence(aligned,autoAlignment,out int n);
                            if(n>hits&&n<=lyricCount){
                                reports.Add($"自动语言复听新增 {n-hits} 行");
                                aligned=mergedAuto;hits=n;usedShort=true;
                            }
                        }
                        transcripts[lang+"-auto"]=detected;
                    }
                    if(!Conflicting && (detailedReview?hits*4<lyricCount*3:hits*2<lyricCount) && End-Start<=600 &&
                       LocalInference.FreeMemory()>1600 && (ModelDepot.Installed(0)||ModelDepot.Installed(1)) && !ct.IsCancellationRequested){
                        // Review weak results serially with a second model.
                        // The base and small models do not share cache entries.
                        var source=stem??file;
                        int origin=stem==null?Start:0;
                        if(!transcripts.TryGetValue(lang+"-detail",out var second)){
                            try{
                                var alt=new SongCut{Start=origin,End=origin+(this.End-this.Start)};
                                bool large=DetailModel(LocalInference.FreeMemory(),LocalInference.Recording,ModelDepot.Installed(0),ModelDepot.Installed(1),
                                    reviewClock.Elapsed.TotalSeconds,End-Start,hits,lyricCount);
                                ModelPath=large?"精细复听":ModelDepot.Installed(0)?"增强复听":"内存保护，保留基础结果";
                                second=large||ModelDepot.Installed(0)?alt.RecognizeVocal(source,ct,lang,large,false,false,null,null,null,true):"";
                            }catch(IOException){ct.ThrowIfCancellationRequested();second="";}
                            transcripts[lang+"-detail"]=second;
                        }
                        var evidence=Compare(second,out int score);
                        if(score>=2){
                            var joined=MergeEvidence(aligned,evidence,out int n);
                            if(n>hits&&n<=lyricCount){reports.Add($"另一模型复核新增 {n-hits} 行");aligned=joined;usedShort=true;hits=n;}
                        }
                    }
                    if(UseQwen&&detailedReview&&!Conflicting&&hits*4<lyricCount*3&&End-Start<=600){
                        string qkey=lang+"-qwen";
                        if(!transcripts.TryGetValue(qkey,out var qvoice)){
                            try{qvoice=QwenPass(file,lang,ct);if(!string.IsNullOrEmpty(qvoice))ModelPath="千问参与复听";}
                            catch(Exception ex)when(!ct.IsCancellationRequested&&(ex is IOException||ex is System.ComponentModel.Win32Exception||ex is UnauthorizedAccessException)){
                                reports.Add("千问不可用，保留原识别");qvoice="";
                            }
                            transcripts[qkey]=qvoice;
                        }
                        if(qvoice.Length>0){
                            string more=Compare(qvoice,out _);
                            string withQ=MergeQwen(aligned,more,candidate,Start,offsetMs,out int qcount);
                            if(qcount>hits){
                                var oldTimes=new HashSet<int>(CuePairs(aligned,Start).Select(x=>x.a));
                                assistedAt.AddRange(CuePairs(withQ,Start).Where(x=>!oldTimes.Contains(x.a)).Select(x=>x.a));
                                reports.Add($"千问补听新增 {qcount-hits} 行，需复核");
                                aligned=withQ;hits=qcount;usedShort=true;
                            }
                        }
                    }
                    if(!localClock && !offsetMs.HasValue && draftRows.Count==0 && hits>=3){
                            offsetMs=InferOrigin(aligned,candidate,Start);
                            if(offsetMs.HasValue){DraftTimeline(candidate,offsetMs.Value);ownClock=true;}
                    }
                    int soft=0;
                    if(stem!=null && draftRows.Count>0 && ownClock && hits<draftRows.Count && transcripts.ContainsKey(mixedKey)){
                        var mix=transcripts[mixedKey];
                        var dual=DualTrack(transcript,mix,lang,ct,out int strong,out int assisted);
                        aligned=MergeEvidence(aligned,dual,out hits);
                        soft=assisted;
                    }
                    aligned=LimitRepeats(candidate,aligned,Start,offsetMs,out hits);
                    if(!Conflicting&&hits<lyricCount){
                        int? reliable=localClock?-Start*1000:ConfirmedTrack&&FingerprintTimed&&!backingMatch?offsetMs:null;
                        var passes=transcripts.Where(p=>p.Key==lang||p.Key.StartsWith(lang+"-",StringComparison.Ordinal)).Select(p=>p.Value).ToArray();
                        var refined=RefineLocal(candidate,aligned,passes,Start,End-Start,reliable,ct,out int added);
                        if(added>0&&hits+added<=lyricCount){
                            var seen=new HashSet<int>(CuePairs(aligned,Start).Select(r=>r.a));
                            assistedAt.AddRange(CuePairs(refined,Start).Where(r=>!seen.Contains(r.a)).Select(r=>r.a));
                            aligned=refined;hits+=added;split=true;
                            reports.Add($"逐句定位新增 {added} 行，需复听");
                        }
                    }
                    if(!Conflicting && (localClock||hits>=3||offsetMs.HasValue) && hits>=direct &&
                       hits<Math.Max(draftRows.Count,lyricCount)){
                        int prior=hits;
                        aligned=RetryMissing(file,candidate,aligned,ct,out hits,stem,localClock,offsetMs);
                        if(hits>prior)reports.Add($"分段补听新增 {hits-prior} 行，请复核");
                    }
                    if(stem!=null && hits>0)aligned=CheckSinging(aligned,out hits);
                    int total=candidate.Sum(x=>LyricText(x).Length>0?Math.Max(1,Stamp.Matches(x).Count):0);
                    // Do not mix the matched version with the row count of another edition.
                    if(hits>=3 && draftRows.Count>0 && ownClock)
                        aligned=ReviewGaps(aligned,total,out hits);
                    aligned=LimitRepeats(candidate,aligned,Start,offsetMs,out hits);
                    bool followed=false;
                    if(lang=="zh"&&!Conflicting&&!backingMatch&&hits<total){
                        int? trusted=localClock?-Start*1000:ConfirmedTrack&&FingerprintTimed?offsetMs:null;
                        var voices=transcripts.Where(p=>p.Key==lang||p.Key.StartsWith(lang+"-",StringComparison.Ordinal))
                            .Select(p=>p.Value).ToArray();
                        string fitted=FollowMandarin(candidate,aligned,voices,Start,End-Start,trusted,singingActivity,ct,out int[] pending);
                        if(pending.Length>0){
                            aligned=fitted;hits=CuePairs(aligned,Start).Count;
                            assistedAt.AddRange(pending);
                            followed=true;
                        }
                    }
                    var activeTimes=new HashSet<int>(CuePairs(aligned,Start).Select(r=>r.a));
                    assistedAt.RemoveAll(t=>!activeTimes.Contains(t));
                    soft=Math.Min(assistedAt.Distinct().Count(),hits);
                    if(bestEdition.Length==0){bestEdition=candidate;expectedLines=total;}
                    double fit=EditionFit(aligned,Start,total,soft);
                    // Do not displace a fingerprint-confirmed, independently anchored
                    // edition with one or two isolated hits from a different release.
                    bool verifiedFit=followed&&ConfirmedTrack&&FingerprintTimed&&offsetMs.HasValue&&hits>=4;
                    if(verifiedFit)fit+=Math.Min(12,hits*.4);
                    if(hits>0 && (direct==0||((verifiedFit||bestVerified)?fit>bestFit:
                        hits>soft&&direct==supportedLines||(hits>soft)==(direct>supportedLines)&&fit>bestFit))){
                        bestFit=fit;bestVerified=verifiedFit;
                        bestEdition=candidate;bestLang=lang;bestSplit=split;bestShort=usedShort;
                        expectedLines=total;
                        bestDraft=draftRows.ToArray();
                        bestAssisted=assistedAt.ToArray();
                        Alignment=aligned;
                        supportedLines=soft;
                        direct=hits;
                        VocalReviewRequired=soft>0 || hits<2 || hits!=expectedLines;
                    }
                }
                if(suppliedEditions!=null){
                    uncertainEdition=true;
                    foreach(var edition in suppliedEditions){ct.ThrowIfCancellationRequested();Match(edition);}
                }else{
                if(lines.Count>0)Match(lines.ToArray(),true);
                if(VocalReviewRequired)Match(LibraryLyrics());
                if(VocalReviewRequired)Match(EmbeddedText(Path.Combine(Library,"\u539f\u5531"),ct));
                async Task Online(string provider,Func<Task<string[]>> read){
                    string stage="查询";
                    try{
                        var rows=await read().ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                        int count=TextLines(string.Join("\n",rows)).Length;
                        if(count==0){reports.Add(provider+" 未找到匹配歌词");return;}
                        var script=ScriptOf(rows);
                        if(preferredScript!=null && script!=preferredScript){
                            reports.Add(provider+" 文字版本不匹配，已跳过");return;
                        }
                        stage="对时";
                        reports.Add(provider+(provider.StartsWith("网易云")?" #"+neteaseId:"")+" "+(rows.Any(x=>Stamp.IsMatch(x))?"时间轴":"纯文本")+" "+count+" 行");
                        int before=direct;
                        if(provider=="网易云" && FingerprintTimed && ConfirmedTrack && !Conflicting &&
                            songOriginMs.HasValue && matchedName==Track && neteaseId>0 && !backingMatch &&
                            !Regex.IsMatch(Track,@"伴奏|纯音乐|純音樂|instrumental|karaoke",RegexOptions.IgnoreCase))
                            byTime=ClockReview(rows,songOriginMs.Value,End-Start);
                        Match(rows,false,provider=="网易云" && FingerprintTimed?songOriginMs:null);
                        if(direct>before && direct-supportedLines>=2)preferredScript=script;
                    }catch(Exception e) when(!ct.IsCancellationRequested){
                        string reason=e is OperationCanceledException?"超时":e is HttpRequestException?"网络或 HTTP 错误":
                            e is InvalidDataException?e.Message:e.GetType().Name;
                        reports.Add(provider+stage+"失败 "+reason);
                        Serilog.Log.Warning("歌词 {Provider} {Stage} {Reason}",provider,stage,reason);
                    }finally{
                        if(identifiedId>0 && identifiedName==Track && neteaseId!=identifiedId){
                            neteaseId=identifiedId;matchedName=identifiedName;songOriginMs=identifiedOrigin;
                            FingerprintTimed=identifiedOrigin.HasValue;
                        }
                    }
                }
                if(VocalReviewRequired){
                    await Online("网易云",()=>NcmLines(ct)).ConfigureAwait(false);
                    if((direct<2 || (detailedReview && direct*2<expectedLines)) && queriedIds.Count>0 && queriedIds.Count<4)
                        await Online("网易云其他版本",()=>NcmLines(ct)).ConfigureAwait(false);
                }
                if(VocalReviewRequired||detailedReview&&EditionCount<2)await Online("LRCLIB",async ()=>{
                    var raw=await CachedText("lrclib-v3|"+preferredScript+"|"+Clean(Track)+"|"+Clean(Artist)+"|"+(End-Start),async ()=>
                        string.Join("\n",await FetchLines(ct).ConfigureAwait(false))).ConfigureAwait(false);
                    return raw.Split('\n');
                }).ConfigureAwait(false);
                }
                if(direct==0 && availableLines>0){
                    MissingLines.AddRange(EditionRows(bestEdition));Unmatched=MissingLines.Count;
                }
                if(direct==0 && availableLines>0){
                    if(Conflicting)reports.Add("识曲来源不一致，请手动确认曲目再复核");
                    else if(transcripts.Values.All(v=>string.IsNullOrWhiteSpace(v)||SparseVoice(v,End-Start)))
                        reports.Add("人声转写太少，请检查人声音轨、演唱语言或分离模型");
                    else reports.Add("转写与歌词不一致，请选择其他版本或导入串烧歌词");
                }
                if(direct==0 && availableLines>0)reports.Add($"最多找到 {availableLines} 行 · 人声直接匹配 0 行");
                draftRows.Clear();draftRows.AddRange(bestDraft);
                assistedAt.Clear();assistedAt.AddRange(bestAssisted);
                if(direct==0 && byTime!=null && byTime.Count>=3){
                    if(MissingLines.Count==0){MissingLines.AddRange(byTime.Select(x=>x.text));Unmatched=MissingLines.Count;}
                    draftRows.Clear();draftRows.AddRange(byTime);
                    clockOnly=true;VocalReviewRequired=true;
                    Recognition=$"仅按音频指纹定位 {byTime.Count} 行 · 人声未确认，需逐句复核";
                    return;
                }
                if(direct==0){
                    if(suppliedEditions!=null){Recognition="所选版本没有足够的人声证据，请核对曲名与演唱语言";return;}
                    if(!triedStem)stem=SeparateForRecognition(file,ct);
                    if(stem!=null){
                        string lang=transcripts.Keys.FirstOrDefault(x=>!x.EndsWith("-mix"))??"auto";
                        if(!transcripts.TryGetValue(lang,out string isolated))
                            isolated=new SongCut{End=End-Start}.RecognizeVocal(stem,ct,lang,true);
                        if(!transcripts.TryGetValue(lang+"-mix",out string original))
                            original=Voice(file,ct,lang);
                        LiveDraft(original,isolated,ct);
                        if(draftRows.Count>0){
                            Recognition=$"\u73b0\u573a\u53cc\u8f68\u8f6c\u5199 {draftRows.Count} \u884c \u00b7 \u672a\u5339\u914d\u5230\u6807\u51c6\u6b4c\u8bcd\uff0c\u9700\u590d\u6838";
                            VocalReviewRequired=true;return;
                        }
                    }
                }
                if(bestShort){VocalReviewRequired=true;reports.Add("已用短段复听补充，请核对时间");}
                if(bestSplit){VocalReviewRequired=true;reports.Add("部分分界时间经过估算，请复听句首和句尾");}
                if(uncertainEdition || supportedLines>0 || draftRows.Count>direct || singingPitch==null)VocalReviewRequired=true;
                if(transcripts.Count==0) {Recognition="已有曲名，未找到可匹配的歌词";return;}
                if(Alignment!=""){BuildWords(file,ct,stem,true);if(Rows.Count!=expectedLines)VocalReviewRequired=true;}
                if(expectedLines>0){
                    HasGrades=true;
                    if(bestLang=="zh"&&supportedLines>0)
                        reports.Add($"逐句对时 {Rows.Count} 行，含 {supportedLines} 行待复听");
                    Edition=bestEdition;FindMissing(bestEdition);Unmatched=MissingLines.Count;
                    if(bestSplit||bestShort||uncertainEdition||Conflicting){
                        // An estimated boundary in one verse must not downgrade every direct match.
                        var heard=transcripts.Where(p=>p.Key==bestLang||p.Key.StartsWith(bestLang+"-",StringComparison.Ordinal))
                            .Select(p=>p.Value).Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().Take(6)
                            .SelectMany(v=>Regex.Matches(v.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)")
                            .Cast<Match>().Take(600)).Select(m=>(start:(int)(TimeSpan.Parse(m.Groups[1].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10),
                            end:(int)(TimeSpan.Parse(m.Groups[2].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10),key:Clean(m.Groups[3].Value))).ToArray();
                        foreach(var row in Rows){
                            var normalized=Clean(row.text);
                            if(uncertainEdition||Conflicting||normalized.Length<4||!heard.Any(x=>x.key==normalized&&Math.Abs(x.start-row.begin)<=60&&Math.Abs(x.end-row.end)<=80))
                                CheckTimes.Add(row.begin);
                        }
                    }
                    int usable=Math.Min(expectedLines,Rows.Count(r=>LineGrade(r.begin)==0));
                    reports.Add($"所选歌词 {expectedLines} 行 · 可用 {usable} 行（{100d*usable/expectedLines:0.#}%），不含待复核行");
                }
                Recognition=Alignment==""?"人声匹配不足，未加字幕":$"人声匹配 {direct-supportedLines} 行"+(supportedLines>0?$" (+{supportedLines} \u5f85\u590d\u6838)":"")+(VocalReviewRequired?" · 其余待核对":"");
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(InvalidDataException e) { Recognition=e.Message; }
            catch(Exception e) {
                Serilog.Log.Warning("歌舞分析未完成 {Stage} {Error}",Track==""?"识曲":"对时",e.GetType().Name);
                Recognition=Track==""?"在线识曲失败，保留原片":"歌词查询或人声对时失败";
            }
            finally{
                if(reports.Count>0)Recognition+=" · "+string.Join(" · ",reports);
                if(stem!=null)File.Delete(stem);
            }
        }
    }
}
