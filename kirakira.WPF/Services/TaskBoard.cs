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
        static readonly List<TaskBoard> jobs=new List<TaskBoard>();
        internal readonly string Kind,Name;
        readonly string key;
        string status="准备中";
        double? percent;
        bool done;
        Action? retry;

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
                done=true; status=message;retry=next;
                if(message.StartsWith("完成"))percent=100;
            }
        }

        internal static Row[] Snapshot(IRecorder? rec)
        {
            var list=new List<Row>();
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
                (compression.IsPaused?"已暂停":"整批")+"   "+compression.CountText,compression.OverallPercent,true));
            var failed=compression.Items.Count(x=>x.StatusText=="失败");
            if(failed>0)list.Add(new Row("压制",failed+" 项失败",compression.IsBusy?"等待队列空闲":"保留已完成和手动停止的任务",null,false){
                Retry=compression.IsBusy?null:(Action)(()=>compression.Start(VideoCompressSettings.Current))});
            int count=BiliUploadQueue.Instance.PendingCount;
            if(count>0)list.Add(new Row("上传",count+" 项等待中","按队列顺序处理",null,false));
            lock(jobs)
                foreach(var job in jobs.OrderBy(j=>j.done))
                    list.Add(new Row(job.Kind,job.Name,job.status,job.percent,!job.done){Retry=job.retry});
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
            public Visibility CanRetry=>Retry==null?Visibility.Collapsed:Visibility.Visible;
            internal Action? Retry;
            internal Row(string kind,string title,string message,double? amount,bool running)
            {
                Category=kind;Title=title;Status=message+(amount.HasValue && running?$"    {amount:0.0}%":"");
                Percent=amount??0;Pending=!amount.HasValue;
                Meter=running?Visibility.Visible:Visibility.Collapsed;
            }
        }
    }
}
