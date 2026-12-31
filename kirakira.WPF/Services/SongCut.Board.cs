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

        internal static async Task<int> ScanRecording(string file,string folder,bool online,string key,
            CancellationToken ct,IProgress<string> progress,long autoOwner=0)
        {
            // Detect across the entire recording once. A slow lookup or a broken export must
            // never keep later candidates from appearing in the list.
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
                foreach(var c in pending){
                    ct.ThrowIfCancellationRequested();
                    progress.Report("正在提取 "+(++index)+" / "+pending.Count+" 段");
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
                index=0;
                foreach(var c in ready){
                    ct.ThrowIfCancellationRequested();
                    progress.Report("正在识别 "+(++index)+" / "+ready.Length+" 段");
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
        internal async Task Approve(string track,string kind,bool upload,CancellationToken ct){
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
                if(meta.Title.Length>80)throw new InvalidOperationException("标题超过 80 字");
                var ass=NeedsLyrics && File.Exists(PreparedAss)?OutputLyrics():"";
                if(NeedsLyrics && !ass.Split('\n').Any(x=>x.StartsWith("Dialogue:")))
                    throw new InvalidOperationException("缺少歌词，请先重新识别或导入字幕");
                if(Math.Abs((MediaProbe.Probe(Saved)?.DurationSec??0)-(End-Start))>2)
                    throw new InvalidOperationException("片段时长异常，不能提交");
                ct.ThrowIfCancellationRequested();
                await QueueClip(Source,Saved,Stem,ass,true,upload).ConfigureAwait(false);
            }finally{Processing=false;}
        }

        internal async Task Recheck(string track,string kind,string key,CancellationToken ct){
            if(!Ready || Processing)return;
            Processing=true;
            try{
                if(track!=Track){Artist="";matchedName="";songOriginMs=null;neteaseId=0;singleSignature=false;}
                Track=track;Kind=kind;PreparedAss="";
                await RecognitionGate.WaitAsync(ct).ConfigureAwait(false);
                try{
                    if(SourceLyrics){Mark("原画已有字幕，无需补字",true);return;}
                    Rows.Clear();Singer.Clear();
                    await Enrich(Source,key,ct).ConfigureAwait(false);
                }finally{RecognitionGate.Release();}
                SaveReview(Source,Stem,NeedsLyrics?Lyrics(Source,ct):"",ct);
                Mark("待确认 · "+Recognition,true);PersistCard();
            }finally{Processing=false;}
        }
        void SaveReview(string source,string stem,string ass,CancellationToken ct){
            if(!NeedsLyrics)return;
            var text=string.IsNullOrEmpty(ass) && draftRows.Count>0 && Recognition.Contains("现场双轨转写")?DraftAss(source,ct):ass;
            if(string.IsNullOrEmpty(text))return;
            CaptionLayer=null;
            PreparedAss=stem+".review.ass";
            File.WriteAllText(PreparedAss,text,System.Text.Encoding.UTF8);
        }
    }
}
