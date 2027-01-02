using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using Newtonsoft.Json;
using Serilog;
using System.Windows;
using System.Windows.Controls;
namespace kirakira.WPF.Services {
 public sealed partial class SongCut {
    static readonly SemaphoreSlim BatchGate=new SemaphoreSlim(1);
    static int scanning;
    internal static volatile string BatchState="";
    internal bool Pending=>Ready&&!Ignored&&!Submitted;
    internal string Measurement="",Previous="";
    internal string[] Edition=Array.Empty<string>();
    internal int EditionCount;
    internal static string QualityText(int rows,int good,int missing){
        int total=rows+missing;
        return total==0?"暂无可核对歌词":$"覆盖 {rows}/{total}（{100d*rows/total:0.#}%） · 高置信 {good} · 待复核 {rows-good} · 缺 {missing} 行";
    }
    // Lyric cue times are centiseconds relative to the saved performance.
    internal static double[] LyricBounds(double start,double end,int first,int last)
    {
        if(first<0 || last<=first || !(end>start) || last/100d>end-start+.1)return Array.Empty<double>();
        var from=Math.Max(start,start+first/100d-2);
        var to=Math.Min(end,start+last/100d+3);
        return to-from>=.5 ? new[]{from,to} : Array.Empty<double>();
    }

    internal static string CheckCaptionTimes(string ass,double seconds){
        int line=0,count=0;
        bool ReadTime(string value,out double time){
            time=0;
            var p=value.Trim().Split(':');
            if(p.Length!=3||!int.TryParse(p[0],out var h)||h<0||!int.TryParse(p[1],out var m)||m<0||m>=60||
                !double.TryParse(p[2],System.Globalization.NumberStyles.AllowDecimalPoint,System.Globalization.CultureInfo.InvariantCulture,out var s)||s<0||s>=60)return false;
            time=h*3600d+m*60+s;return true;
        }
        using var reader=new StringReader(ass??"");
        while(reader.ReadLine() is string text){
            line++;
            if(!text.TrimStart().StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
            var fields=text.Split(new[]{','},10);
            if(fields.Length<10||!ReadTime(fields[1],out var a)||!ReadTime(fields[2],out var b)||b<=a)
                return $"字幕文件第 {line} 行时间无效，请检查起止位置。";
            if(a>=seconds)return $"字幕文件第 {line} 行从片尾之后开始，请检查歌词偏移。";
            if(!string.IsNullOrWhiteSpace(fields[9]))count++;
        }
        return count>0?"":"字幕没有有效内容，请先检查字幕文件。";
    }
    internal string ReviewAdvice(){
        if(Processing||!Ready)return "正在处理，完成后即可复核";
        if(Submitted)return "已提交，请查看任务进度";
        if(string.IsNullOrWhiteSpace(Track))return "先核对曲名，或重新听歌";
        if(!CanEncode())return "请选择翻唱、翻跳或唱跳";
        if(string.IsNullOrWhiteSpace(Cast))return "请填写表演者";
        if(!MatchLyrics)return "舞蹈片段，核对动作起止点即可";
        if(SourceLyrics)return "保留原画字幕，请预览首尾";
        if(!File.Exists(PreparedAss))return "请匹配歌词或导入自己的字幕";
        if(MissingLines.Count>0)return "有缺行，建议先检查对齐或补听";
        if(VocalReviewRequired)return "请在对齐检查中试听待确认的句子";
        return "请预览首尾，确认后再压制";
    }
    internal string Quality=>QualityText(Rows.Count,HasGrades?Rows.Count(x=>LineGrade(x.begin)==0):0,Math.Max(Unmatched,MissingLines.Count));
    internal async Task FillMissing(CancellationToken ct){
        if(!CanAdjust||Edition.Length==0||MissingLines.Count==0)throw new InvalidOperationException("请先匹配带时间的歌词，有缺行时可补听。");
        var next=AnalysisCopy(out var file);
        next.detailedReview=true;
        var original=Rows.ToArray();
        var first=string.Join("\n",original.Select(x=>ClockTag(next.Start*100+x.begin)+x.text+"\n"+ClockTag(next.Start*100+x.end)));
        Processing=true;
        try{
            await RecognitionGate.WaitAsync(ct).ConfigureAwait(false);
            try{
                next.Alignment=next.RetryMissing(file,Edition,first,ct,out int count);
                if(count<=original.Length)throw new InvalidOperationException("缺口附近没有找到可靠的新句，已保留原字幕。");
                next.BuildWords(file,ct,null,true);
                if(!original.All(old=>next.Rows.Contains(old)))throw new InvalidDataException("补听会改动已校准的句子，已保留原字幕。");
                next.FindMissing(Edition);
                if(next.MissingLines.Count>=MissingLines.Count)throw new InvalidDataException("没有减少缺行，已保留原字幕。");
                foreach(var pair in Singer)next.Singer[pair.Key]=pair.Value;
                string ass=next.ReviewLyrics(file,ct);
                if(string.IsNullOrWhiteSpace(ass))throw new InvalidDataException("未生成有效字幕。");
                var added=next.Rows.Where(x=>!original.Contains(x)).ToArray();
                next.SaveReview(file,Stem,ass,ct);
                Rows=next.Rows;Singer=next.Singer;CaptionLayer=null;
                foreach(var x in added)CheckTimes.Add(x.begin);
                TimingGrade=0;WordSweep=false;MissingLines.Clear();MissingLines.AddRange(next.MissingLines);Unmatched=MissingLines.Count;
                VocalReviewRequired=true;Recognition="补听新增 "+added.Length+" 行，请试听复核";
                Mark(Recognition,true);PersistCard();
            }finally{RecognitionGate.Release();}
        }finally{Processing=false;}
    }
    internal void PersistCard(){
        if(Stem==""||!File.Exists(Saved))return;
        var file=Stem+".review.json";var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
        File.WriteAllText(tmp,JsonConvert.SerializeObject(new {localLevelCandidate,TitleGrade,TimingGrade,ReviewedTrack,PerformanceVersion,WordSweep,Measurement,Previous,Edition,EditionCount,Start,End,Track,Artist,Provider,Kind,Note,Cast,CastIssue,SourceLyrics,Rows,Singer,Recognition,VoiceReport,HasGrades,MissingLines,ReviewTimes=Rows.Where(r=>LineGrade(r.begin)!=0).Select(r=>r.begin).ToArray()}));
        if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal void SkipCard(){if(Stem!="")File.WriteAllText(Stem+".ignored","");Ignored=true;}
    static void RestoreCards(string source,string dir){
        if(!Directory.Exists(dir))return;
        foreach(var file in Directory.EnumerateFiles(dir,"*.review.txt")){
            var stem=file.Substring(0,file.Length-11);
            if(File.Exists(stem+".submitted")||File.Exists(stem+".kiradance.submitted")||File.Exists(stem+".kiracaption.submitted")||Board.ContainsKey(stem)||File.Exists(stem+".ignored")||File.Exists(stem+".queued")||!File.Exists(stem+".mp4"))continue;
            try{
                var range=Path.GetFileName(stem).Split('-');
                if(range.Length!=2||!int.TryParse(range[0],out int a)||!int.TryParse(range[1],out int b))continue;
                var c=new SongCut{Start=a,End=b,Saved=stem+".mp4",PreparedAss=stem+".review.ass"};
                if(File.Exists(stem+".review.json")){
                    var data=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(stem+".review.json"));
                    c.localLevelCandidate=(bool?)data["localLevelCandidate"]??false;
                    c.Measurement=(string)data["Measurement"]??"";c.Previous=(string)data["Previous"]??"";
                    c.EditionCount=(int?)data["EditionCount"]??0;c.Edition=data["Edition"]?.ToObject<string[]>()??Array.Empty<string>();
                    c.Track=(string)data["Track"]??"";c.Kind=(string)data["Kind"]??"待确认";c.Cast=(string)data["Cast"]??"";
                    c.Artist=(string)data["Artist"]??"";c.Provider=(string)data["Provider"]??"";
                    c.SourceLyrics=(bool?)data["SourceLyrics"]==true;
                    c.Rows=data["Rows"]?.ToObject<List<(int,int,string)>>()??c.Rows;
                    c.Singer=data["Singer"]?.ToObject<Dictionary<int,string>>()??c.Singer;
                    c.Recognition=(string)data["Recognition"]??"";c.VoiceReport=(string)data["VoiceReport"]??"";
                    c.TitleGrade=(int?)data["TitleGrade"]??0;c.TimingGrade=(int?)data["TimingGrade"]??0;
                    c.ReviewedTrack=(string)data["ReviewedTrack"]??"";c.PerformanceVersion=(string)data["PerformanceVersion"]??"";
                    c.WordSweep=(bool?)data["WordSweep"]==true;
                    c.HasGrades=(bool?)data["HasGrades"]==true;
                    c.MissingLines.AddRange(data["MissingLines"]?.ToObject<string[]>()??Array.Empty<string>());
                    c.Unmatched=c.MissingLines.Count;
                    c.CheckTimes.UnionWith(data["ReviewTimes"]?.ToObject<int[]>()??Array.Empty<int>());
                    c.CastIssue=(string)data["CastIssue"]??"";
                }
                if(c.Register(source,stem)){c.Mark(File.ReadLines(file).Skip(1).FirstOrDefault()??"待复核",true);c.MakePoster(c.Saved,CancellationToken.None);}
            }catch(Exception e){Log.Warning(e,"读取复核记录失败 {File}",file);}
        }
    }
    static string lastNotice="";
    static Window popup;
    static void NotifyReviews(){
        if(scanning!=0||Application.Current==null)return;
        var pending=Board.Values.Where(c=>c.Pending).Select(c=>c.Stem).OrderBy(s=>s).ToList();
        string key=string.Join("|",pending);
        if(pending.Count==0||lastNotice==key)return;
        lastNotice=key;
        Application.Current.Dispatcher.InvokeAsync(()=>{
            popup?.Close();
            var b=new Button{Content="歌舞分析完成  ·  "+pending.Count+" 段待复核    查看 ›",Margin=new Thickness(4)};
            var area=SystemParameters.WorkArea;
            var win=new Window{Width=330,Height=75,Topmost=true,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Left=area.Right-348,Top=area.Bottom-95,Content=b};
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(22)};
            timer.Tick+=(s,e)=>win.Close();win.Closed+=(s,e)=>timer.Stop();
            b.Click+=(s,e)=>{win.Close();var page=new Pages.SongCutPanel();page.OnlyPending();
                new Window{Title="歌舞切片 · 待复核",Width=Math.Min(1100,area.Width),Height=Math.Min(800,area.Height),Content=page,WindowStartupLocation=WindowStartupLocation.CenterScreen}.Show();};
            popup=win;win.Show();timer.Start();
        });
    }
    internal static bool SavedEnabled=>RecordingModeSettings.AutoRecordEnabled && VideoCompressSettings.Current.AutoPerformances && VideoCompressSettings.Current.ScanSavedPerformances;
    internal static void ScanSaved(string root){
        if(!SavedEnabled||!Directory.Exists(root)||Interlocked.Exchange(ref scanning,1)!=0)return;
        _=Task.Run(async ()=>{
            int errors=0,done=0;
            try{
                var files=Directory.GetDirectories(root).Where(d=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d),@"^\d{5,10}-"))
                    .SelectMany(d=>Directory.GetDirectories(d)).Where(d=>Path.GetFileName(d)!="歌舞切片")
                    .SelectMany(d=>Directory.GetFiles(d)).Where(f=>Path.GetExtension(f).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||
                        (Path.GetExtension(f).Equals(".flv",StringComparison.OrdinalIgnoreCase)&&!File.Exists(Path.ChangeExtension(f,".mp4"))))
                    .Where(f=>System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f),@"-20\d{6}-\d{6}-") &&
                        !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f),"纯净版|弹幕版|防撞|切片|\\.kiracaption|\\.kiradance") &&
                        File.GetLastWriteTimeUtc(f)<DateTime.UtcNow.AddMinutes(-2))
                    .OrderBy(File.GetLastWriteTimeUtc).ToArray();
                foreach(var f in files){
                    if(!SavedEnabled)break;
                    try{
                        var dir=Path.Combine(Path.GetDirectoryName(f),"歌舞切片",Path.GetFileNameWithoutExtension(f));
                        RestoreCards(f,dir);
                        if(IsFollowing(f)||IsFollowing(Path.ChangeExtension(f,".flv")))continue;
                        var stamp=new FileInfo(f);
                        var marker=Path.Combine(dir,".analyzed");
                        var id=stamp.Length+"-"+stamp.LastWriteTimeUtc.Ticks;
                        if(File.Exists(marker)&&File.ReadAllText(marker)==id)continue;
                        using(File.Open(f,FileMode.Open,FileAccess.Read,FileShare.Read)){}
                        BatchState="本地录播分析 · "+Path.GetFileName(f);
                        await FinishRecording(f).ConfigureAwait(false);
                        if(SavedEnabled && !Board.Values.Any(c=>c.Source==f && c.Note.StartsWith("分析失败"))){
                            Directory.CreateDirectory(dir);File.WriteAllText(marker,id);done++;
                        }
                    }catch(Exception e){errors++;Log.Warning(e,"跳过无法分析的录播 {File}",f);}
                }
            }catch(Exception e){errors++;Log.Warning(e,"本地曲目分析异常");}
            finally{BatchState="本地分析 "+done+" 场 · 待复核 "+Board.Values.Count(c=>c.Pending)+" 段"+(errors>0?" · 读取失败 "+errors+" 场":"");
                Interlocked.Exchange(ref scanning,0);NotifyReviews();}
        });
    }
 }
}
