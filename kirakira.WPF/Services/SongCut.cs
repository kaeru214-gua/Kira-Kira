using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        // Only return normalized occupied bands. The sampled text is never saved.
        internal static async Task<(double top,double bottom)[]> ScreenTextBands(string path,double[] times,CancellationToken ct){
            var engine=OcrEngine.TryCreateFromUserProfileLanguages();
            if(engine==null)throw new InvalidOperationException("未安装系统文字识别语言");
            var bands=new System.Collections.Generic.List<(double,double)>();
            int count=0;
            foreach(double t in times.Distinct().Take(3)){
                ct.ThrowIfCancellationRequested();
                var at=Math.Max(0,t).ToString("0.000",System.Globalization.CultureInfo.InvariantCulture);
                using var bytes=new MemoryStream();
                using var stream=new InMemoryRandomAccessStream();
                Run(Path.GetDirectoryName(path),$@"-ss {at} -i ""{path}"" -frames:v 1 -vf ""scale=1440:1080:force_original_aspect_ratio=decrease"" -c:v png -f image2pipe -",s=>s.CopyTo(bytes),ct);
                if(bytes.Length==0)continue;
                bytes.Position=0;
                using var sink=stream.AsStreamForWrite();
                await bytes.CopyToAsync(sink,81920,ct).ConfigureAwait(false);
                await sink.FlushAsync(ct).ConfigureAwait(false);
                stream.Seek(0);
                var decoder=await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                using var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false);
                var result=await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                count++;
                foreach(var line in result.Lines){
                    if(line.Words.Count==0||line.Text.Trim().Length<2)continue;
                    double x=line.Words.Min(w=>w.BoundingRect.Left)/bitmap.PixelWidth;
                    double right=line.Words.Max(w=>w.BoundingRect.Right)/bitmap.PixelWidth;
                    if(x>.87||right<.13)continue;
                    bands.Add((line.Words.Min(w=>w.BoundingRect.Top)/bitmap.PixelHeight,
                        line.Words.Max(w=>w.BoundingRect.Bottom)/bitmap.PixelHeight));
                }
            }
            if(count==0)throw new InvalidDataException("无法读取预览帧");
            return bands.ToArray();
        }
        public int Start, End, Coverage;
        public override string ToString() => $"{TimeSpan.FromSeconds(Start):hh\\:mm\\:ss}   —   {TimeSpan.FromSeconds(End):hh\\:mm\\:ss}      伴奏覆盖 {Coverage}%   {Kind}  {Track}";
        static void Run(string dir, string args, Action<Stream> read, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var p = Process.Start(new ProcessStartInfo(VideoCompressService.FfmpegPath,
                "-nostdin -hide_banner -v error " + args) {
                WorkingDirectory=dir, RedirectStandardOutput=true, RedirectStandardError=true, StandardErrorEncoding=Encoding.UTF8,
                CreateNoWindow=true, UseShellExecute=false }))
            using (token.Register(() => { try { p.Kill(); } catch (InvalidOperationException) {} }))
            {
                var errors = p.StandardError.ReadToEndAsync();
                try { read(p.StandardOutput.BaseStream); }
                catch
                {
                    try { if(!p.HasExited) p.Kill(); } catch(InvalidOperationException) {}
                    token.ThrowIfCancellationRequested();
                    throw;
                }
                p.WaitForExit();
                token.ThrowIfCancellationRequested();
                var log=errors.GetAwaiter().GetResult();
                if (p.ExitCode != 0) throw new IOException("音视频处理失败 " + log.Substring(0,Math.Min(300,log.Length)));
            }
        }

        // 4 kHz PCM, second-order Butterworth low-pass at 105 Hz. Keep only per-second energy.
        public static List<SongCut> Scan(string file, CancellationToken token, IProgress<string> progress=null)
        {
            using var priority=VideoCompressService.Recognition(token);
            var level=new List<double>();
            var bass=new List<double>();
            ReadAudio(file,0,level,bass,token,progress);
            progress?.Report("扫描完成 · 定位表演片段");
            var cuts=DetectRecording(level,bass);
            progress?.Report("提取音频指纹 · "+cuts.Count+" 段");
            Identify(file,cuts,token);
            MatchLibrary(cuts,bass,token);
            return cuts;
        }

        static void ReadAudio(string file,int offset,List<double> level,List<double> bass,CancellationToken token,IProgress<string> progress,int limit=0)
        {
            double seconds=0;
            if(progress!=null)try{seconds=MediaProbe.Probe(file)?.DurationSec??0;}catch(IOException){}
            var elapsed=System.Diagnostics.Stopwatch.StartNew();
            string duration=limit>0?" -t "+limit:"";
            Run(Path.GetDirectoryName(file), $"-ss {offset} -i \""+file+"\""+duration+" -map 0:a:0 -vn -ar 4000 -ac 1 -f s16le -", stream => {
                var buf=new byte[8000];
                double z1=0,z2=0;
                while(true)
                {
                    int n=0,k;
                    while(n<buf.Length && (k=stream.Read(buf,n,buf.Length-n))>0) n+=k;
                    if(n<buf.Length) break;
                    double power=0, low=0;
                    for(int i=0;i<n;i+=2)
                    {
                        double x=BitConverter.ToInt16(buf,i)/32768.0;
                        double y=.00607955*x+z1;
                        z1=.0121591*x+1.76763973*y+z2;
                        z2=.00607955*x-.79195793*y;
                        power+=x*x;
                        low+=y*y;
                    }
                    level.Add(10*Math.Log10(1e-11+power/4000));
                    bass.Add(10*Math.Log10(1e-11+low/4000));
                    if(level.Count%60==0) progress?.Report("已分析 "+level.Count/60+" 分钟录播"+Remaining(elapsed.Elapsed.TotalSeconds,level.Count,seconds));
                }
            },token);
        }

        bool localLevelCandidate;
        // Quiet performances following a loud song can fall below the global threshold.
        // Only search uncovered gaps, and require review for these extra candidates.
        static List<SongCut> DetectRecording(List<double> level,List<double> bass)
        {
            var hits=Detect(level,bass);
            var result=new List<SongCut>();
            int start=0;
            for(int i=0;i<=hits.Count;i++){
                int end=i<hits.Count?hits[i].Start:level.Count;
                int size=end-start;
                if(size>=60){
                    foreach(var extra in Detect(level.GetRange(start,size),bass.GetRange(start,size))){
                        extra.Start+=start;extra.End+=start;extra.localLevelCandidate=true;
                        result.Add(extra);
                    }
                }
                // Short encores and weak-bass vocals in gaps require review.
                for(int cursor=start;cursor<end;){
                    while(cursor<end&&level[cursor]<-46)cursor++;
                    int first=cursor,last=cursor;
                    while(cursor<end&&cursor-last<4){
                        if(level[cursor]>=-46)last=cursor;
                        cursor++;
                    }
                    int length=last-first+1;
                    if(length<35||length>540||first>=end||result.Any(x=>x.End>first&&x.Start<=last))continue;
                    int voiced=0,weak=0,backing=0;
                    for(int s=first;s<=last;s++){
                        if(level[s]<-43)continue;
                        voiced++;
                        if(bass[s]<level[s]-16)weak++;
                        if(bass[s]>-48&&bass[s]>level[s]-16)backing++;
                    }
                    if(voiced<length*.86)continue;
                    var envelope=level.GetRange(first,length).OrderBy(x=>x).ToArray();
                    double spread=envelope[9*length/10]-envelope[length/10];
                    bool solo=weak>=voiced*.7&&spread>=3&&spread<=17&&length>=45;
                    bool reprise=length<60&&backing>=length*.75;
                    if(!solo&&!reprise)continue;
                    result.Add(new SongCut{Start=first,End=last+1,Coverage=100*backing/length,localLevelCandidate=true});
                }
                if(i<hits.Count){result.Add(hits[i]);start=hits[i].End;}
            }
            return result.OrderBy(c=>c.Start).ToList();
        }

        static List<SongCut> Detect(List<double> level,List<double> bass)
        {
            var cuts=new List<SongCut>();
            if(level.Count<60) return cuts;
            int p=(int)(level.Count*.9);
            double volume=Math.Max(-42,level.OrderBy(x=>x).ElementAt(p)-6);
            double beat=Math.Max(-48,bass.OrderBy(x=>x).ElementAt(p)-10);
            var hits=Enumerable.Range(0,level.Count).Where(i=>level[i]>volume && bass[i]>beat && bass[i]>level[i]-16).ToArray();
            for(int i=0;i<hits.Length;)
            {
                int first=i, a=hits[i++], b=a;
                while(i<hits.Length && hits[i]-b<=18)
                {
                    bool silence=false;
                    for(int j=b+1;j<hits[i];j++) if(level[j]<-65) { silence=true; break; }
                    // Keep a short breath inside a song. A sustained level drop
                    // between two full performances is a candidate boundary.
                    int gap=hits[i]-b-1;
                    if(!silence&&gap>=8&&b-a>=59&&level.Count-hits[i]>=60){
                        var valley=level.GetRange(b+1,gap).OrderBy(x=>x).ElementAt(gap/2);
                        if(valley<volume-11&&level.Skip(hits[i]).Take(60).Count(x=>x>volume)>=40)silence=true;
                    }
                    if(silence) break;
                    b=hits[i++];
                }
                int length=b-a+1, density=100*(i-first)/length;
                if(length<60 || length>720 || density<68) continue;
                int left=a,right=b;
                int next=i<hits.Length ? (b+hits[i]+1)/2 : level.Count;
                while(left>0 && a-left<22 && level[left-1]>-48 && bass[left-1]>-52) left--;
                while(right+1<level.Count && right-b<15 && level[right+1]>-48 && bass[right+1]>-52) right++;
                int previous=cuts.Count==0 ? 0 : cuts.Last().End;
                cuts.Add(new SongCut{Start=Math.Max(previous,left-1),End=Math.Min(next,right+2),Coverage=density});
            }
            return cuts;
        }

        internal static readonly Dictionary<string,string> Themes=new Dictionary<string,string>{
            {"22632424","DB7D74"},{"22637261","E799B0"},{"22625027","576690"},
            {"30849777","C93773"},{"30858592","7252C0"}};
        public static string Room(string path)
        {
            var dvr=Regex.Match(path??"", @"[\\/](\d+)[\\/]editor-[0-9a-f]+\.m3u8$",RegexOptions.IgnoreCase);
            if(dvr.Success)return dvr.Groups[1].Value;
            var folder=Regex.Match(RoomPath(path), @"(?:^|[\\/])(\d{5,10})-[^\\/]+[\\/]",RegexOptions.RightToLeft);
            if(folder.Success)return folder.Groups[1].Value;
            return Themes.Keys.FirstOrDefault(id=>Regex.IsMatch(path??"", @"(?<!\d)"+id+@"(?!\d)")) ?? "";
        }
        static string Time(int cs) => TimeSpan.FromMilliseconds(cs*10.0).ToString(@"h\:mm\:ss\.ff");
        // LRC timestamps are relative to the full recording, not to the exported clip.
        public bool EmbeddedLyrics {get;private set;}
        public string Lyrics(string file,CancellationToken token=default)=>SourceLyrics?"":ReviewLyrics(file,token);
        string ReviewLyrics(string file,CancellationToken token)=>BuildWords(file,token,null,false);
        string BuildWords(string file,CancellationToken token,string vocal,bool assign)
        {
            var lrc=Path.ChangeExtension(file,".lrc");
            if(Alignment=="" && (vocalCheckStarted || !File.Exists(lrc))) return "";
            var cues=new SortedDictionary<int,string>();
            var stamp=new Regex(@"\[(\d{1,4}):([0-5]\d)(?:\.(\d{1,3}))?\]");
            var text=Alignment!=""?Alignment:File.ReadAllText(lrc);
            int.TryParse(Regex.Match(text,@"\[offset:([+-]?\d+)\]").Groups[1].Value,out int offset);
            foreach(var line in text.Split('\n'))
            {
                var lyric=stamp.Replace(line,"").Trim().Replace("{","（").Replace("}","）").Replace("\\","＼");
                foreach(Match m in stamp.Matches(line))
                    cues[(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value)-Start)*100+
                        int.Parse(m.Groups[3].Value.PadRight(2,'0').Substring(0,2))-offset/10]=lyric;
            }
            var room=Room(file);
            if(!Themes.TryGetValue(room,out string rgb)) rgb="FB7299";
            var matched=new List<(int begin,int end,string text)>();
            var lines=cues.ToArray();
            for(int i=0;i<lines.Length;i++)
            {
                int t=lines[i].Key, end=Math.Min((End-Start)*100,Math.Min(t+(Alignment==""?1200:3000),i+1<lines.Length?lines[i+1].Key:int.MaxValue));
                if(end<=Math.Max(0,t) || lines[i].Value.Length==0) continue;
                matched.Add((Math.Max(0,t),end,lines[i].Value));
            }
            if(assign){MatchCast(file,vocal,matched,token);return "";}
            return StaffLyrics(room,matched,file,token);
        }

        public void Export(string file,string output,CancellationToken token,bool live=false,bool clean=false)
        {
            if(Start<0 || End<=Start || File.Exists(output)) throw new IOException("请检查时间范围和输出文件名");
            string dir=Path.GetDirectoryName(output), id=Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(dir);
            string tmp=Path.Combine(dir,id+".mp4"), ass=Path.Combine(dir,id+".ass");
            try
            {
                string lyrics=clean || Kind=="翻跳" || Kind=="舞蹈"?"":Lyrics(file,token);
                EmbeddedLyrics=lyrics.Length>0;
                if(lyrics.Length>0) File.WriteAllText(ass,lyrics,Encoding.UTF8);
                string filter=lyrics.Length>0?" -vf ass="+id+".ass":"";
                string phase=live && lyrics.Length==0?"正在导出":"正在导出 · 压制中";
                ShowTransfer(phase,0);
                Run(dir,$"-stats_period 0.25 -progress pipe:1 -nostats -ss {Start} -i \"{file}\" -t {End-Start} -map 0:v:0 -map 0:a:0"+filter+
                    (live && lyrics.Length==0 ? " -c:v copy" : " -c:v libx264 -threads 6 -preset veryfast -crf 18 -pix_fmt yuv420p") +
                    $" -c:a aac -b:a 192k -movflags +faststart {id}.mp4",
                    s=>{
                        using var reader=new StreamReader(s,Encoding.UTF8,false,4096,true);
                        double previous=0;
                        while(reader.ReadLine() is string line)
                            if(line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12),out var us)){
                                previous=Math.Max(previous,Math.Min(99d,us/10000d/(End-Start)));
                                ShowTransfer(phase,previous);
                            }
                    },token);
                token.ThrowIfCancellationRequested();
                if(new FileInfo(tmp).Length<1024) throw new IOException("片段为空");
                File.Move(tmp,output);
            }
            finally { ShowTransfer(); File.Delete(tmp); File.Delete(ass); }
        }
        public bool Conflicting;
        public string Kind="待确认", Track="", Saved="";
        public bool Submitted;
        // DVR exports use <room>-<name>/歌舞切片/yyyyMMdd-HHmmss/<start>-<end>.mp4.
        // The timestamp looks like a room ID but belongs to the clip, not its owner.
        private static string RoomPath(string path)
        {
            var normalized=(path??"").Replace('/','\\');
            int marker=normalized.LastIndexOf(@"\歌舞切片\",StringComparison.Ordinal);
            return marker<0?normalized:normalized.Substring(0,marker+1);
        }
        private static string StreamerDirectory(string file)
        {
            var dir=Path.GetDirectoryName(RoomPath(file));
            var fallback=Path.GetDirectoryName(dir);
            for(int i=0;i<5 && !string.IsNullOrEmpty(dir);i++,dir=Path.GetDirectoryName(dir))
                if(Regex.IsMatch(Path.GetFileName(dir),@"^\d{5,}-.+"))return dir;
            return fallback;
        }
        public static string Anchor(string path)
        {
            string folder=Path.GetFileName(StreamerDirectory(path)??"");
            return Regex.IsMatch(folder,@"^\d+-.+") ? Regex.Replace(folder,@"^\d+-","") : Path.GetFileNameWithoutExtension(path).Split('-')[0];
        }
        public static UploadOverrides Metadata(string source,string track,string kind,string cast="")
        {
            var folder=StreamerDirectory(source);
            var name=string.IsNullOrWhiteSpace(cast)?Host(source):NormalizeCast(cast);
            var tags=StreamerTagPresetStore.Get(folder);
            var desc=BiliUploadOrchestrator.ReadDescriptionTxt(folder);
            var room=Room(source);
            var url="https://live.bilibili.com/"+room;
            return PostingDesk.Apply(UserSessionStore.Load()?.Uid??0,"歌舞",Host(source),track,new UploadOverrides{
                Title=CaptionTitle(source,track,kind,name),
                Tags=BiliUploadOrchestrator.NormalizeTags((tags??"")+","+name+","+kind+","+(kind=="唱跳"?"翻唱,":"")+track),
                Source=url,Desc=RecordingTitle(source)+(desc??"").TrimStart('\r','\n'),Copyright=2});
        }

        // Use explicit track cues and time-local audience evidence. Never infer a cover from volume alone.
        public static void Identify(string path,List<SongCut> cuts,CancellationToken token)
        {
            if(cuts.Count==0) return;
            string lrc=Path.ChangeExtension(path,".lrc");
            if(File.Exists(lrc))
            {
                string current="";
                foreach(string line in File.ReadLines(lrc))
                {
                    var title=Regex.Match(line,@"\[ti:([^\]]+)\]",RegexOptions.IgnoreCase);
                    if(title.Success) current=title.Groups[1].Value.Trim();
                    var stamp=Regex.Match(line,@"\[(\d{1,4}):(\d\d)");
                    if(!stamp.Success || current.Length==0) continue;
                    int t=int.Parse(stamp.Groups[1].Value)*60+int.Parse(stamp.Groups[2].Value);
                    var hit=cuts.FirstOrDefault(c=>t>=c.Start && t<c.End);
                    if(hit!=null) { hit.Track=current; current=""; }
                }
            }
            var xml=Path.ChangeExtension(path,".xml");
            if(!File.Exists(xml)) return;
            var votes=cuts.ToDictionary(c=>c,c=>new List<string>());
            var voters=cuts.ToDictionary(c=>c,c=>new HashSet<string>());
            var namePattern=new Regex(@"《([^《》\r\n]{1,40})》|(?:歌名|曲名|正在播放|翻唱|翻跳)\s*[:：]\s*([^，。！？\[\]]{1,40})$");
            try
            {
                using(var stream=new FileStream(xml,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(stream))
                {
                    string line;
                    while((line=reader.ReadLine())!=null)
                    {
                        token.ThrowIfCancellationRequested();
                        int i=line.IndexOf("<d p=\"",StringComparison.Ordinal);
                        if(i<0) continue;
                        int j=line.IndexOf(',',i+6);
                        if(j<0 || !double.TryParse(line.Substring(i+6,j-i-6),System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,out double t)) continue;
                        if(t>cuts.Last().End+10) continue;
                        var cut=cuts.FirstOrDefault(c=>t>=c.Start && t<c.End);
                        if(cut==null) continue;
                        int end=line.LastIndexOf("</d>",StringComparison.Ordinal);
                        int start=line.IndexOf('>',j)+1;
                        if(start==0 || end<=start) continue;
                        string msg=System.Net.WebUtility.HtmlDecode(line.Substring(start,end-start)).Trim();
                        var m=namePattern.Match(msg);
                        if(m.Success) votes[cut].Add("曲"+(m.Groups[1].Value+m.Groups[2].Value).Trim());
                        if(Regex.IsMatch(msg,"[?？]|是不是|难道|不是|没唱|没有唱|假唱|对口型|上次是|吗|嘛")) continue;
                        int close=line.IndexOf('"',j);
                        if(close<0)continue;
                        var fields=line.Substring(j+1,close-j-1).Split(',');
                        string who=fields.Length>5?fields[5]:"";
                        if(who=="" || who=="0")who=msg;
                        cut.VotePerformer(msg,fields.Length>5?fields[5]:"");
                        void Vote(string label)
                        {
                            if(voters[cut].Add(label+"|"+who)) votes[cut].Add(label);
                        }
                        if(Regex.IsMatch(msg,"唱跳|边唱边跳|边跳边唱|又唱又跳"))Vote("唱跳");
                        if(msg.Contains("翻跳")) Vote("明确翻跳");
                        if(msg.Contains("翻唱")) Vote("明确翻唱");
                        if(Regex.IsMatch(msg,"翻跳|跳舞|舞蹈|跳得|跳的好|宅舞")) Vote("舞蹈");
                        if(Regex.IsMatch(msg,"翻唱|唱歌|唱得|唱的好|真唱|开麦|歌声|开口跪|气息")) Vote("演唱");
                    }
                }
            }
            catch(IOException) { return; }
            foreach(var cut in cuts)
            {
                var v=votes[cut];
                int dance=v.Count(x=>x=="舞蹈"),sing=v.Count(x=>x=="演唱");
                int both=v.Count(x=>x=="唱跳");
                cut.Kind="待确认";
                if(both>=2) cut.Kind="唱跳";
                else if(sing>=2 && dance>=2) cut.Kind="唱跳";
                else if(sing>=2) cut.Kind=v.Count(x=>x=="明确翻唱")>=2?"翻唱":"演唱";
                else if(dance>=2 && sing==0 && both==0) cut.Kind=v.Count(x=>x=="明确翻跳")>=3?"翻跳":"舞蹈";
                cut.Conflicting=(both>0 || sing>0) && v.Contains("明确翻跳");
                if(cut.Conflicting)cut.Kind="待确认";
                var names=v.Where(x=>x.StartsWith("曲")).GroupBy(x=>x,StringComparer.OrdinalIgnoreCase).OrderByDescending(g=>g.Count()).ToList();
                if(cut.Track=="" && names.Count>0 && names[0].Count()>=2 && (names.Count==1 || names[0].Count()>names[1].Count()))
                    cut.Track=names[0].Key.Substring(1);
            }
        }

        // Correlate the bass envelope with local backing tracks. Require a clear winner.
        public static string Library => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),"kirakira","曲库");
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string,Tuple<long,double[]>> references=
            new System.Collections.Concurrent.ConcurrentDictionary<string,Tuple<long,double[]>>();
        static double Score(double[] reference,List<double> observed,SongCut c)
        {
            double best=0;
            int length=c.End-c.Start;
            if(Math.Abs(length-reference.Length)>Math.Max(50,length*.3)) return 0;
            for(int shift=-40;shift<=40;shift++)
            {
                int lo=Math.Max(0,-shift), hi=Math.Min(reference.Length,length-shift);
                if(hi-lo<Math.Max(45,length*.7)) continue;
                double x=0,y=0,xx=0,xy=0,yy=0;
                int n=0;
                for(int j=lo;j<hi;j++)
                {
                    double a=reference[j],b=observed[c.Start+j+shift];
                    if(a< -60 || b< -60) continue;
                    x+=a; y+=b; xx+=a*a; xy+=a*b; yy+=b*b; n++;
                }
                if(n<45 || xx-x*x/n<n*3 || yy-y*y/n<n*3) continue;
                double score=(xy-x*y/n)/Math.Sqrt((xx-x*x/n)*(yy-y*y/n));
                best=Math.Max(best,score);
            }
            return best;
        }
        static void MatchLibrary(List<SongCut> cuts,List<double> bass,CancellationToken token)
        {
            if(!Directory.Exists(Library) || !cuts.Any(c=>c.Track=="")) return;
            var pending=cuts.Where(c=>c.Track=="").ToArray();
            var scores=pending.ToDictionary(c=>c,c=>new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase));
            try
            {
                foreach(string file in new[]{Library,Path.Combine(Library,"原唱")}
                    .Where(Directory.Exists).SelectMany(dir=>Directory.EnumerateFiles(dir)))
                {
                    token.ThrowIfCancellationRequested();
                    if(!Regex.IsMatch(file,@"\.(flac|mp3|wav|m4a|aac|ogg|mp4)$",RegexOptions.IgnoreCase)) continue;
                    try
                    {
                        var stamp=File.GetLastWriteTimeUtc(file).Ticks;
                        if(!references.TryGetValue(file,out var entry) || entry.Item1!=stamp)
                        {
                            var low=new List<double>();
                            ReadAudio(file,0,new List<double>(),low,token,null,760);
                            references[file]=entry=Tuple.Create(stamp,low.ToArray());
                        }
                        string title=Path.GetFileNameWithoutExtension(file);
                        foreach(var c in pending)
                        {
                            scores[c].TryGetValue(title,out var prev);
                            scores[c][title]=Math.Max(prev,Score(entry.Item2,bass,c));
                        }
                    }
                    catch(IOException) {}
                }
                foreach(var c in pending)
                {
                    var ordered=scores[c].OrderByDescending(kv=>kv.Value).Take(2).ToArray();
                    if(ordered.Length>0 && ordered[0].Value>=.78 && (ordered.Length==1 || ordered[0].Value-ordered[1].Value>.08))
                    {
                        var pair=ordered[0].Key.Split(new[]{" - "},2,StringSplitOptions.None);
                        c.Track=pair.Last().Trim();
                        if(pair.Length==2)c.Artist=pair[0].Trim();
                    }
                }
            }
            catch(UnauthorizedAccessException) {}
            catch(IOException) {}
        }
        public sealed class LiveScan
        {
            readonly List<double> levels=new List<double>(), lows=new List<double>();
            int through;
            internal Task PendingWork {get;private set;}=Task.CompletedTask;
            internal void QueueAnalysis(SongCut cut,string source,string raw,string stem,CancellationToken token,
                bool manual=false,bool online=false,string key="")
            {
                // Only the extracted clip is needed for DVR analysis. Keep costly voice,
                // lyric and lookup work serial without pausing the live audio reader.
                var previous=PendingWork;
                cut.Mark("片段已提取 · 等待分析");
                PendingWork=Task.Run(async ()=>{
                    try{
                        await previous.ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        await cut.Prepare(source,raw,stem,token,manual,online,key).ConfigureAwait(false);
                    }catch(OperationCanceledException) when(token.IsCancellationRequested){
                        cut.Mark("分析已停止，可重新识别",File.Exists(raw));
                    }catch(Exception ex){
                        cut.Mark("分析失败 · "+ex.Message,File.Exists(raw));
                        Serilog.Log.Warning(ex,"歌舞片段分析失败，继续检测后续片段 {File}",raw);
                    }finally{
                        if(manual)Notices.TryRemove(source,out _);
                    }
                });
            }
            public int Seconds=>levels.Count;
            public List<SongCut> Poll(string file,bool final,CancellationToken token)
            {
                var a=new List<double>(); var b=new List<double>();
                ReadAudio(file,levels.Count,a,b,token,null);
                levels.AddRange(a); lows.AddRange(b);
                // An earlier detection must not be re-merged with the next song as
                // the overall level changes. Keep analysis in source coordinates.
                var ready=DetectRecording(levels.GetRange(through,Seconds-through),lows.GetRange(through,Seconds-through));
                foreach(var cut in ready){cut.Start+=through;cut.End+=through;}
                if(!final)ready.RemoveAll(c=>c.End+20>Seconds);
                Identify(file,ready,token);
                MatchLibrary(ready,lows,token);
                return ready;
            }
            public void Accept(SongCut cut) { through=Math.Max(through,Math.Min(Seconds,cut.End)); }
        }
        public static Task<string> PublishAsync(string output,UploadOverrides options,IProgress<string> progress,CancellationToken token,Action beforeSubmit,IProgress<double> transfer=null)
        {
            if(string.IsNullOrWhiteSpace(options.Source)) throw new ArgumentException("未知房间号");
            var cookie=UserSessionStore.Load()?.Cookie;
            if(string.IsNullOrWhiteSpace(cookie)) throw new InvalidOperationException("请先登录哔哩哔哩");
            return new BiliUploadOrchestrator().PublishClipsAsync(new[]{output},cookie,options,progress,token,beforeSubmit,transfer);
        }
    }
}
