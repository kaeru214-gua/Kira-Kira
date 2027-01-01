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
        bool done;
        Action? retry;
        Action? stop;
        static readonly List<TaskBoard> waiting=new();
        static TaskBoard? running;
        TaskCompletionSource<bool>? permit;
        internal void OnStop(Action? action){lock(jobs)stop=action;}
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
            var row=new Row(job.Kind,job.Name,n>=0?"排队第 "+(n+1)+" 位":job.status,job.percent,!job.done){BV=job.Published,Retry=job.retry,Stop=job.stop,FilePath=job.done?job.Output:null};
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
        internal void Report(double p){lock(jobs)if(!done && !double.IsNaN(p))percent=Math.Max(0,Math.Min(100,p));}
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
            if(compression.IsBusy)list.Add(new Row("压制",compression.CurrentName,
                (compression.IsPaused?"已暂停":VideoCompressService.Recognizing?"暂停 · 识别优先":"整批")+"   "+compression.CountText,compression.OverallPercent,true));
            var failed=compression.Items.Count(x=>x.StatusText=="失败");
            if(failed>0)list.Add(new Row("压制",failed+" 项失败",compression.IsBusy?"等待队列空闲":"保留已完成和手动停止的任务",null,false){
                Retry=compression.IsBusy?null:(Action)(()=>compression.Start(VideoCompressSettings.Current))});
            int count=BiliUploadQueue.Instance.PendingCount;
            if(count>0)list.Add(new Row("上传",count+" 项等待中","按队列顺序处理",null,false));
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
            public Visibility CanView=>BV==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanOpen=>FilePath==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanRetry=>Retry==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanPromote=>First==null?Visibility.Collapsed:Visibility.Visible;
            internal string? PostPath;
            public Visibility CanResume=>PostPath==null?Visibility.Collapsed:Visibility.Visible;
            public Visibility CanStop=>Stop==null?Visibility.Collapsed:Visibility.Visible;
            public string Advice=>ClipDelivery.Advice(Status);
            public Visibility HasAdvice=>Advice.Length==0?Visibility.Collapsed:Visibility.Visible;
            internal Action? Retry,First,Stop;
            internal Row(string kind,string title,string message,double? amount,bool running)
            {
                Category=kind;Title=title;Status=message+(amount.HasValue && running?$"    {amount:0.0}%":"");
                Percent=amount??0;Pending=!amount.HasValue;
                Meter=running?Visibility.Visible:Visibility.Collapsed;
            }
        }
    }
}
