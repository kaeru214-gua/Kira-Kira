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
    internal void PersistCard(){
        if(Stem==""||!File.Exists(Saved))return;
        File.WriteAllText(Stem+".review.json",JsonConvert.SerializeObject(new {Start,End,Track,Artist,Provider,Kind,Note,Cast,CastIssue,SourceLyrics,Rows,Singer,Recognition,VoiceReport,HasGrades,MissingLines,ReviewTimes=Rows.Where(r=>LineGrade(r.begin)!=0).Select(r=>r.begin).ToArray()}));
    }
    internal void SkipCard(){if(Stem!="")File.WriteAllText(Stem+".ignored","");Ignored=true;}
    static void RestoreCards(string source,string dir){
        if(!Directory.Exists(dir))return;
        foreach(var file in Directory.EnumerateFiles(dir,"*.review.txt")){
            var stem=file.Substring(0,file.Length-11);
            if(Board.ContainsKey(stem)||File.Exists(stem+".ignored")||File.Exists(stem+".queued")||!File.Exists(stem+".mp4"))continue;
            try{
                var range=Path.GetFileName(stem).Split('-');
                if(range.Length!=2||!int.TryParse(range[0],out int a)||!int.TryParse(range[1],out int b))continue;
                var c=new SongCut{Start=a,End=b,Saved=stem+".mp4",PreparedAss=stem+".review.ass"};
                if(File.Exists(stem+".review.json")){
                    var data=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(stem+".review.json"));
                    c.Track=(string)data["Track"]??"";c.Kind=(string)data["Kind"]??"待确认";c.Cast=(string)data["Cast"]??"";
                    c.Artist=(string)data["Artist"]??"";c.Provider=(string)data["Provider"]??"";
                    c.SourceLyrics=(bool?)data["SourceLyrics"]==true;
                    c.Rows=data["Rows"]?.ToObject<List<(int,int,string)>>()??c.Rows;
                    c.Singer=data["Singer"]?.ToObject<Dictionary<int,string>>()??c.Singer;
                    c.Recognition=(string)data["Recognition"]??"";c.VoiceReport=(string)data["VoiceReport"]??"";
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
