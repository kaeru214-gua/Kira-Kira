using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>自动上传队列：串行执行，任务逐个处理，跳过/失败自动下一个。</summary>
    public sealed class BiliUploadQueue : INotifyPropertyChanged
    {
        public static BiliUploadQueue Instance { get; } = new BiliUploadQueue();

        private static readonly ILogger logger = Log.ForContext(typeof(BiliUploadQueue));

        private readonly List<(DateTimeOffset? start,bool manual,Func<Task> run,string label)> jobs = new();

        internal sealed class Slot
        {
            internal Func<Task> Job=null!;
            internal string Label="";
            public override string ToString()=>Label;
        }
        internal Slot[] WaitingList(){
            lock(jobs)return jobs.ConvertAll(x=>new Slot{Job=x.run,Label=x.label}).ToArray();
        }
        internal bool Reorder(Slot selected,Slot target){
            lock(jobs){
                int from=jobs.FindIndex(x=>x.run==selected.Job),to=jobs.FindIndex(x=>x.run==target.Job);
                if(from<0||to<0||from==to)return false;
                var job=jobs[from];jobs.RemoveAt(from);jobs.Insert(to,job);
                ordered.Clear();
                foreach(var item in jobs)ordered.Add(item.run);
                return true;
            }
        }
        readonly HashSet<Func<Task>> ordered=new();
        private bool Take(out Func<Task> job)
        {
            lock(jobs)
            {
                if(BiliUploadService.TransfersPaused||jobs.Count==0){job=null!;return false;}
                if(ProcessingHours.Waiting){
                    int manual=jobs.FindIndex(x=>x.manual);
                    if(manual<0){job=null!;return false;}
                    job=jobs[manual].run;ordered.Remove(job);jobs.RemoveAt(manual);return true;
                }
                // Keep non-recording jobs in their original slots.
                int next=0;
                if(!ordered.Contains(jobs[0].run)&&jobs[0].start.HasValue)
                    for(int i=1;i<jobs.Count;i++)
                        if(jobs[i].start<jobs[next].start)next=i;
                job=jobs[next].run;ordered.Remove(job);
                if(next>0) {
                    for(int i=next-1;i>=0;i--)
                        if(jobs[i].start.HasValue){jobs[next]=jobs[i];next=i;}
                }
                jobs.RemoveAt(0);
                return true;
            }
        }
        private readonly ConcurrentDictionary<string, byte> activeKeys =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        private int running;

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>是否有任务正在执行。</summary>
        public bool IsRunning => Volatile.Read(ref running) != 0;

        /// <summary>排队中（不含正在执行的）任务数。</summary>
        public int PendingCount { get { lock(jobs)return jobs.Count; } }

        /// <summary>加入一个任务；若队列空闲会立即开始。</summary>
        public void Enqueue(Func<Task> job) => this.Enqueue(null, job);

        /// <summary>
        /// 按文件路径去重入队。同一个录播的自动上传/本地扫描不会同时排两次。
        /// </summary>
        public void Enqueue(string? key, Func<Task> job) => Enqueue(key,null,job);

        internal void Enqueue(string? key, DateTimeOffset? start, Func<Task> job, bool manual=false)
        {
            if (!string.IsNullOrWhiteSpace(key) && !this.activeKeys.TryAdd(key!, 0))
            {
                logger.Debug("[上传] 任务已在队列中，忽略重复入队 {Key}", key);
                return;
            }

            string label;
            try{label=System.IO.Path.GetFileName(key??"")??"";}catch(ArgumentException){label="";}
            if(label.Length==0)label="待上传任务";
            lock(jobs) jobs.Add((start,manual,async () =>
            {
                try
                {
                    await job().ConfigureAwait(false);
                }
                finally
                {
                    if (!string.IsNullOrWhiteSpace(key))
                        this.activeKeys.TryRemove(key!, out _);
                }
            },label));
            logger.Information("[上传] 队列加入任务，待处理 {Count}", PendingCount);
            Notify();
            Wake();
        }

        internal void Wake(){
            lock(jobs)if(BiliUploadService.TransfersPaused||jobs.Count==0||IsRunning||ProcessingHours.Waiting&&!jobs.Exists(x=>x.manual))return;
            _=ProcessAsync();
        }

        private async Task ProcessAsync()
        {
            // 只允许一个 worker
            if (Interlocked.CompareExchange(ref running, 1, 0) != 0) return;

            try
            {
                while (Take(out var job))
                {
                    try
                    {
                        logger.Information("[上传] 开始队列任务，剩余 {Count}", PendingCount);
                        await job().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // 单个任务异常不能拖垮队列
                        logger.Warning(ex, "[上传] 队列任务异常");
                    }
                    Notify();
                }
            }
            finally
            {
                running = 0;
                Notify();
                // 竞态兜底：处理期间又有人入队
                Wake();
            }
        }

        private void Notify()
        {
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(Notify));
                return;
            }
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(PendingCount));
        }

        private void OnPropertyChanged(string n) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}
