using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut : System.ComponentModel.INotifyPropertyChanged
    {
        public sealed class Meter
        {
            public string Text {get;}
            public double Value {get;}
            public System.Windows.Visibility Visible {get;}
            public System.Windows.Visibility Bar {get;}
            internal Meter(string phase,double? value){
                Value=Math.Max(0,Math.Min(100,value??0));
                Text=value.HasValue?$"{phase}   {Math.Floor(Value)}%":phase;
                Visible=string.IsNullOrEmpty(phase)?System.Windows.Visibility.Collapsed:System.Windows.Visibility.Visible;
                Bar=value.HasValue?Visible:System.Windows.Visibility.Collapsed;
            }
        }
        volatile Meter meter=new Meter("",null);
        public Meter Transfer=>meter;
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        internal void ShowTransfer(string phase="",double? value=null){
            meter=new Meter(phase,value);
            PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Transfer)));
        }
        internal static SongCut CardFor(string input)=>Board.Values.FirstOrDefault(c=>string.Equals(c.Saved,input,StringComparison.OrdinalIgnoreCase));

        internal static readonly ConcurrentDictionary<string,SongCut> Board=new ConcurrentDictionary<string,SongCut>(StringComparer.OrdinalIgnoreCase);
        internal string Source="", Stem="", Note="", Rendered="", PreparedAss="";
        internal ClipLayer CaptionLayer;
        internal ClipLayer LoadCaption(){
            if(CaptionLayer==null || PreparedAss!=CaptionLayer.FileName)
                CaptionLayer=ClipLayer.Read(PreparedAss);
            return CaptionLayer;
        }
        internal string OutputLyrics(){
            var layer=LoadCaption();
            return CaptionScript.Shift(layer.Ass,layer.X,layer.Y);
        }
        internal volatile bool Ready, Processing, Ignored;
        internal int Revision;
        public string Label => string.IsNullOrWhiteSpace(Track)?"曲名待确认":Track;
        public string Range => Kind+"   "+TimeSpan.FromSeconds(Start).ToString(@"hh\:mm\:ss")+" – "+TimeSpan.FromSeconds(End).ToString(@"hh\:mm\:ss");
        public string Badge => Note;
        public BitmapImage ClipPoster {get;private set;}
        internal void Mark(string text,bool ready=false){
            Note=text;Ready=ready;Interlocked.Increment(ref Revision);
        }
        internal bool Register(string source,string stem){
            Source=source;Stem=stem;
            if(!Board.TryAdd(stem,this))return false;
            Mark("正在提取片段");return true;
        }
        internal void MakePoster(string file,CancellationToken ct){
            if(ClipPoster!=null)return;
            try{
                using(var ms=new MemoryStream()){
                    Run(Path.GetDirectoryName(file),$"-ss 3 -i \"{file}\" -frames:v 1 -vf scale=320:-2 -f image2pipe -c:v mjpeg -",s=>s.CopyTo(ms),ct);
                    ms.Position=0;
                    var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
                    img.StreamSource=ms;img.EndInit();img.Freeze();ClipPoster=img;Interlocked.Increment(ref Revision);
                }
            }catch(Exception) when(!ct.IsCancellationRequested){}
        }

        internal static string Remaining(double elapsed,double completed,double total){
            if(elapsed<1||completed<=0||total<=completed)return "";
            double estimate=elapsed*(total-completed)/completed;
            if(double.IsNaN(estimate)||double.IsInfinity(estimate)||estimate>86400)return "";
            return " · 本阶段约剩 "+(estimate<60?Math.Ceiling(estimate)+" 秒":Math.Ceiling(estimate/60)+" 分钟");
        }
        internal static async Task<int> ScanRecording(string file,string folder,bool online,string key,
            CancellationToken ct,IProgress<string> progress,long autoOwner=0)
        {
            // Detect across the entire recording once. A slow lookup or a broken export must
            // never keep later candidates from appearing in the list.
            RestoreCards(file,folder);
            var cuts=Scan(file,ct,progress);
            Directory.CreateDirectory(folder);
            var pending=new System.Collections.Generic.List<SongCut>();
            int failed=0,existing=0;
            try{
                foreach(var c in cuts){
                    ct.ThrowIfCancellationRequested();
                    var stem=Path.Combine(folder,c.Start+"-"+c.End);
                    if(File.Exists(stem+".queued")||File.Exists(stem+".ignored")||File.Exists(stem+".submitted")||
                        File.Exists(stem+".kiradance.submitted")||File.Exists(stem+".kiracaption.submitted")||
                        !c.Register(file,stem)){existing++;continue;}
                    pending.Add(c);
                    c.Mark("等待提取");
                }
                progress.Report("全片扫描完成 · "+cuts.Count+" 个候选片段");
                int index=0;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                foreach(var c in pending){
                    ct.ThrowIfCancellationRequested();
                    progress.Report("正在提取 "+(++index)+" / "+pending.Count+" 段"+Remaining(watch.Elapsed.TotalSeconds,index-1,pending.Count));
                    try{
                        if(c.IsOutro(file,ct)){c.Ignored=true;continue;}
                        c.Mark("正在提取片段");
                        c.Saved=c.Stem+".mp4";
                        if(!File.Exists(c.Saved))c.Export(file,c.Saved,ct,true,true);
                        c.MakePoster(c.Saved,ct);
                        c.Mark("已提取 · 等待识别");
                    }catch(Exception ex) when(!ct.IsCancellationRequested){
                        failed++;c.Mark("提取失败 · "+ex.Message);
                        Serilog.Log.Warning(ex,"歌舞片段提取失败，继续处理 {Stem}",c.Stem);
                    }
                }
                var ready=pending.Where(c=>!c.Ignored&&File.Exists(c.Saved)).ToArray();
                index=0;watch.Restart();
                foreach(var c in ready){
                    ct.ThrowIfCancellationRequested();
                    progress.Report("正在识别 "+(++index)+" / "+ready.Length+" 段"+Remaining(watch.Elapsed.TotalSeconds,index-1,ready.Length));
                    try{await c.Prepare(file,c.Saved,c.Stem,ct,true,online,key,autoOwner).ConfigureAwait(false);}
                    catch(Exception ex) when(!ct.IsCancellationRequested){
                        failed++;c.Mark("识别未完成 · 可手动复核",true);
                        Serilog.Log.Warning(ex,"歌舞识别失败，继续处理 {Stem}",c.Stem);
                    }
                }
                ct.ThrowIfCancellationRequested();
                int queued=ready.Count(c=>File.Exists(c.Stem+".queued"));
                progress.Report("全片分析完成 · "+(ready.Length-queued)+" 段可复核"+(queued>0?" · "+queued+" 段已排队":"")+
                    (existing>0?" · "+existing+" 段已有记录":"")+(failed>0?" · "+failed+" 段需重试":""));
                return ready.Length;
            }finally{
                foreach(var c in pending.Where(c=>!c.Ready && !c.Ignored)){
                    if(ct.IsCancellationRequested && File.Exists(c.Saved))c.Mark("已停止 · 可重新识别",true);
                    else Board.TryRemove(c.Stem,out _);
                }
            }
        }

        internal async Task Inspect(string source,string folder,bool online,CancellationToken ct,string key="",LiveScan live=null){
            if(IsOutro(source,ct))return;
            Directory.CreateDirectory(folder);
            var stem=Path.Combine(folder,Start+"-"+End);
            if(File.Exists(stem+".queued") || !Register(source,stem))return;
            try{
                Saved=stem+".mp4";
                if(!File.Exists(Saved))Export(source,Saved,ct,true,true);
                if(Path.GetExtension(source).Equals(".m3u8",StringComparison.OrdinalIgnoreCase)){
                    // The saved file starts at zero. Acknowledge the absolute end
                    // before rebasing the card to this file's own clock.
                    live?.Accept(this);
                    End-=Start;Start=0;Source=Saved;
                    if(live!=null)live.QueueAnalysis(this,Saved,Saved,stem,ct,true,online,key);
                    else await Prepare(Saved,Saved,stem,ct,true,online,key).ConfigureAwait(false);
                }else await Prepare(source,Saved,stem,ct,true,online,key).ConfigureAwait(false);
            }catch(Exception e){Mark("处理未完成 · "+e.Message,File.Exists(Saved));throw;}
        }

        internal void UseOriginal(bool value){SourceLyrics=value;}
        internal async Task Approve(string track,string kind,bool upload,CancellationToken ct,long ownerUid=0){
            lock(this){
                if(!Ready || Processing || Submitted || Ignored)throw new InvalidOperationException("当前片段不可提交");
                Processing=true;
            }
            try{
                if(string.IsNullOrWhiteSpace(track) || !(kind=="翻唱" || kind=="翻跳" || kind=="唱跳"))
                    throw new InvalidOperationException("请核对曲名和类型");
                if(upload && (Room(Source)=="" || (UserSessionStore.Load()?.Uid??0)<=0))
                    throw new InvalidOperationException("请登录并确认片段所属直播间");
                if(File.Exists(Stem+".submitted") || File.Exists(Stem+".kiradance.submitted") || File.Exists(Stem+".kiracaption.submitted") || File.Exists(Stem+".queued"))
                    throw new InvalidOperationException("请先核对已有任务，避免重复投稿");
                if(!File.Exists(Saved))throw new IOException("片段文件不可用");
                if(!SourceLyrics && Track!=track && kind!="翻跳" && !string.IsNullOrEmpty(PreparedAss))
                    throw new InvalidOperationException("改曲名后请重新识别字幕");
                Track=track;Kind=kind;
                var meta=Metadata(Source,track,kind,Cast);
                if(string.IsNullOrWhiteSpace(meta.Title)||meta.Title!.Length>80)throw new InvalidOperationException("标题超过 80 字");
                var ass=NeedsLyrics && File.Exists(PreparedAss)?OutputLyrics():"";
                if(NeedsLyrics && !ass.Split('\n').Any(x=>x.StartsWith("Dialogue:")))
                    throw new InvalidOperationException("缺少歌词，请先重新识别或导入字幕");
                if(Math.Abs((MediaProbe.Probe(Saved)?.DurationSec??0)-(End-Start))>2)
                    throw new InvalidOperationException("片段时长异常，不能提交");
                ct.ThrowIfCancellationRequested();
                if(upload&&ownerUid>0&&UserSessionStore.Load()?.Uid!=ownerUid)throw new InvalidOperationException("投稿账号已变化");
                await QueueClip(Source,Saved,Stem,ass,true,upload,ownerUid).ConfigureAwait(false);
            }finally{Processing=false;}
        }

        // Work on a separate card. A miss, timeout or cancellation must not destroy edited subtitles.
        SongCut AnalysisCopy(out string file){
            var copy=new SongCut{localLevelCandidate=localLevelCandidate,Start=Start,End=End,Kind=Kind,AcoustKey=AcoustKey,Cast=Cast,Source=Source,Saved=Saved};
            file=Source;
            if(!File.Exists(file)){
                if(!File.Exists(Saved))throw new IOException("找不到录播和切片，请重新选择视频。");
                file=Saved;copy.Start=0;copy.End=End-Start;
            }
            return copy;
        }
        internal async Task<SongCut> ListenAgain(string key,CancellationToken ct){
            var copy=AnalysisCopy(out string file);
            copy.freshLookup=true;
            await RecognitionGate.WaitAsync(ct).ConfigureAwait(false);
            try{await copy.Enrich(file,key,ct,true).ConfigureAwait(false);}
            finally{RecognitionGate.Release();}
            return copy;
        }
        internal async Task Recheck(string track,string kind,string key,CancellationToken ct,SongCut hint=null,string[] localFiles=null,bool medley=false){
            if(!Ready || Processing || Submitted || Ignored)return;
            Processing=true;
            try{
                if(kind=="翻跳" || kind=="舞蹈"){
                    Mark("纯舞蹈片段，无需补字",true);return;
                }
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var previous=Measurement;
                var next=AnalysisCopy(out string file);
                next.Track=track;next.Kind=kind;next.detailedReview=true;next.UseQwen=UseQwen&&localFiles==null;
                if(localFiles!=null){
                    if(localFiles.Length<1||localFiles.Length>8||string.IsNullOrWhiteSpace(track))throw new InvalidDataException("请填写曲名并选择 1 至 8 份歌词");
                    var versions=localFiles.Select(p=>{
                        if(new FileInfo(p).Length>512000)throw new InvalidDataException("单份歌词不能超过 500 KB");
                        return File.ReadAllLines(p).Take(1000).ToArray();
                    }).ToArray();
                    if(medley){
                        var text=versions.SelectMany(r=>EditionRows(r)).Take(401).ToArray();
                        if(text.Length>400)throw new InvalidDataException("串烧超过 400 行，请拆成两段");
                        versions=new[]{text};
                    }
                    next.suppliedEditions=versions;
                }
                if(hint==null || hint.Track!=track)hint=this;
                if(track!="" && hint.Track==track){
                    next.Artist=hint.Artist;next.Provider=hint.Provider;
                    next.ConfirmedTrack=hint.ConfirmedTrack;next.Conflicting=hint.Conflicting;
                    if(hint.matchedName==track){
                        next.matchedName=track;next.neteaseId=hint.neteaseId;
                        next.songOriginMs=hint.songOriginMs;next.backingMatch=hint.backingMatch;
                    }
                }
                await RecognitionGate.WaitAsync(ct).ConfigureAwait(false);
                try{await next.Enrich(file,key,ct).ConfigureAwait(false);}
                finally{RecognitionGate.Release();}
                ct.ThrowIfCancellationRequested();
                if(next.Alignment==""&&next.MissingLines.Count>0){
                    MissingLines.Clear();MissingLines.AddRange(next.MissingLines);Unmatched=MissingLines.Count;
                    HasGrades=false;
                }
                var ass=next.ReviewLyrics(file,ct);
                if(string.IsNullOrWhiteSpace(ass)&&File.Exists(PreparedAss)){
                    Recognition=next.Recognition+" · 已保留原有字幕";
                    Measurement=$"本次未匹配 · {timer.Elapsed.TotalSeconds:0.0} 秒 · "+Recognition;
                    Mark("歌词未匹配，请核对歌名和版本",true);PersistCard();
                    return;
                }
                next.SaveReview(file,Stem,ass,ct);
                if(!File.Exists(next.PreparedAss)){
                    Recognition=next.Recognition+(File.Exists(PreparedAss)?" · 已保留原有字幕":"");
                    Measurement=$"本次未匹配 · {timer.Elapsed.TotalSeconds:0.0} 秒 · "+Recognition;
                    Mark("歌词未匹配，请核对歌名和版本",true);PersistCard();
                    return;
                }
                Edition=next.Edition;EditionCount=next.EditionCount;
                Track=next.Track;Artist=next.Artist;Kind=kind;Provider=next.Provider;
                matchedName=next.matchedName;neteaseId=next.neteaseId;songOriginMs=next.songOriginMs;
                backingMatch=next.backingMatch;ConfirmedTrack=false;
                Recognition=next.Recognition;PreparedAss=next.PreparedAss;CaptionLayer=null;
                MissingLines.Clear();MissingLines.AddRange(next.MissingLines);
                HasGrades=next.HasGrades;Unmatched=next.Unmatched;CheckTimes.Clear();CheckTimes.UnionWith(next.CheckTimes);
                assistedAt.Clear();assistedAt.AddRange(next.assistedAt);clockOnly=next.clockOnly;
                TimingGrade=0;WordSweep=false;Rows=next.Rows;Singer=next.Singer;CastIssue=next.CastIssue;
                if(Cast=="")Cast=next.Cast;
                Previous=previous;
                Measurement=(next.ModelPath.Length>0?next.ModelPath:"常规匹配")+$" · {timer.Elapsed.TotalSeconds:0.0} 秒 · "+Quality;
                Mark("待确认 · "+Recognition,true);PersistCard();
            }finally{Processing=false;}
        }
        // Times are relative to the extracted clip, in hundredths of a second.
        // One point translates the track. Two limit the tempo correction to the
        // interval between them and hold the offsets constant outside it.
        internal static int MapCue(int t,int a,int target,int? b,int? second){
            if(b.HasValue!=second.HasValue||b.HasValue&&(b.Value<=a||second.Value<=target))
                throw new InvalidDataException("请按先后顺序选择两句，第二句的时间要晚于第一句。");
            if(!b.HasValue||t<=a)return checked(t+target-a);
            if(t>=b.Value)return checked(t+second.Value-b.Value);
            return target+(int)Math.Round((double)(t-a)*(second.Value-target)/(b.Value-a));
        }
        internal bool CanAdjust=>!Processing&&!Submitted&&Rows.Count>0&&Stem!=""&&
            string.Equals(PreparedAss,Stem+".review.ass",StringComparison.OrdinalIgnoreCase)&&File.Exists(PreparedAss);
        internal void AdjustClock(int a,int target,int? b,int? second)=>MoveTime(a,target,b,second,false);
        internal void MoveTime(int a,int target,int? b,int? second,bool single)=>MoveSelection(a,target,b,second,single,null);
        internal void MoveSelection(int a,int target,int? b,int? second,bool single,int? last){
            if(!CanAdjust||!Rows.Any(x=>x.begin==a)||b.HasValue&&!Rows.Any(x=>x.begin==b))
                throw new InvalidOperationException("请先完成歌词匹配，再选择有时间的歌词。");
            Processing=true;
            try{
                int Map(int t)=>last.HasValue?(t>=a&&t<=last?t+target-a:t):single?(t==a?target:t):MapCue(t,a,target,b,second);
                int limit=(End-Start)*100;
                if(last.HasValue&&(!Rows.Any(x=>x.begin==last)||last<a||Rows.Where(x=>x.begin>=a&&x.begin<=last).Any(x=>x.begin+target-a<0||x.end+target-a>limit)))
                    throw new InvalidDataException("请按先后顺序选两句，平移后不能超出片段。");
                var updated=last.HasValue?Rows.Select(x=>x.begin>=a&&x.begin<=last?(begin:x.begin+target-a,end:x.end+target-a,x.text):x).ToList():Rows.Select(x=>(begin:Math.Max(0,Map(x.begin)),end:single?x.end:Math.Min(limit,Map(x.end)),x.text)).ToList();
                if(target<0||target>=limit||second<0||second>=limit||updated.Any(x=>x.end-x.begin<12)||
                    updated.Skip(1).Where((x,i)=>x.begin<=updated[i].begin||x.begin<updated[i].end).Any())
                    throw new InvalidDataException("调整会让字幕重叠、过短或超出片段，请缩小偏移量。");
                var layer=LoadCaption();
                var lines=layer.Ass.Replace("\r","").Split('\n');
                int changed=0;
                var changes=Rows.Select((x,i)=>(x,i)).ToDictionary(p=>Time(p.x.begin)+","+Time(p.x.end),p=>p.i);
                var touched=new System.Collections.Generic.HashSet<int>();
                for(int k=0;k<lines.Length;k++){
                    if(!lines[k].StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
                    var fields=lines[k].Split(new[]{','},10);
                    if(fields.Length<10||!changes.TryGetValue(fields[1]+","+fields[2],out var i))continue;
                    var row=updated[i];
                    fields[1]=Time(row.begin);fields[2]=Time(row.end);
                    fields[9]=fields[9].Replace(@"\t(0,"+((Rows[i].end-Rows[i].begin)*10)+",",
                        @"\t(0,"+((row.end-row.begin)*10)+",");
                    lines[k]=string.Join(",",fields);touched.Add(i);changed++;
                }
                if(changed==0||touched.Count!=Rows.Count)
                    throw new InvalidDataException("字幕时间已被其他编辑修改，请重新匹配后校准。");
                var roles=Singer.ToDictionary(x=>Math.Max(0,Map(x.Key)),x=>x.Value);
                var ass=string.Join("\n",lines);
                if(WordSweep){
                    var old=Singer;Singer=roles;
                    try{ass=ReviewLyrics(Room(Source),updated,Source,CancellationToken.None);}
                    finally{Singer=old;}
                }
                var temp=PreparedAss+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.WriteAllText(temp,ass,System.Text.Encoding.UTF8);
                    File.Replace(temp,PreparedAss,null);
                }finally{if(File.Exists(temp))File.Delete(temp);}
                var recheck=Rows.Select((x,i)=>(x,i)).Where(p=>!single||p.x.begin==a||!HasGrades||LineGrade(p.x.begin)!=0)
                    .Select(p=>updated[p.i].begin).ToArray();
                TimingGrade=0;layer.Ass=ass;Rows=updated;Singer=roles;
                Alignment=string.Join("\n",Rows.Select(x=>ClockTag(Start*100+x.begin)+x.text+"\n"+ClockTag(Start*100+x.end)));
                assistedAt.Clear();CheckTimes.Clear();
                foreach(var at in recheck)CheckTimes.Add(at);
                HasGrades=true;VocalReviewRequired=true;
                Recognition="已手动校准 · 试听确认后再投稿";
                Mark(Recognition,true);PersistCard();
            }finally{Processing=false;}
        }

        void SaveReview(string source,string stem,string ass,CancellationToken ct){
            if(!MatchLyrics)return;
            var text=string.IsNullOrEmpty(ass) && draftRows.Count>0 && (clockOnly||Recognition.Contains("现场双轨转写"))?DraftAss(source,ct):ass;
            if(string.IsNullOrEmpty(text))return;
            CaptionLayer=null;
            PreparedAss=stem+".review.ass";
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(stem));
            var temp=PreparedAss+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,text,System.Text.Encoding.UTF8);
                ct.ThrowIfCancellationRequested();
                if(File.Exists(PreparedAss))File.Replace(temp,PreparedAss,null);
                else File.Move(temp,PreparedAss);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
