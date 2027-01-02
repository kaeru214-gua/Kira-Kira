using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>统一压制会话（手动 + 自动），独立于页面运行，切换页面不中断。</summary>
    public sealed class CompressSession : INotifyPropertyChanged
    {
        public static CompressSession Instance { get; } = new CompressSession();

        private static readonly ILogger logger = Log.ForContext(typeof(CompressSession));

        private readonly object sync = new object();
        private readonly List<TaskCompletionSource<bool>> idleWaiters = new List<TaskCompletionSource<bool>>();

        private CancellationTokenSource? cts;
        private readonly Dictionary<CompressFileItem,CancellationTokenSource> encoders = new();
        private bool running;
        private bool paused;
        private DateTime pausedAt;
        private DateTime fileStarted;
        private CompressFileItem? activeItem;
        private string outputPath = "";
        public CompressFileItem? ActiveItem { get { lock (sync) return activeItem; } }
        public string OutputPath { get { lock (sync) return outputPath; } }
        public bool IsPaused { get { lock (sync) return paused; } }
        public double ElapsedSeconds { get { lock (sync) return activeItem == null ? 0 :
            Math.Max(0, ((paused ? pausedAt : DateTime.UtcNow) - fileStarted).TotalSeconds); } }
        private int total;
        private int done;
        private double currentPercent;
        private DateTime startedUtc;
        private CompressProgress progress = new CompressProgress();
        private string currentName = "";
        private long lastProgressNotifyTicks;

        /// <summary>待压制文件列表（跨页面保留）。</summary>
        public ObservableCollection<CompressFileItem> Items { get; } = new ObservableCollection<CompressFileItem>();

        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler<CompressProgress>? Tick;
        /// <summary>单个压制任务成功结束时触发（清理任务列表之前）。</summary>
        public event EventHandler<CompressTaskCompletedEventArgs>? TaskCompleted;

        public bool IsBusy { get { lock (sync) return running; } }
        public CompressProgress Progress { get { lock (sync) return progress; } }
        public string CurrentName { get { lock (sync) return currentName; } }

        public string CountText
        {
            get { lock (sync) return total == 0 ? "" : Math.Min(done + 1, total) + "/" + total; }
        }

        public double OverallPercent
        {
            get
            {
                lock (sync)
                {
                    if (total == 0) return 0;
                    return (done + currentPercent / 100.0) / total * 100.0;
                }
            }
        }

        public string RemainingText
        {
            get
            {
                lock (sync)
                {
                    if (!running) return "";
                    var elapsed = (paused ? pausedAt : DateTime.UtcNow) - startedUtc;
                    var pct = total == 0 ? 0 : (done + currentPercent / 100.0) / total * 100.0;
                    if (pct <= 0) return "剩余 --:--";
                    var totalSec = elapsed.TotalSeconds * 100.0 / pct;
                    return "剩余 " + Fmt(Math.Max(0, totalSec - elapsed.TotalSeconds));
                }
            }
        }

        public string TimeText
        {
            get
            {
                lock (sync)
                {
                    if (!running) return "";
                    var elapsed = (paused ? pausedAt : DateTime.UtcNow) - startedUtc;
                    var pct = total == 0 ? 0 : (done + currentPercent / 100.0) / total * 100.0;
                    var totalSec = pct > 0 ? elapsed.TotalSeconds * 100.0 / pct : 0;
                    return "已压制 " + Fmt(elapsed.TotalSeconds)
                         + " / 预计 " + (pct > 0 ? Fmt(totalSec) : "--:--");
                }
            }
        }

        // ================= 添加 =================

        /// <summary>手动添加视频（自动挂同名字幕）。</summary>
        public void Add(string path)
        {
            if (!File.Exists(path)) return;
            path = Path.GetFullPath(path);
            CompressResumeStore.Remember(path,null,false);
            CompressResumeStore.Remember(path,Path.ChangeExtension(path,".ass"),false);
            var prior = this.Items.FirstOrDefault(x => string.Equals(x.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (prior != null)
            {
                if (!IsBusy && prior.State == CompressionState.Failed) prior.State = CompressionState.Waiting;
                return;
            }

            var item = new CompressFileItem(path);
            foreach (var ext in new[] { ".ass", ".srt" })
            {
                var sub = Path.ChangeExtension(path, ext);
                if (File.Exists(sub))
                {
                    item.SubtitlePath = sub;
                    item.SubtitleText = ext.TrimStart('.').ToUpperInvariant();
                    break;
                }
            }
            this.AddItem(item);
        }

        /// <summary>自动压制：显式指定字幕（null = 纯净版）。</summary>
        public void AddForAutoCompress(string videoPath, string? subtitlePath,bool automatic=true)
        {
            var dispatcher=Application.Current?.Dispatcher;
            if(dispatcher!=null && !dispatcher.CheckAccess())
            {
                if(!dispatcher.HasShutdownStarted) dispatcher.Invoke(()=>AddForAutoCompress(videoPath,subtitlePath,automatic));
                return;
            }
            if (!File.Exists(videoPath) || (!string.IsNullOrWhiteSpace(subtitlePath) && !File.Exists(subtitlePath))) return;
            videoPath = Path.GetFullPath(videoPath);
            if (!string.IsNullOrWhiteSpace(subtitlePath)) subtitlePath = Path.GetFullPath(subtitlePath);
            var mp4 = Path.ChangeExtension(videoPath, ".mp4");
            if (videoPath.EndsWith(".flv", StringComparison.OrdinalIgnoreCase) && CompressRecoveryService.IsFullVideo(videoPath, mp4))
                videoPath = mp4;
            if (CompressResumeStore.IsCancelled(videoPath, subtitlePath)) return;
            var key = ItemKey(videoPath, subtitlePath);
            if (this.Items.Any(x => string.Equals(ItemKey(x.FilePath, x.SubtitlePath), key,
                                                StringComparison.OrdinalIgnoreCase)))
                return;
            var item = new CompressFileItem(videoPath){Automatic=automatic};
            if(SongCut.IsCaptioned(videoPath))item.SubtitleText="原画已有歌词";
            else if(SongCut.IsDance(videoPath))item.SubtitleText="翻跳 · 无歌词";
            if (!string.IsNullOrWhiteSpace(subtitlePath) && File.Exists(subtitlePath))
            {
                item.SubtitlePath = subtitlePath;
                item.SubtitleText = SongCut.IsLyricTask(subtitlePath) ? "歌词" : Path.GetExtension(subtitlePath).TrimStart('.').ToUpperInvariant();
            }
            this.AddItem(item);
            CompressResumeStore.Add(videoPath, subtitlePath);
        }

        private static string NormalizedBase(string path)
        {
            var dir = Path.GetDirectoryName(path) ?? "";
            return Path.Combine(dir, Path.GetFileNameWithoutExtension(path)).ToLowerInvariant();
        }

        private static string ItemKey(string path, string? subtitle)
            => Path.GetFullPath(path) + "|" + (string.IsNullOrWhiteSpace(subtitle) ? "clean" : SongCut.IsLyricTask(subtitle) ? "lyrics" : "danmaku");

        private void DeduplicateItems()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in this.Items.ToList())
            {
                var key = ItemKey(item.FilePath, item.SubtitlePath);
                if (seen.Add(key)) continue;
                this.Items.Remove(item);
            }
        }

        private volatile bool updateWaiting;
        internal bool WaitingForUpdate => updateWaiting;
        private bool resumeAfterUpdate;

        internal Task FinishCurrentForUpdate()
        {
            lock(sync){
                if(paused)throw new InvalidOperationException("请先继续或停止已暂停的压制任务");
                updateWaiting=true;
                resumeAfterUpdate=running;
                return WaitUntilIdleAsync();
            }
        }
        internal void ReleaseUpdate()
        {
            bool restart;
            lock(sync){
                restart=updateWaiting && resumeAfterUpdate && !running;
                updateWaiting=resumeAfterUpdate=false;
            }
            if(restart)Start(VideoCompressSettings.Current);
        }
        internal void SaveForUpdate(UpdateResume state)
        {
            lock(sync){
                state.Active=resumeAfterUpdate;
                foreach(var item in Items)
                    if(!item.Stopped && !item.Committed && item.State!=CompressionState.Failed && item.State!=CompressionState.Done)
                        state.Pending.Add(new UpdateResume.Entry {File=item.FilePath, Subtitle=item.SubtitlePath});
            }
        }
        private void RestoreUpdate(UpdateResume state)
        {
            if(state?.Pending==null)return;
            foreach(var entry in state.Pending){
                if(entry==null || !File.Exists(entry.File) || (!string.IsNullOrWhiteSpace(entry.Subtitle) && !File.Exists(entry.Subtitle)))continue;
                if(Items.Any(x=>string.Equals(ItemKey(x.FilePath,x.SubtitlePath),ItemKey(entry.File,entry.Subtitle),StringComparison.OrdinalIgnoreCase)))continue;
                try{
                    var item=new CompressFileItem(entry.File){SubtitlePath=entry.Subtitle};
                    if(!string.IsNullOrWhiteSpace(entry.Subtitle))item.SubtitleText=Path.GetExtension(entry.Subtitle).TrimStart('.').ToUpperInvariant();
                    AddItem(item);
                }catch(Exception ex){logger.Warning(ex,"[更新] 跳过无法读取的素材");}
            }
        }

        internal void RestorePending(UpdateResume? state = null)
        {
            if(state!=null){
                RestoreUpdate(state);
                // A manually staged queue was never started by the user.
                if(!state.Active && Items.Count>0)return;
            }
            var pending = CompressResumeStore.Load(forStartup: true);
            SongCut.RestoreJobs(this);
            if (pending.Count == 0 && this.Items.Count == 0) return;
            foreach (var (input, subtitle) in pending)
                this.AddForAutoCompress(input, subtitle);
            this.Start(VideoCompressSettings.Current);
        }

        /// <summary>扫描录制目录，把缺少压制产物的任务加入列表并继续。</summary>
        public void RestoreFromDisk(string workDirectory, Func<string,bool>? skip = null, ISet<string>? ready = null)
        {
            if (!VideoCompressSettings.Current.AutoCompressEnabled) return;
            var skipped = 0;
            var before = this.Items.Count;
            foreach (var (input, subtitle) in CompressRecoveryService.FindUnfinished(
                         workDirectory, TimeSpan.MaxValue, ready))
            {
                if (skip?.Invoke(input) == true) continue;
                if (CompressResumeStore.IsCancelled(input, subtitle)) { skipped++; continue; }
                this.AddForAutoCompress(input, subtitle);
            }
            if (skipped > 0) logger.Debug("[压制] 保留 {Count} 个已取消任务的停止状态", skipped);
            if (this.Items.Count > before)
            {
                logger.Information("[压制] 完整性检查加入 {Count} 个待压制任务", this.Items.Count - before);
                this.Start(VideoCompressSettings.Current);
            }
        }

        public void AttachSubtitle(string subtitlePath)
        {
            var ext = Path.GetExtension(subtitlePath).TrimStart('.').ToUpperInvariant();
            foreach (var it in this.Items)
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(it.FilePath),
                                  Path.GetFileNameWithoutExtension(subtitlePath),
                                  StringComparison.OrdinalIgnoreCase))
                {
                    it.SubtitlePath = subtitlePath;
                    it.SubtitleText = ext;
                    return;
                }
            }
        }

        public bool StopItem(CompressFileItem item)
        {
            lock (sync)
            {
                if (!running || !Items.Contains(item) || item.Stopped || item.Committed ||
                    item.State == CompressionState.Done || item.State == CompressionState.Failed) return false;
                item.Stopped = true;
                CompressResumeStore.Remember(item.FilePath,item.SubtitlePath,true);
                if (encoders.TryGetValue(item, out var worker)) worker.Cancel();
                total = Math.Max(done, total - 1);
                if (activeItem == item) currentPercent = 0;
                SetStatus(item, CompressionState.Stopped);
            }
            Notify();
            return true;
        }

        public void StopAll()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(StopAll);
                return;
            }
            lock (sync)
                foreach (var item in Items.ToArray()) StopItem(item);
        }

        public void CancelAll()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(CancelAll);
                return;
            }
            lock (sync)
                foreach (var item in Items.ToArray()) CancelItem(item);
        }

        public bool CancelItem(CompressFileItem item)
        {
            var dispatcher=Application.Current?.Dispatcher;
            if(dispatcher!=null && !dispatcher.CheckAccess())
                return dispatcher.Invoke(()=>CancelItem(item));
            lock(sync)
            {
                if(!Items.Contains(item) || item.Committed || item.State==CompressionState.Done)return false;
                CompressResumeStore.Remember(item.FilePath,item.SubtitlePath,true);
                if(encoders.TryGetValue(item,out var worker))worker.Cancel();
                Items.Remove(item);
                if(running && !item.Stopped){
                    if(item.State==CompressionState.Failed && done>0)done--;
                    total=Math.Max(done,total-1);
                    if(activeItem==item)currentPercent=0;
                }
            }
            Notify();
            return true;
        }
        public void RemoveIdle(CompressFileItem item)
        {
            if (IsBusy) return;
            if (item.Committed || item.State == CompressionState.Done) Items.Remove(item);
            else CancelItem(item);
        }

        public void RemoveAll()
        {
            if (!IsBusy)
                foreach (var item in Items.ToArray()) RemoveIdle(item);
        }

        // UI and worker use the same ordering. A late arrival cannot separate
        // the current recording from its second edition.
        internal static IEnumerable<CompressFileItem> Ordered(IEnumerable<CompressFileItem> items,string? current)
        {
            var regular=items.Where(x=>!SongCut.Performance(x.FilePath,x.SubtitlePath))
                .GroupBy(x=>x.FilePath,StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g=>string.Equals(g.Key,current,StringComparison.OrdinalIgnoreCase))
                .ThenBy(g=>g.Min(x=>x.RecordingTime))
                .ThenBy(g=>g.Key,StringComparer.OrdinalIgnoreCase)
                .SelectMany(g=>g.OrderBy(x=>!string.IsNullOrWhiteSpace(x.SubtitlePath)));
            return items.Where(x=>SongCut.Performance(x.FilePath,x.SubtitlePath)).Concat(regular);
        }

        private void SortQueue()
        {
            var ordered=Ordered(Items,running?activeItem?.FilePath:null).ToArray();
            for(int i=0;i<ordered.Length;i++)
                if(Items[i]!=ordered[i])Items.Move(Items.IndexOf(ordered[i]),i);
        }

        private void AddItem(CompressFileItem item)
        {
            void Insert(){
                lock(sync){
                    Items.Add(item);
                    if(running)total++;
                    SortQueue();
                }
            }
            var dispatcher=Application.Current?.Dispatcher;
            if(dispatcher!=null && !dispatcher.CheckAccess())dispatcher.Invoke(Insert);
            else Insert();
        }

        // ================= 启动 / 运行 =================

        /// <summary>
        /// 压制前做一次完整性检查：
        /// 源文件必须可读；有字幕时必须同时有纯净版/弹幕版任务；
        /// 已经存在且可读的产物直接视为完成，避免重复压制。
        /// </summary>
        private void EnsureTaskIntegrity(VideoCompressOptions options)
        {
            var ext = string.IsNullOrWhiteSpace(options.Container) ? "mp4" : options.Container;
            var items = this.Items.ToList();

            foreach (var item in items)
            {
                if (item.Stopped) continue;
                try
                {
                    if (!File.Exists(item.FilePath) ||
                        (MediaProbe.Probe(item.FilePath)?.DurationSec ?? 0) <= 0.5)
                    {
                        this.SetStatus(item, CompressionState.Failed, true);
                        logger.Warning("[压制] 源文件缺失或不可读，跳过 {Input}", item.FilePath);
                    }
                }
                catch (Exception ex)
                {
                    this.SetStatus(item, CompressionState.Failed, true);
                    logger.Warning(ex, "[压制] 检查源文件失败 {Input}", item.FilePath);
                }
            }

            // 同一源文件补齐纯净版/弹幕版任务；这属于自动压制行为，
            // 用户关闭自动压制后，手动开始压制不能偷偷补任务。
            if (options.AutoCompressEnabled)
            {
                var groups = items
                    .Where(x => File.Exists(x.FilePath))
                    .GroupBy(x => Path.GetFullPath(x.FilePath), StringComparer.OrdinalIgnoreCase);
                foreach (var group in groups)
                {
                    if(group.Any(x=>SongCut.Performance(x.FilePath,x.SubtitlePath))) continue;
                    var source = group.First().FilePath;
                    var ass = Path.ChangeExtension(source, ".ass");
                    var hasClean = group.Any(x => string.IsNullOrWhiteSpace(x.SubtitlePath));
                    var hasDanmaku = group.Any(x => !string.IsNullOrWhiteSpace(x.SubtitlePath));
                    if (!hasClean)
                        this.AddForAutoCompress(source, null);
                    if (File.Exists(ass) && !hasDanmaku)
                        this.AddForAutoCompress(source, ass);
                }
            }

            var collisions = this.Items.GroupBy(x => NormalizedBase(x.FilePath), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(x => x.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
            foreach (var group in collisions)
                foreach (var file in group) file.Disambiguate = true;

            // 输出已经完整时不要再压一遍；无效的半成品保留给 ffmpeg 覆盖重压。
            foreach (var item in this.Items.ToList())
            {
                if (item.Stopped || item.State == CompressionState.Done || item.State == CompressionState.Failed) continue;
                var dir = Path.GetDirectoryName(item.FilePath) ?? "";
                var baseName = item.OutputStem;
                var suffix = SongCut.IsCaptioned(item.FilePath) ? "【原字幕版】" : SongCut.IsDance(item.FilePath) ? "【翻跳版】" : SongCut.IsLyricTask(item.SubtitlePath) ? "【歌词版】" : string.IsNullOrWhiteSpace(item.SubtitlePath) ? "【纯净版】" : "【弹幕版】";
                var output = Path.Combine(dir, baseName + suffix + "." + ext);
                try
                {
                    if (CompressRecoveryService.IsFullVideo(item.FilePath, output) && (!SongCut.IsLyricTask(item.SubtitlePath) || File.GetLastWriteTimeUtc(output)>=File.GetLastWriteTimeUtc(item.SubtitlePath)))
                    {
                        this.SetStatus(item, CompressionState.Done, true);
                        SongCut.Encoded(item.FilePath,item.SubtitlePath,output);
                        CompressResumeStore.Remove(item.FilePath, item.SubtitlePath);
                    }
                }
                catch { }
            }
        }

        /// <summary>确保循环运行；已在运行时，新加入的项会被自动拾取。</summary>
        internal bool Deferred=>Items.Any(i=>i.Automatic&&!i.Stopped&&i.State==CompressionState.Scheduled);
        internal void ResumeScheduled(){
            if(!IsBusy&&Deferred&&!ProcessingHours.Waiting){
                foreach(var item in Items.Where(x=>x.State==CompressionState.Scheduled))SetStatus(item,CompressionState.Waiting,true);
                Start(VideoCompressSettings.Current);
            }
        }
        public void Start(VideoCompressOptions options, bool restartStopped = false)
        {
            var dispatcher=Application.Current?.Dispatcher;
            if(dispatcher!=null && !dispatcher.CheckAccess())
            {
                if(!dispatcher.HasShutdownStarted) dispatcher.Invoke(()=>Start(options, restartStopped));
                return;
            }
            lock(sync){if(updateWaiting){resumeAfterUpdate=true;return;}}
            if (IsBusy) return;
            if(restartStopped)foreach(var item in Items)item.Automatic=false;
            if (restartStopped)
                foreach (var stopped in Items.Where(x => x.Stopped).ToArray())
                {
                    CompressResumeStore.Remember(stopped.FilePath,stopped.SubtitlePath,false);
                    stopped.Stopped = false;
                    SetStatus(stopped, CompressionState.Waiting, true);
                }
            foreach (var failed in Items.Where(x => x.State == CompressionState.Failed).ToArray())
                SetStatus(failed, CompressionState.Waiting, true);
            this.EnsureTaskIntegrity(options);
            lock (sync)
            {
                if (running) return;
                DeduplicateItems();
                SortQueue();
                if (this.Items.All(x => x.Stopped || x.State == CompressionState.Done || x.State == CompressionState.Failed)) return;

                if (restartStopped)
                    CompressResumeStore.RecordManualBatch(Items.Where(x=>!x.Stopped && x.State!=CompressionState.Done && x.State!=CompressionState.Failed));
                running = true;
                paused = false;
                progress = new CompressProgress();
                total = this.Items.Count(x => !x.Stopped);
                done = this.Items.Count(x => x.State == CompressionState.Done || x.State == CompressionState.Failed);
                currentPercent = 0;
                startedUtc = DateTime.UtcNow;
                cts = new CancellationTokenSource();
                var token = cts.Token;
                _ = Task.Run(() => this.LoopAsync(options, token));
            }
            Notify();
        }

        private void FinishLoopLocked()
        {
            running=false;
            paused=false;
            activeItem=null;
            cts?.Dispose();
            cts=null;
            CompleteIdleWaiters();
        }

        private async Task LoopAsync(VideoCompressOptions options, CancellationToken ct)
        {
            var released=false;
            try
            {
                // 本轮已拾取的项。SetStatus 是异步派发的，刚完成项的 StatusText 尚未更新，
                // 缺少此集合时循环会立刻把同一项再拾取一次（重复压制、进度超 100%、结束延迟）。
                var processed = new HashSet<CompressFileItem>();

                while (!ct.IsCancellationRequested)
                {
                    CompressFileItem? item;
                    lock (sync)
                    {
                        if(updateWaiting)break;
                        bool defer=ProcessingHours.Waiting;
                        if(defer)foreach(var queued in Items.Where(x=>x.Automatic&&!x.Stopped&&x.State==CompressionState.Waiting&&!processed.Contains(x)))
                            SetStatus(queued,CompressionState.Scheduled);
                        item = Ordered(this.Items,activeItem?.FilePath).FirstOrDefault(x => (!defer||!x.Automatic) && !x.Stopped && !processed.Contains(x)
                                                              && x.State != CompressionState.Done
                                                              && x.State != CompressionState.Failed);
                        if (item == null)
                        {
                            // No producer can enqueue between observing an empty queue and releasing this worker.
                            FinishLoopLocked();
                            released=true;
                            break;
                        }
                    }
                    await EncodeOne(item).ConfigureAwait(false);
                }

                async Task EncodeOne(CompressFileItem item)
                {
                    using var worker=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    lock(sync)
                    {
                        if(item.Stopped || !Items.Contains(item) || processed.Contains(item))return;
                        encoders.Add(item,worker);
                    }
                    try { await EncodeBody(item,worker.Token).ConfigureAwait(false); }
                    finally { lock(sync)encoders.Remove(item); }
                }

                async Task EncodeBody(CompressFileItem item,CancellationToken token)
                {
                    lock(sync)
                    {
                        if(token.IsCancellationRequested)return;

                        currentPercent = 0;
                        currentName = item.Name;
                        activeItem = item;
                        fileStarted = DateTime.UtcNow;
                        paused = false;
                        progress = new CompressProgress();
                        outputPath = "";
                    }
                    processed.Add(item);

                    this.SetStatus(item, CompressionState.Running);

                    var dir = Path.GetDirectoryName(item.FilePath) ?? "";
                    var baseName = item.OutputStem;
                    var suffix = SongCut.IsCaptioned(item.FilePath) ? "【原字幕版】" : SongCut.IsDance(item.FilePath) ? "【翻跳版】" : SongCut.IsLyricTask(item.SubtitlePath) ? "【歌词版】" : string.IsNullOrEmpty(item.SubtitlePath) ? "【纯净版】" : "【弹幕版】";
                    var ext = string.IsNullOrWhiteSpace(options.Container) ? "mp4" : options.Container;
                    var output = Path.Combine(dir, baseName + suffix + "." + ext);

                    lock (sync) outputPath = output;
                    Notify();
                    var partial = output + ".partial." + ext;
                    bool existingPartial=File.Exists(partial);
                    int code;
                    try
                    {
                        if(SongCut.IsLyricTask(item.SubtitlePath) && (!File.Exists(item.SubtitlePath) ||
                            !File.ReadLines(item.SubtitlePath!).Any(x=>x.StartsWith("Dialogue:"))))
                            throw new InvalidDataException("歌词文件缺失或无有效字幕");
                        var songCard=SongCut.Performance(item.FilePath,item.SubtitlePath)?SongCut.CardFor(item.FilePath):null;
                        var checkpoint = new CompressionCheckpoint();
                        var encoding = VideoCompressService.RunAsync(
                            options, item.FilePath, partial, item.SubtitlePath, checkpoint,
                            p =>
                            {
                                lock (sync) { if(activeItem!=item)return; progress = p; currentPercent = p.Percent; }
                                songCard?.ShowTransfer("正在导出 · 压制中",Math.Min(99,p.Percent));
                                this.NotifyProgress();
                                this.Tick?.Invoke(this, p);
                            }, token);
                        if(!SongCut.Performance(item.FilePath,item.SubtitlePath)){
                            while(!encoding.IsCompleted && !token.IsCancellationRequested){
                                if(await Task.WhenAny(encoding,Task.Delay(500)).ConfigureAwait(false)==encoding)break;
                                CompressFileItem? NextClip()=>updateWaiting?null:Items.FirstOrDefault(x=>(!x.Automatic||!ProcessingHours.Waiting)&&!x.Stopped && !processed.Contains(x)
                                    && x.State!=CompressionState.Done && x.State!=CompressionState.Failed && SongCut.Performance(x.FilePath,x.SubtitlePath));
                                CompressFileItem? clip;
                                lock(sync){
                                    clip=NextClip();
                                    if(clip==null || paused || token.IsCancellationRequested || !VideoCompressService.ParkRecording())continue;
                                }
                                var saved=(progress,currentPercent,fileStarted);
                                var parkedAt=DateTime.UtcNow;
                                try{
                                    SetStatus(item,CompressionState.Yielding);
                                    while(clip!=null && !token.IsCancellationRequested){
                                        await EncodeOne(clip).ConfigureAwait(false);
                                        lock(sync)clip=NextClip();
                                    }
                                }finally{
                                    lock(sync){
                                        activeItem=item;currentName=item.Name;outputPath=output;
                                        progress=saved.progress;currentPercent=saved.currentPercent;
                                        fileStarted=saved.fileStarted+(DateTime.UtcNow-parkedAt);
                                        paused=false;
                                        VideoCompressService.RestoreRecording();
                                    }
                                    if(!token.IsCancellationRequested)SetStatus(item,CompressionState.Running);Notify();
                                }
                            }
                        }
                        code=await encoding.ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if(code==0 && !CompressRecoveryService.IsFullVideo(item.FilePath,partial))
                            throw new InvalidDataException("压制结果时长与源视频不符或无视频轨");
                        // Cancellation and the final rename must never both win.
                        lock(sync){
                            token.ThrowIfCancellationRequested();
                            if(code==0){
                                if(File.Exists(output))
                                    File.Replace(partial,output,output+".incomplete-"+Guid.NewGuid().ToString("N"));
                                else File.Move(partial,output);
                                item.Committed=true;
                            }
                        }
                        if (code == 0) checkpoint.Committed();
                    }
                    catch (Exception) when (token.IsCancellationRequested)
                    {
                        if(ct.IsCancellationRequested && Items.Contains(item)){
                            this.SetStatus(item,CompressionState.Waiting);
                            ct.ThrowIfCancellationRequested();
                        }
                        if(!existingPartial){
                            try { File.Delete(partial); }
                            catch(Exception ex){logger.Warning(ex,"[压制] 无法清理已取消任务的临时文件 {Path}",partial);}
                        }
                        logger.Information("[压制] 已单独取消 {Output}",output);
                        return;
                    }
                    catch (Exception ex)
                    {
                        code = -1;
                        logger.Warning(ex, "[压制] 单项任务出错 {Input}", item.FilePath);
                    }

                    lock (sync) {
                        if(item.Stopped || !Items.Contains(item))return;
                        done++;currentPercent=0;
                    }
                    this.SetStatus(item, code == 0 ? CompressionState.Done : CompressionState.Failed);
                    if (code == 0) CompressResumeStore.Remove(item.FilePath, item.SubtitlePath);
                    logger.Information("[压制] {Result} {Output} 退出码 {ExitCode}", code == 0 ? "完成" : "失败", output, code);
                    this.Notify();

                    if (code == 0)
                    {
                        try { SongCut.Encoded(item.FilePath,item.SubtitlePath,output); }
                        catch(Exception ex){logger.Warning(ex,"歌舞投稿准备失败 {Input}",item.FilePath);}
                        try { this.TaskCompleted?.Invoke(this,new CompressTaskCompletedEventArgs(item.FilePath,item.SubtitlePath,output)); }
                        catch(Exception ex){logger.Warning(ex,"压制完成通知异常 {Input}",item.FilePath);}

                        // 完成的任务不再占着列表；短暂停留让用户看到“完成”，
                        // 然后从全局压制栏/工具箱面板移除。
                        _ = Task.Run(async () =>
                        {
                            await Task.Delay(1800).ConfigureAwait(false);
                            this.RemoveCompletedItem(item);
                        });
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { logger.Warning(ex, "[压制] 会话出错"); }
            finally
            {
                if(!released) lock(sync) FinishLoopLocked();
                this.Notify();
            }
        }

        private void RemoveCompletedItem(CompressFileItem item)
        {
            var app = Application.Current;
            void Remove()
            {
                lock (sync)
                {
                    if (!this.Items.Remove(item)) return;
                    // Completed rows leave the display, but still count in this batch.
                }
                this.Notify();
            }

            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(new Action(Remove));
            else
                Remove();
        }

        public void SetPaused(bool paused)
        {
            lock (sync)
            {
                if (updateWaiting || !running || this.paused == paused || !VideoCompressService.IsRunning) return;
                if (paused)
                {
                    VideoCompressService.PauseCurrent();
                    pausedAt = DateTime.UtcNow;
                }
                else
                {
                    VideoCompressService.ResumeCurrent();
                    var delay = DateTime.UtcNow - pausedAt;
                    startedUtc += delay;
                    fileStarted += delay;
                }
                this.paused = paused;
            }
            Notify();
        }

        public void Stop()
        {
            lock (sync) {resumeAfterUpdate=false;cts?.Cancel();}
            try { VideoCompressService.KillCurrent(); } catch { }
        }

        // ================= 等待 / 通知 =================

        public Task WaitUntilIdleAsync()
        {
            lock (sync)
            {
                if (!running) return Task.CompletedTask;
                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                idleWaiters.Add(tcs);
                return tcs.Task;
            }
        }

        private void CompleteIdleWaiters()
        {
            TaskCompletionSource<bool>[] waiters;
            lock (sync) { waiters = idleWaiters.ToArray(); idleWaiters.Clear(); }
            foreach (var w in waiters) w.TrySetResult(true);
        }

        private void SetStatus(CompressFileItem item, CompressionState status, bool synchronous = false)
        {
            if(SongCut.Performance(item.FilePath,item.SubtitlePath) && SongCut.CardFor(item.FilePath) is SongCut card){
                if(status==CompressionState.Running && !item.Stopped)card.ShowTransfer("正在导出 · 压制中",0);
                else {
                    card.ShowTransfer();
                    if(status==CompressionState.Failed || item.Stopped)card.Mark(item.Stopped?"已停止压制":"压制失败");
                }
            }
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                var update = new Action(() => item.State = item.Stopped ? CompressionState.Stopped : status);
                if (synchronous) app.Dispatcher.Invoke(update);
                else app.Dispatcher.BeginInvoke(update);
            }
            else
                item.State = item.Stopped ? CompressionState.Stopped : status;
        }

        private void NotifyProgress()
        {
            // FFmpeg 的进度行可能非常密集。长时间压制时如果每行都往 UI 线程投递，
            // Dispatcher 队列会越积越多，最后进度栏和压制页看起来像卡死。
            var now = DateTime.UtcNow.Ticks;
            if (now - Interlocked.Read(ref this.lastProgressNotifyTicks) < TimeSpan.TicksPerMillisecond * 200)
                return;
            Interlocked.Exchange(ref this.lastProgressNotifyTicks, now);
            this.Notify();
        }

        private void Notify()
        {
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(new Action(Notify));
                return;
            }
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(OverallPercent));
            OnPropertyChanged(nameof(TimeText));
            OnPropertyChanged(nameof(RemainingText));
            OnPropertyChanged(nameof(CurrentName));
            OnPropertyChanged(nameof(Progress));
        }

        private static string Fmt(double sec)
        {
            if (sec <= 0) return "--:--";
            var t = TimeSpan.FromSeconds(sec);
            return t.TotalHours >= 1
                ? string.Format("{0:0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                : string.Format("{0:00}:{1:00}", t.Minutes, t.Seconds);
        }

        private void OnPropertyChanged(string n) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public sealed class CompressTaskCompletedEventArgs : EventArgs
    {
        public string OutputFile { get; }
        public CompressTaskCompletedEventArgs(string inputPath, string? subtitlePath,string outputFile="")
        {
            OutputFile=outputFile;
            this.InputPath = inputPath;
            this.SubtitlePath = subtitlePath;
        }

        public string InputPath { get; }
        public string? SubtitlePath { get; }
    }
}
