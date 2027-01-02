using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>单次压制任务的实时进度（来自 FFmpeg -progress 输出）。</summary>
    public sealed class CompressProgress
    {
        public long Frame { get; set; }
        public double Fps { get; set; }
        public string Bitrate { get; set; } = "";
        public double Speed { get; set; }
        public double OutTimeSec { get; set; }
        public double TotalDurationSec { get; set; }
        public long TotalSizeBytes { get; set; }
        public double Percent { get; set; }

        public CompressProgress Clone() => (CompressProgress)this.MemberwiseClone();
    }

    /// <summary>用 ShanaEncoder 的 FFmpeg 执行单个压制任务。</summary>
    public static class VideoCompressService
    {
        private static readonly ILogger logger = Log.ForContext(typeof(VideoCompressService));

        public static string FfmpegDir => Path.Combine(AppContext.BaseDirectory, "lib", "shana");
        public static string FfmpegPath => Path.Combine(FfmpegDir, "ShanaEncoder.sha");

        private static volatile Process? currentProcess;
        private static Process? parked;
        private static readonly object processLock=new object();
        // Own one suspend count, separate from the user's Pause and clip preemption.
        private static Process? repairHold;
        private static volatile bool repairing;
        internal static bool Repairing => repairing;
        // Own a separate suspend count. A user pause or a repair hold survives recognition.
        static int recognizers;
        static Process? recognitionHold;
        internal static bool Recognizing=>Volatile.Read(ref recognizers)>0;
        sealed class RecognitionLease:IDisposable{
            int released;
            public void Dispose(){
                if(Interlocked.Exchange(ref released,1)!=0)return;
                lock(processLock){
                    if(--recognizers!=0)return;
                    var p=recognitionHold;recognitionHold=null;
                    Monitor.PulseAll(processLock);
                    if(p==null||p!=currentProcess||p.HasExited)return;
                    try{
                        if(NtResumeProcess(p.Handle)!=0&&!p.HasExited){
                            logger.Warning("[压制] 自动恢复失败，保留已完成断点");
                            KillTree(p);
                        }
                    }catch(InvalidOperationException){}
                }
            }
        }
        static void HoldForRecognition(Process? p){
            if(p==null||p.HasExited||recognitionHold!=null)return;
            try{
                if(NtSuspendProcess(p.Handle)==0)recognitionHold=p;
                else if(!p.HasExited)LocalInference.Background(p,true);
            }catch(InvalidOperationException){}
        }
        internal static IDisposable Recognition(CancellationToken token){
            lock(processLock){
                token.ThrowIfCancellationRequested();
                if(recognizers==0)HoldForRecognition(currentProcess);
                recognizers++;
                return new RecognitionLease();
            }
        }

        internal static void RunRepair(Action work, CancellationToken token)
        {
            lock(processLock){
                token.ThrowIfCancellationRequested();
                if(repairing)throw new InvalidOperationException("已有录播正在导出");
                var p=currentProcess;
                if(p!=null && !p.HasExited){
                    if(NtSuspendProcess(p.Handle)==0)repairHold=p;
                    else if(!p.HasExited)throw new InvalidOperationException("压制任务暂时无法暂停，请稍后重试");
                }
                repairing=true;
            }
            try{token.ThrowIfCancellationRequested();work();}
            finally{
                lock(processLock){
                    var p=repairHold;
                    repairHold=null;
                    repairing=false;
                    Monitor.PulseAll(processLock);
                    if(p!=null && p==currentProcess && !p.HasExited && NtResumeProcess(p.Handle)!=0 && !p.HasExited)
                        throw new InvalidOperationException("压制未能自动恢复，请在压制页检查任务");
                }
            }
        }

        internal static bool ParkRecording()
        {
            lock(processLock){
                var p=currentProcess;
                if(repairing || Recognizing || parked!=null || p==null)return false;
                try{
                    if(p.HasExited || NtSuspendProcess(p.Handle)!=0)return false;
                    parked=p;currentProcess=null;return true;
                }catch{return false;}
            }
        }
        internal static void RestoreRecording()
        {
            lock(processLock){
                var p=parked;parked=null;
                if(p==null)return;
                currentProcess=p;
                if(Recognizing)HoldForRecognition(p);
                if(repairing){repairHold=p;return;}
                try{if(!p.HasExited && NtResumeProcess(p.Handle)!=0)KillTree(p);}
                catch{if(!p.HasExited)KillTree(p);}
            }
        }

        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        private static extern int NtSuspendProcess(IntPtr handle);

        [System.Runtime.InteropServices.DllImport("ntdll.dll")]
        private static extern int NtResumeProcess(IntPtr handle);

        public static bool IsRunning => currentProcess != null;

        /// <summary>暂停当前压制（挂起进程）。</summary>
        public static void PauseCurrent()
        {
            var p = currentProcess;
            if (p == null) return;
            try { NtSuspendProcess(p.Handle); } catch { }
        }

        /// <summary>恢复当前压制。</summary>
        public static void ResumeCurrent()
        {
            var p = currentProcess;
            if (p == null) return;
            try { NtResumeProcess(p.Handle); } catch { }
        }

        /// <summary>强制终止当前压制，并连同 ShanaEncoder 拉起的子进程一起结束。</summary>
        public static void KillCurrent()
        {
            Process? p,other;
            lock(processLock){p=currentProcess;other=parked;currentProcess=null;parked=null;repairHold=null;recognitionHold=null;}
            if (p != null) KillTree(p);
            if(other!=null)KillTree(other);
        }

        /// <summary>清理上次异常退出遗留的 ShanaEncoder 进程。</summary>
        public static void KillStaleProcesses()
        {
            var root = Path.GetFullPath(FfmpegDir).TrimEnd('\\') + "\\";
            foreach (var p in Process.GetProcessesByName("ShanaEncoder.sha"))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(path) &&
                        Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        KillTree(p);
                }
                catch { }
            }
        }

        private static void KillTree(Process p)
        {
            try
            {
                using var taskkill = Process.Start(new ProcessStartInfo("taskkill",
                    "/PID " + p.Id + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                taskkill?.WaitForExit(3000);
            }
            catch
            {
                try { p.Kill(); } catch { }
            }
        }

        /// <summary>应用退出时调用，避免 ShanaEncoder 留在后台。</summary>
        private static readonly CancellationTokenSource appClosing = new();
        internal static CancellationToken ClosingToken => appClosing.Token;
        public static void Shutdown()
        {
            try { appClosing.Cancel(); }
            finally { KillCurrent(); }
        }

        internal static Task<int> RunAsync(VideoCompressOptions opts, string input, string output, string? subtitle, CompressionCheckpoint checkpoint,
            Action<CompressProgress>? onProgress, CancellationToken ct = default)        {
            return Task.Run(() =>
            {
                if (!File.Exists(FfmpegPath))
                {
                    logger.Error("[压制] 找不到 FFmpeg: {Path}", FfmpegPath);
                    return -1;
                }

                // 先探测源文件尺寸：auto 模式要按横/竖屏选 4K 或 1080p 竖版
                var probe = MediaProbe.Probe(input);
                var srcW = probe?.Width ?? 0;
                var srcH = probe?.Height ?? 0;

                var options = opts.ForInput(probe,!string.IsNullOrWhiteSpace(subtitle) && !SongCut.IsLyricTask(subtitle));
                var args = options.BuildArguments(input, output, subtitle, srcW, srcH);
                if (probe == null || probe.DurationSec <= CompressionCheckpoint.Seconds)
                    return RunProcess(args, input, output, onProgress, ct);

                checkpoint.Open(input,output,subtitle,args,probe,ct);
                double start = checkpoint.Count * CompressionCheckpoint.Seconds;
                var total = probe.DurationSec;
                if (checkpoint.Count > 0)
                    logger.Information("[压制] 从已验证的断点 {Start} 秒继续 {Input}",start,input);
                if (!checkpoint.Finished)
                {
                    void Report(CompressProgress p)
                    {
                        p.OutTimeSec += start;
                        p.TotalSizeBytes = Math.Max(0,p.TotalSizeBytes) + checkpoint.Bytes;
                        p.TotalDurationSec = total;
                        p.Percent = Math.Min(99, 100 * p.OutTimeSec / total);
                        onProgress?.Invoke(p);
                    }
                    Report(new CompressProgress());
                    var encode = options.BuildArguments(input,checkpoint.Pattern,subtitle,srcW,srcH,checkpoint.Count);
                    int code = RunProcess(encode,input,output,Report,ct);
                    ct.ThrowIfCancellationRequested();
                    if (code != 0) return code;
                }
                checkpoint.PrepareJoin();
                onProgress?.Invoke(new CompressProgress { Percent=99, OutTimeSec=total, TotalDurationSec=total });
                var join = "-hide_banner -y -f concat -safe 1 -i \"" + checkpoint.ListPath +
                    "\" -map 0:v:0 -map 0:a:0? -c copy -map_metadata -1 -nostats -progress pipe:1 \"" + output + "\"";
                return RunProcess(join,input,output,null,ct);
            }, ct);
        }

        private static int RunProcess(string args, string input, string output, Action<CompressProgress>? onProgress, CancellationToken ct)
        {
                var psi = new ProcessStartInfo
                {
                    FileName = FfmpegPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = FfmpegDir,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };

                using var proc = new Process { StartInfo = psi };
                double totalSec = 0;
                var prog = new CompressProgress();
                var sampleClock=Stopwatch.StartNew();

                proc.OutputDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    var line = e.Data;
                    var eq = line.IndexOf('=');
                    if (eq <= 0) return;
                    var key = line.Substring(0, eq).Trim();
                    var val = line.Substring(eq + 1).Trim();

                    switch (key)
                    {
                        case "frame":
                            if (long.TryParse(val, out var frame)) prog.Frame = frame;
                            break;
                        case "fps":
                            if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)) prog.Fps = fps;
                            break;
                        case "bitrate":
                            if (!string.Equals(val, "N/A", StringComparison.OrdinalIgnoreCase))
                                prog.Bitrate = val.Replace("kbits/s", "Kbps");
                            break;
                        case "total_size":
                            if (long.TryParse(val, out var size)) prog.TotalSizeBytes = size;
                            break;
                        case "out_time":
                            if (TimeSpan.TryParse(val, out var ts)) prog.OutTimeSec = ts.TotalSeconds;
                            break;
                        case "speed":
                            if (double.TryParse(val.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sp)) prog.Speed = sp;
                            break;
                        case "progress":
                            prog.TotalDurationSec = totalSec;
                            prog.Percent = totalSec > 0 ? Math.Min(100.0, prog.OutTimeSec / totalSec * 100.0) : 0;
                            if(sampleClock.ElapsedMilliseconds>=3000 || val=="end"){
                                sampleClock.Restart();
                            }
                            onProgress?.Invoke(prog.Clone());
                            break;
                    }
                };

                proc.ErrorDataReceived += (s, e) =>
                {
                    if (e.Data == null) return;
                    var d = ParseDuration(e.Data);
                    if (d > 0) totalSec = d;
                    logger.Debug("[FFmpeg] {Line}", e.Data);
                };

                if(!WorkCapacity.Available(output,0))throw new IOException("磁盘余量不足，请释放空间后重试压制。");
                logger.Information("[压制] 开始 {Input} -> {Output}", input, output);

                lock(processLock){
                    while(repairing||Recognizing){
                        ct.ThrowIfCancellationRequested();
                        Monitor.Wait(processLock,150);
                    }
                    ct.ThrowIfCancellationRequested();
                    LocalInference.YieldIdleGpu();
                    proc.Start();
                    LocalInference.Background(proc,true);
                    currentProcess=proc;
                }
                try
                {
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    int spaceTick=0;
                    while (!proc.WaitForExit(500))
                    {
                        if(++spaceTick%20==0&&!WorkCapacity.Available(output,0)){
                            try{proc.Kill();proc.WaitForExit(3000);}catch(InvalidOperationException){}
                            throw new IOException("磁盘余量不足，已停止本次压制以保护录制，请释放空间后继续。");
                        }
                        if (ct.IsCancellationRequested)
                        {
                            try { proc.Kill(); } catch (InvalidOperationException) { }
                            proc.WaitForExit();
                            ct.ThrowIfCancellationRequested();
                        }
                    }
                }
                finally
                {
                    lock(processLock){
                        if(currentProcess==proc)currentProcess=null;
                        if(repairHold==proc)repairHold=null;
                        if(recognitionHold==proc)recognitionHold=null;
                        if(parked==proc)parked=null;
                    }
                }

                proc.WaitForExit();
                return proc.ExitCode;
        }

        private static double ParseDuration(string line)
        {
            try
            {
                var idx = line.IndexOf("Duration:", StringComparison.Ordinal);
                if (idx < 0) return 0;
                var rest = line.Substring(idx + "Duration:".Length).Trim();
                var comma = rest.IndexOf(',');
                var dur = comma >= 0 ? rest.Substring(0, comma).Trim() : rest;
                if (TimeSpan.TryParse(dur, out var ts)) return ts.TotalSeconds;
            }
            catch { }
            return 0;
        }
    }
}
