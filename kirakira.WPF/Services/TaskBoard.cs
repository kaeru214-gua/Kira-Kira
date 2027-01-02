using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using kirakira.Core;

#nullable enable
namespace kirakira.WPF.Services
{
    // Only the current session is kept. Never serialize upload delegates or login data.
    internal sealed class TaskBoard
    {
        internal static string LatestUpdate="";
        static readonly List<TaskBoard> jobs=new List<TaskBoard>();
        internal readonly string Kind,Name;
        readonly string key;
        string status="准备中";
        double? percent;
        double sampleStart;
        readonly System.Diagnostics.Stopwatch measured=new System.Diagnostics.Stopwatch();
        TimeSpan lastProgress;
        internal static string Estimate(double delta,double remaining,double seconds){
            if(!(delta>=2&&remaining>0&&seconds>=5))return "";
            double left=remaining*seconds/delta;
            if(!(left>=1&&left<86400))return "";
            return left<60?$" · 约 {Math.Ceiling(left)} 秒":$" · 约 {Math.Ceiling(left/60)} 分钟";
        }
        string TimeLeft(){
            if(done||!percent.HasValue||!measured.IsRunning||(measured.Elapsed-lastProgress).TotalSeconds>15||
               (Kind=="上传"&&BiliUploadService.TransfersPaused))return "";
            return Estimate(percent.Value-sampleStart,100-percent.Value,lastProgress.TotalSeconds);
        }
        bool done;
        Action? retry;
        Action? stop;
        static readonly List<TaskBoard> waiting=new();
        static TaskBoard? running;
        TaskCompletionSource<bool>? permit;
        internal void OnStop(Action? action){lock(jobs)stop=action;}
        internal void CancelRender(System.Threading.CancellationTokenSource cancel){
            lock(jobs){
                if(done||stop==null)return;
                stop=null;
                if(waiting.Remove(this))permit?.TrySetCanceled();
            }
            cancel.Cancel();
        }
        internal async Task EnterCancelableRender(System.Threading.CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            var task=EnterRender();
            using(ct.Register(()=>{
                lock(jobs)if(waiting.Remove(this))permit?.TrySetCanceled();
            }))await task.ConfigureAwait(false);
        }
        internal Task EnterRender(){
            lock(jobs){
                if(running==null){running=this;return Task.CompletedTask;}
                permit=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                waiting.Add(this);
                return permit.Task;
            }
        }
        void Promote(){
            lock(jobs)if(waiting.Remove(this))waiting.Insert(0,this);
        }
        internal void LeaveRender(){
            lock(jobs){
                if(running!=this)return;
                running=waiting.FirstOrDefault();
                if(running!=null){
                    waiting.RemoveAt(0);
                    running.permit!.TrySetResult(true);
                    running.permit=null;
                }
            }
        }
        internal string? Output,Published;
        internal void Posted(string code){
            lock(jobs){
                if(System.Text.RegularExpressions.Regex.IsMatch(code??"",@"\ABV[A-Za-z0-9]{10}\z"))Published=code;
                End("已提交，等待复核 · "+code);
            }
        }
        static Row DescribeJob(TaskBoard job){
            int n=waiting.IndexOf(job);
            var row=new Row(job.Kind,job.Name,n>=0?"排队第 "+(n+1)+" 位":job.status+job.TimeLeft(),job.percent,!job.done){BV=job.Published,Retry=job.retry,Stop=job.stop,FilePath=job.done?job.Output:null};
            if(n>0)row.First=job.Promote;
            return row;
        }

        internal TaskBoard(string kind,string title,string id)
        {
            Kind=kind; Name=title; key=kind+"|"+id;
            lock(jobs)
            {
                jobs.RemoveAll(j=>j.done && string.Equals(j.key,key,StringComparison.OrdinalIgnoreCase));
                jobs.Insert(0,this);
                foreach(var old in jobs.Where(j=>j.done).Skip(19).ToList())jobs.Remove(old);
            }
        }
        internal static bool Busy {get{lock(jobs)return jobs.Any(j=>!j.done);}}
        internal void Report(string s){lock(jobs)if(!done)status=s;}
        internal void Report(double p){
            lock(jobs){
                if(done||double.IsNaN(p))return;
                p=Math.Max(0,Math.Min(100,p));
                if(!percent.HasValue||p<percent.Value||(measured.Elapsed-lastProgress).TotalSeconds>15){
                    measured.Restart();sampleStart=p;
                }
                if(p!=percent)lastProgress=measured.Elapsed;
                percent=p;
            }
        }
        internal void End(string message,Action? next=null)
        {
            lock(jobs)
            {
                done=true;stop=null;status=message;retry=next;
                if(message.StartsWith("完成"))percent=100;
            }
        }

        internal static Row[] Snapshot(IRecorder? rec)
        {
            var list=new List<Row>();
            if(rec!=null){
                if(Maintenance.LastExit.Length>0)list.Add(new Row("诊断","上次运行",Maintenance.LastExit,null,false));
                if(Maintenance.Recovery.Length>0)list.Add(new Row("恢复","最近一次检查",Maintenance.Recovery,null,false));
                if(Maintenance.ScanFile is string input)list.Add(new Row("识别",System.IO.Path.GetFileName(input),"扫描未结束，可在歌舞切片重新打开，复用已有缓存。",null,false));
            }
            if(LatestUpdate.Length>0)list.Add(new Row("更新",LatestUpdate,"可到设置查看更新内容",null,false));
            if(rec!=null&&rec.Rooms.Any(r=>r.Recording)){
                try{
                    var dir=RecordingModeSettings.RecordingDirectory;
                    double rate=rec.Rooms.Where(r=>r.Recording&&r.Stats.SessionDuration.TotalSeconds>5)
                        .Sum(r=>r.Stats.TotalInputBytes/r.Stats.SessionDuration.TotalSeconds);
                    if(!string.IsNullOrEmpty(dir)&&rate>0){
                        var drive=new System.IO.DriveInfo(System.IO.Path.GetPathRoot(dir));
                        if(drive.DriveType==System.IO.DriveType.Fixed){
                            double free=drive.AvailableFreeSpace,hours=free/rate/3600;
                            list.Add(new Row("空间",hours<2?"录制空间偏低":"录制磁盘",$"剩余 {free/1073741824:0.0} GB · 按当前录制速度约 {hours:0.0} 小时，未计压制文件",null,true));
                        }
                    }
                }catch(Exception){ }
            }
            if(rec!=null)
                foreach(var room in rec.Rooms.Where(x=>x.Recording || (x.Streaming && x.RoomConfig.AutoRecord && !x.SuppressAutoRecord && RecordingModeSettings.AutoRecordEnabled)))
                {
                    var time=room.Stats.SessionDuration;
                    var label=room.Recording?$"录制中   {(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}  ·  {room.Stats.TotalInputBytes/1048576d:0.0} MB":"已开播 · 未录制";
                    var row=new Row("录制",room.Name+"  "+room.Title,label,null,room.Recording);
                    if(!room.Recording)row.Retry=()=>{
                        if(rec.Rooms.Contains(room)&&room.Streaming&&!room.Recording && !room.SuppressAutoRecord &&
                            room.RoomConfig.AutoRecord && RecordingModeSettings.AutoRecordEnabled)room.StartRecord();
                    };
                    list.Add(row);
                }
            var compression=CompressSession.Instance;
            if(ProcessingHours.Waiting&&(compression.Deferred||BiliUploadQueue.Instance.PendingCount>0))
                list.Add(new Row("时段","自动处理已排队",$"{ProcessingHours.Current.Start:00}:00 开始 · 可在维护与恢复中调整",null,false));
            if(compression.IsBusy)list.Add(new Row("压制",compression.CurrentName,
                (compression.IsPaused?"已暂停":VideoCompressService.Recognizing?"暂停 · 识别优先":"整批")+"   "+compression.CountText,compression.OverallPercent,true){
                    Stop=compression.Stop, PauseLabel=compression.IsPaused?"继续":"暂停",
                    Toggle=VideoCompressService.IsRunning&&!VideoCompressService.Recognizing&&!compression.WaitingForUpdate
                        ?(Action)(()=>compression.SetPaused(!compression.IsPaused)):null});
            var failed=compression.Items.Count(x=>x.State==CompressionState.Failed);
            if(failed>0)list.Add(new Row("压制",failed+" 项失败",compression.IsBusy?"等待队列空闲":"保留已完成和手动停止的任务",null,false){
                Retry=compression.IsBusy?null:(Action)(()=>compression.Start(VideoCompressSettings.Current))});
            int count=BiliUploadQueue.Instance.PendingCount;
            if(count>0)list.Add(new Row("上传",count+" 项等待中",BiliUploadService.TransfersPaused?"已暂停，点击继续全部上传":"按队列顺序处理",null,false));
            lock(jobs)
                foreach(var job in jobs.OrderBy(j=>j.done?int.MaxValue:waiting.IndexOf(j)))
                    list.Add(DescribeJob(job));
            return list.ToArray();
        }

        internal sealed class Row
        {
            public string Category {get;}
            public string Title {get;}
            public string Status {get;}
            public bool Pending {get;}
            public double Percent {get;}
            public Visibility Meter {get;}
            internal string? FilePath,BV;
            public Visibility CanNavigate=>Category=="恢复"||Category=="诊断"||Category=="识别"||Category=="压制"||Category=="上传"&&(!Pending||Status.Contains("失败")||Status.Contains("核实"))?Visibility.Visible:Visibility.Collapsed;
            public Visibility CanView=>BV==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanOpen=>FilePath==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanRetry=>Retry==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanPromote=>First==null?Visibility.Collapsed:Visibility.Visible;
            internal string? PostPath;
            public Visibility CanResume=>PostPath==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanStop=>Stop==null?Visibility.Collapsed:Visibility.Visible;
            internal int Group=>Meter==Visibility.Visible?1:
                Retry!=null||PostPath!=null||Status.Contains("失败")||Status.Contains("异常")||
                Status.Contains("待核")||Status.Contains("待复")||Status.Contains("排队")||Status.Contains("等待")||
                Category=="恢复"||Category=="诊断"||Category=="时段"||Status.Contains("未录制")?2:
                Status.StartsWith("完成")||Status.StartsWith("已完成")||Status.StartsWith("投稿成功")?3:0;
            public string Advice=>ClipDelivery.Advice(Status);
            public Visibility HasAdvice=>Advice.Length==0?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanPause=>Toggle==null?Visibility.Collapsed:Visibility.Visible;
            public string PauseLabel {get;internal set;}="暂停";
            public string StopLabel=>Category=="压制"?"停止整批":Category=="导出"?"取消导出":Category=="识别"?"取消识别":"取消定时";
            internal Action? Retry,First,Stop,Toggle;
            // Refresh command targets even when the displayed values are unchanged.
            internal bool Reuse(Row next){
                if(Category!=next.Category||Title!=next.Title||Status!=next.Status||Percent!=next.Percent||
                   Pending!=next.Pending||Meter!=next.Meter||BV!=next.BV||FilePath!=next.FilePath||
                   PostPath!=next.PostPath||CanPause!=next.CanPause||PauseLabel!=next.PauseLabel||
                   CanPromote!=next.CanPromote||CanRetry!=next.CanRetry||CanStop!=next.CanStop)return false;
                Retry=next.Retry;First=next.First;Stop=next.Stop;Toggle=next.Toggle;
                return true;
            }
            internal Row(string kind,string title,string message,double? amount,bool running)
            {
                Category=kind;Title=title;Status=message+(amount.HasValue && running?$"    {amount:0.0}%":"");
                Percent=amount??0;Pending=!amount.HasValue;
                Meter=running?Visibility.Visible:Visibility.Collapsed;
            }
        }
    }
}
