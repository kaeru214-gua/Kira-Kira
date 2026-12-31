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
            var raw=(title??"").Trim();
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
                    string[] Lines(JToken x)=>(!string.IsNullOrWhiteSpace((string)x["syncedLyrics"])?(string)x["syncedLyrics"]:(string)x["plainLyrics"]).Split('\n');
                    var best=list.Where(x=>(SameTitle((string)x["trackName"],title) && (Artist=="" || SameArtist(Artist,(string)x["artistName"]) || StarTitle(title)) || SameRelease(Track,Artist,(string)x["trackName"],(string)x["artistName"])) &&
                        (!string.IsNullOrWhiteSpace((string)x["plainLyrics"]) || !string.IsNullOrWhiteSpace((string)x["syncedLyrics"])))
                        .OrderByDescending(x=>preferredScript!=null && ScriptOf(Lines(x))==preferredScript).ThenByDescending(x=>!string.IsNullOrWhiteSpace((string)x["syncedLyrics"])).ThenBy(x=>Math.Abs(((double?)x["duration"]??0)-(End-Start))).FirstOrDefault();
                    if(best==null) return Array.Empty<string>();
                    if(!SameArtist(Artist,(string)best["artistName"]))uncertainEdition=true;
                    return (!string.IsNullOrWhiteSpace((string)best["syncedLyrics"])?(string)best["syncedLyrics"]:(string)best["plainLyrics"]).Split('\n');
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
                Run(Path.GetDirectoryName(file),$"-ss {ClipLayer.N(from)} -i \"{file}\" -t {ClipLayer.N(length)} -vn {(band?"-af highpass=f=120,lowpass=f=4200":"")} -ar 16000 -ac 1 -c:a pcm_s16le \"{stem}.wav\"",s=>s.CopyTo(Stream.Null),ct);
                string cacheKey;
                using(var hash=System.Security.Cryptography.SHA256.Create())
                using(var audio=File.OpenRead(stem+".wav")){
                    ct.ThrowIfCancellationRequested();
                    if(RecognitionCache.Silent(audio))return "";
                    audio.Position=0;
                    cacheKey=RecognitionCache.Key("whisper-v1|"+RecognitionCache.Version(model)+"|"+
                        RecognitionCache.Version(Path.Combine(dir,"whisper-cli.exe"))+"|"+language+"|"+quick+"|"+clipFrom.HasValue+"|"+BitConverter.ToString(hash.ComputeHash(audio)));
                }
                var scoresKey=RecognitionCache.Key("weak-v1|"+cacheKey);
                if(RecognitionCache.TryRead(cacheKey,out var saved)){
                    if(weak==null)return saved;
                    if(RecognitionCache.TryRead(scoresKey,out var scores)){
                        foreach(var pair in Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<int,double>>(scores)??new Dictionary<int,double>())weak[pair.Key]=pair.Value;
                        return saved;
                    }
                }
                using(var p=Process.Start(new ProcessStartInfo(Path.Combine(dir,"whisper-cli.exe"),
                    $"-m \"{Path.GetFileName(model)}\" -bs {(quick?1:3)} -bo {(quick?1:3)} -f \"{stem}.wav\" -of \"{stem}\" -osrt {(clipFrom.HasValue?"-ojf":"")} -l {language} -ml 24 {(clipFrom.HasValue?"":"-sow")} -sns -t {Math.Max(1,Math.Min(quick?5:6,Environment.ProcessorCount-1))} -np")
                    {WorkingDirectory=Path.GetDirectoryName(model),CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}))
                using(ct.Register(()=>{try { p.Kill(); } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {} }))
                {
                    var stdout=p.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                    var stderr=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    p.WaitForExit();
                    ct.ThrowIfCancellationRequested();
                    if(p.ExitCode!=0 || !File.Exists(stem+".srt")) throw new IOException("语音识别失败，请检查本机模型和临时目录。错误码 "+p.ExitCode);
                    var result=File.ReadAllText(stem+".srt");
                    ct.ThrowIfCancellationRequested();
                    if(clipFrom.HasValue&&File.Exists(stem+".json")){
                        try{
                            var scores=Uncertain(File.ReadAllText(stem+".json"));
                            if(weak!=null)foreach(var pair in scores)weak[pair.Key]=pair.Value;
                            RecognitionCache.Save(scoresKey,Newtonsoft.Json.JsonConvert.SerializeObject(scores));
                        }catch(Newtonsoft.Json.JsonException){ /* SRT remains usable without token scores. */ }
                    }
                    if(result.Contains("-->"))RecognitionCache.Save(cacheKey,result);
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
            direct=0;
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
            // A single ASR segment may contain two complete consecutive sung lines.
            var dp=new double[n+1,mCount+1];
            var choices=new int[n+1,mCount+1];
            for(int i=1;i<=n;i++)
            for(int j=1;j<=mCount;j++)
            {
                dp[i,j]=dp[i-1,j];
                if(dp[i,j-1]>dp[i,j]) { dp[i,j]=dp[i,j-1]; choices[i,j]=-1; }
                var b=lines[j-1];
                if(b.Length<2) continue;
                if(j>=2 && lines[j-2].Length>=2 && words[i-1]==lines[j-2]+b){
                    double span=(TimeSpan.Parse(segments[i-1].Groups[2].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture)-
                        TimeSpan.Parse(segments[i-1].Groups[1].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture)).TotalSeconds;
                    double combined=dp[i-1,j-2]+words[i-1].Length;
                    if(span>=1 && span<=18 && combined>dp[i,j] &&
                        TimeSpan.Parse(segments[i-1].Groups[2].Value.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalSeconds<=duration+.05){
                        dp[i,j]=combined;choices[i,j]=-2;
                    }
                }
                string a="";
                for(int k=1;k<=Math.Min(5,i);k++)
                {
                    if(words[i-k].Length==0)break;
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
                    if(score<threshold || row[b.Length]<Math.Min(3,b.Length)) continue;
                    double Seconds(string stamp)=>TimeSpan.Parse(stamp.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalSeconds;
                    var from=Seconds(segments[i-k].Groups[1].Value);
                    var to=Seconds(segments[i-1].Groups[2].Value);
                    if(to<=from || to>duration+.05 || to-from>18)continue;
                    bool gap=false;
                    for(int q=i-k+1;q<i;q++)
                        if(Seconds(segments[q].Groups[1].Value)-Seconds(segments[q-1].Groups[2].Value)>1.2)gap=true;
                    if(gap)continue;
                    double total=dp[i-k,j-1]+score*score*b.Length;
                    if(total>dp[i,j]) {dp[i,j]=total; choices[i,j]=k;}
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
                if(k==-2){
                    string first=segments[i-1].Groups[1].Value,last=segments[i-1].Groups[2].Value;
                    var from=TimeSpan.Parse(first.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                    var to=TimeSpan.Parse(last.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture);
                    double ratio=(double)lines[j-2].Length/words[i-1].Length;
                    var mid=from+TimeSpan.FromMilliseconds((to-from).TotalMilliseconds*ratio);
                    if(timed.Length>=3){
                        double split=timed[j-1].Key-timed[j-2].Key;
                        if(split>=350 && split<(to-from).TotalMilliseconds-350)mid=from+TimeSpan.FromMilliseconds(split);
                        anchors.Add((j-1,mid.TotalMilliseconds-timed[j-1].Key));
                        anchors.Add((j-2,from.TotalMilliseconds-timed[j-2].Key));
                    }
                    string boundary=At(mid.ToString(@"hh\:mm\:ss\,fff"));
                    result.Add(At(last));result.Add(boundary+lyrics[j-1]);
                    result.Add(boundary);result.Add(At(first)+lyrics[j-2]);
                    i--;j-=2;continue;
                }
                if(k<0) { j--; continue; }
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
            return result.Count>=2?string.Join("\n",result):"";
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
            int attempts=0;
            for(int i=0;i<rows.Length && attempts<80;i++){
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
                attempts++;
                try{voice=slice.Voice(stem??file,ct,LanguageOf(new[]{row.text}));}
                catch(IOException){continue;}
                var match=AlignTimed(voice,new[]{row.text},left,right-left,out int hits);
                if(hits!=1 && stem!=null && !string.IsNullOrEmpty(file)){
                    var weak=AlignTimed(voice,new[]{row.text},left,right-left,out int partialHits,.62);
                    if(partialHits==1 && ScreenMatch(file,expected+1,row.text,ct).GetAwaiter().GetResult()){
                        hits=1;match=weak;
                    }
                }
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
            string Tag(int t)=>$"[{(t+Start*100)/6000:00}:{t/100%60:00}.{t%100:00}]";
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
        bool vocalCheckStarted;
        internal bool VocalReviewRequired {get;private set;} = true;

        public async Task Enrich(string file,string key,CancellationToken ct,bool identifyOnly=false)
        {
            string stem=null;
            var reports=new List<string>();
            preferredScript=null;uncertainEdition=false;alternateTitles.Clear();queriedIds.Clear();
            supportedLines=0;draftRows.Clear();sampleWindows=null;singingPitch=null; singingActivity=null;screenChecks=0;
            vocalCheckStarted=!identifyOnly && NeedsLyrics;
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
                    Track=((string)hit["title"]??"").Trim();
                    neteaseId=(long?)hit["neteaseId"]??0; matchedName=Track; songOriginMs=(int?)hit["originMs"];
                    backingMatch=(bool?)hit["backing"]==true;
                    ConfirmedTrack=(bool?)hit["confirmed"]==true;
                    singleSignature=(hit["recording"]!=null || hit["neteaseId"]!=null) && (bool?)hit["confirmed"]!=true;
                    Artist=backingMatch?"":((string)hit["artist"]??"").Trim();
                    if(Track.Length==0 || Track.Length>100 || Track.Any(char.IsControl)) { Track=""; return; }
                }
                if(SourceLyrics){Recognition=Provider+" · 原画已有歌词，保留原字幕";return;}
                if(identifyOnly || !NeedsLyrics) {Recognition=Provider+(singleSignature?" · 仅单点命中，待复核":backingMatch?" · 伴奏版本，待核对人声":" · 已识别曲名"); return;}
                if(matchedName!=Track && End-Start>=12)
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
                if(File.Exists(local))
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
                var transcripts=new Dictionary<string,string>();
                bool triedStem=false;
                string transcript=null;
                int direct=0;
                int expectedLines=0;
                var bestDraft=draftRows.ToArray();
                var bestAssisted=Array.Empty<int>();
                void Match(string[] candidate,bool localClock=false,int? offsetMs=null)
                {
                    if(!TextLines(string.Join("\n",candidate)).Any())return;
                    if(!triedStem){
                        triedStem=true;
                        try{stem=Separate(file,ct);}
                        catch(Exception)when(!ct.IsCancellationRequested){reports.Add("分离失败，使用原声");}
                    }
                    draftRows.Clear();assistedAt.Clear();
                    bool ownClock=localClock || offsetMs.HasValue;
                    if(ownClock)DraftTimeline(candidate,localClock?-Start*1000:offsetMs.Value);
                    string lang=LanguageOf(candidate);
                    if(!transcripts.TryGetValue(lang,out transcript)){
                        transcript=stem==null?RecognizeVocal(file,ct,lang,true):new SongCut{End=End-Start}.RecognizeVocal(stem,ct,lang,true);
                        transcripts[lang]=transcript;
                    }
                    var aligned=AlignTimed(transcript,candidate,Start,End-Start,out var hits);
                    if(lang=="ja" && hits<candidate.Length && File.Exists(Python())){
                        var kana=AlignTimed(transcript,candidate,Start,End-Start,out int kanaHits,.84,ct,true);
                        if(kanaHits>hits){hits=kanaHits;aligned=kana;uncertainEdition=true;reports.Add("采用日文读音复核");}
                    }
                    string mixedKey=lang+"-mix";
                    if(stem!=null && hits<TextLines(string.Join("\n",candidate)).Length){
                        if(!transcripts.TryGetValue(mixedKey,out string original)){
                            original=Voice(file,ct,lang);
                            transcripts[mixedKey]=original;
                        }
                        var other=AlignTimed(original,candidate,Start,End-Start,out int alternate);
                        aligned=alternate>hits?MergeEvidence(other,aligned,out hits):MergeEvidence(aligned,other,out hits);
                        }
                    if(hits < TextLines(string.Join("\n",candidate)).Length && End-Start>=3){
                        string bandKey=lang+"-band-mix";
                        if(!transcripts.TryGetValue(bandKey,out var band)){
                            try { band=RecognizeVocal(file,ct,lang,false,true,true); }
                            catch(IOException){ct.ThrowIfCancellationRequested();band="";reports.Add("频段复核不可用");}
                            transcripts[bandKey]=band;
                        }
                        var filtered=AlignTimed(band,candidate,Start,End-Start,out var bandHits);
                        int prior=hits;
                        aligned=bandHits>hits?MergeEvidence(filtered,aligned,out hits):MergeEvidence(aligned,filtered,out hits);
                        if(hits>prior)reports.Add($"频段复核新增 {hits-prior} 行");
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
                    if((localClock || hits>=3 || offsetMs.HasValue) && hits>=direct && hits<Math.Max(draftRows.Count,TextLines(string.Join("\n",candidate)).Length))
                        aligned=RetryMissing(file,candidate,aligned,ct,out hits,stem,localClock,offsetMs);
                    if(stem!=null && hits>0)aligned=CheckSinging(aligned,out hits);
                    int total=candidate.Sum(x=>LyricText(x).Length>0?Math.Max(1,Stamp.Matches(x).Count):0);
                    // Do not mix the matched version with the row count of another edition.
                    if(hits>=3 && draftRows.Count>0 && ownClock)
                        aligned=ReviewGaps(aligned,total,out hits);
                    soft=Math.Min(assistedAt.Count,hits);
                    int verified=hits-soft;
                    if(hits>0 && (verified>direct-supportedLines || (verified==direct-supportedLines && hits>direct) ||
                        (direct==0 && verified==0))){
                        expectedLines=total;
                        bestDraft=draftRows.ToArray();
                        bestAssisted=assistedAt.ToArray();
                        Alignment=aligned;
                        supportedLines=soft;
                        direct=hits;
                        VocalReviewRequired=soft>0 || hits<2 || hits!=expectedLines;
                    }
                }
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
                        Match(rows,false,provider=="网易云" && FingerprintTimed?songOriginMs:null);
                        if(direct>before && direct-supportedLines>=2)preferredScript=script;
                    }catch(Exception e) when(!ct.IsCancellationRequested){
                        string reason=e is OperationCanceledException?"超时":e is HttpRequestException?"网络或 HTTP 错误":
                            e is InvalidDataException?e.Message:e.GetType().Name;
                        reports.Add(provider+stage+"失败 "+reason);
                        Serilog.Log.Warning("歌词 {Provider} {Stage} {Reason}",provider,stage,reason);
                    }
                }
                if(VocalReviewRequired){
                    await Online("网易云",()=>NcmLines(ct)).ConfigureAwait(false);
                    if(direct<2 && queriedIds.Count>0 && queriedIds.Count<4)
                        await Online("网易云其他版本",()=>NcmLines(ct)).ConfigureAwait(false);
                }
                if(VocalReviewRequired)await Online("LRCLIB",async ()=>{
                    var raw=await CachedText("lrclib-v3|"+preferredScript+"|"+Clean(Track)+"|"+Clean(Artist)+"|"+(End-Start),async ()=>
                        string.Join("\n",await FetchLines(ct).ConfigureAwait(false))).ConfigureAwait(false);
                    return raw.Split('\n');
                }).ConfigureAwait(false);
                draftRows.Clear();draftRows.AddRange(bestDraft);
                assistedAt.Clear();assistedAt.AddRange(bestAssisted);
                if(direct==0){
                    if(!triedStem)stem=Separate(file,ct);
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
                if(uncertainEdition || supportedLines>0 || draftRows.Count>direct || singingPitch==null)VocalReviewRequired=true;
                if(transcripts.Count==0) {Recognition="已有曲名，未找到可匹配的歌词";return;}
                if(Alignment!=""){BuildWords(file,ct,stem,true);if(Rows.Count!=expectedLines)VocalReviewRequired=true;}
                if(expectedLines>0)reports.Add($"所选歌词 {expectedLines} 行 · 直接匹配 {direct-supportedLines} 行");
                Recognition=Alignment==""?"人声匹配不足，未加字幕":$"人声匹配 {direct-supportedLines} 行"+(supportedLines>0?$" (+{supportedLines} \u5f85\u590d\u6838)":"")+(VocalReviewRequired?" · 其余待核对":"");
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(InvalidDataException e) { Recognition=e.Message; }
            catch(Exception) { Recognition=Track==""?"在线识曲失败，保留原片":"歌词查询或人声对时失败"; }
            finally{
                if(reports.Count>0)Recognition+=" · "+string.Join(" · ",reports);
                if(stem!=null)File.Delete(stem);
            }
        }
    }
}
