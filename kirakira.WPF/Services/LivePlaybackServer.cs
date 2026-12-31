using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using kirakira.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>
    /// 只绑定 127.0.0.1 的极简播放服务：
    /// - 本地播放器静态页；
    /// - /stream 代理 FLV（带 Referer，避免 CDN 403）；
    /// - /api/send 发送弹幕（SESSDATA + bili_jct）。
    /// 用 TcpListener 而不是 HttpListener，避免非管理员下的 URLACL 问题。
    /// </summary>
    internal sealed class LivePlaybackServer : IDisposable
    {
        private static readonly ILogger logger = Log.ForContext<LivePlaybackServer>();
        private static readonly HttpClient streamHttp;
        private static readonly string WebRoot;
        private static readonly string DvrRoot =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), kirakiraVersion.ProfileName, "Dvr");

        private readonly LiveStreamProvider provider;
        private readonly DanmakuSender sender;
        private readonly CancellationTokenSource cts = new();
        private TcpListener? listener;
        private Task? acceptTask;
        private readonly object sendLock = new();
        private readonly object dvrLock = new();
        private readonly object wheelLock = new();
        private CancellationTokenSource? wheelCts;
        private Task? wheelTask;
        private bool wheelRunning;
        private int wheelRoomId;
        private string wheelMessage = "";
        private int wheelSent;
        private int wheelTotal;
        private string wheelReason = "";
        private Process? dvrProcess;
        private int dvrRoomId;
        private DateTime dvrStartedAt;
        private int clipBusy;
        private readonly object coverLock = new();
        private readonly Dictionary<string, byte[]> coverCache = new(StringComparer.OrdinalIgnoreCase);
        private DateTime lastSendAt = DateTime.MinValue;

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.0.0 Safari/537.36 Edg/132.0.0.0";

        static LivePlaybackServer()
        {
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            streamHttp = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            streamHttp.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            streamHttp.DefaultRequestHeaders.Accept.ParseAdd("*/*");

            WebRoot = Path.Combine(AppContext.BaseDirectory, "Assets", "LivePlayer");
        }

        public LivePlaybackServer(LiveStreamProvider provider, DanmakuSender sender)
        {
            this.provider = provider;
            this.sender = sender;
        }

        public int Port { get; private set; }
        public int CurrentRoomId { get; set; }
        public int CurrentQn { get; set; }
        public string CurrentTitle { get; set; } = "";
        public string MonitorBackgroundPath { get; set; } = "";
        public IReadOnlyList<MonitorRoomInfo> MonitorRooms { get; set; } = Array.Empty<MonitorRoomInfo>();
        public IRecorder? Recorder { get; set; }

        public string BaseUrl => $"http://127.0.0.1:{this.Port}";

        public void Start()
        {
            if (this.listener != null) return;
            // 固定端口，保证 WebView 的 localStorage（音量/弹幕设置）跨页面重建仍然有效。
            try
            {
                this.listener = new TcpListener(IPAddress.Loopback, 38642);
                this.listener.Start();
            }
            catch
            {
                this.listener = new TcpListener(IPAddress.Loopback, 0);
                this.listener.Start();
            }
            this.Port = ((IPEndPoint)this.listener.LocalEndpoint).Port;
            this.acceptTask = Task.Run(this.AcceptLoopAsync);
            logger.Information("[直播播放] 本机服务已启动 {Url}", this.BaseUrl);
        }

        public void Stop()
        {
            try { this.cts.Cancel(); } catch { }
            try { this.listener?.Stop(); } catch { }
            this.listener = null;
            this.acceptTask = null;
        }

        public void Dispose()
        {
            this.StopWheel();
            this.StopDvr();
            this.Stop();
            this.cts.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!this.cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await this.listener!.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                catch (Exception ex)
                {
                    logger.Debug(ex, "[直播播放] accept 失败");
                    continue;
                }

                _ = Task.Run(() => this.HandleClientAsync(client));
            }
        }

        private async Task HandleClientAsync(TcpClient client)
        {
            using (client)
            using (var stream = client.GetStream())
            {
                try
                {
                    var request = await ReadRequestAsync(stream).ConfigureAwait(false);
                    if (request == null) return;

                    var path = request.Path;
                    if (path.Equals("/api/info", StringComparison.OrdinalIgnoreCase))
                    {
                        IReadOnlyList<LiveQuality> qualities = Array.Empty<LiveQuality>();
                        try
                        {
                            qualities = await this.provider.GetQualitiesAsync(this.CurrentRoomId, this.cts.Token)
                                .ConfigureAwait(false);
                        }
                        catch { }

                        await WriteJsonAsync(stream, 200, new
                        {
                            room = this.CurrentRoomId,
                            title = this.CurrentTitle,
                            qn = this.CurrentQn,
                            qualities = qualities.Select(q => new { qn = q.Qn, desc = q.Desc }).ToArray(),
                            logged = this.sender.IsReady,
                            canSend = this.sender.IsReady,
                        }).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/monitor/rooms", StringComparison.OrdinalIgnoreCase))
                    {
                        var rooms = this.MonitorRooms ?? Array.Empty<MonitorRoomInfo>();
                        await WriteJsonAsync(stream, 200, new
                        {
                            rooms = rooms.Select(r => new
                            {
                                room = r.RoomId,
                                name = r.Name,
                                cover = r.CoverUrl,
                                live = r.Live,
                            }).ToArray(),
                        }).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/monitor-bg", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.ServeMonitorBackgroundAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/cover", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.ProxyCoverAsync(stream, request.Query).ConfigureAwait(false);
                        return;
                    }

                    if (path.StartsWith("/dvr/", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.ServeDvrFileAsync(stream, path).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/dvr/status", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleDvrStatusAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/emoticons", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleEmoticonsAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/wheel/status", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleWheelStatusAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/wheel/start", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleWheelStartAsync(stream, request).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/wheel/stop", StringComparison.OrdinalIgnoreCase))
                    {
                        this.StopWheel();
                        await WriteJsonAsync(stream, 200, new { ok = true }).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/clip/status", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleClipStatusAsync(stream).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/clip", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleClipAsync(stream, request).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/api/send", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.HandleSendAsync(stream, request).ConfigureAwait(false);
                        return;
                    }

                    if (path.Equals("/stream", StringComparison.OrdinalIgnoreCase))
                    {
                        await this.ProxyStreamAsync(stream, request.Query).ConfigureAwait(false);
                        return;
                    }

                    await this.ServeStaticAsync(stream, path).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.Debug(ex, "[直播播放] 请求处理失败");
                }
            }
        }

        internal long DvrGeneration {
            get {
                lock(dvrLock) {
                    try {
                        return dvrRoomId==CurrentRoomId && dvrProcess!=null && !dvrProcess.HasExited
                            ? dvrStartedAt.Ticks : 0;
                    }catch(InvalidOperationException){return 0;}
                }
            }
        }
        public async Task StartDvrAsync(int roomId)
        {
            try
            {
                var room = this.Recorder?.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == roomId);
                if (room == null || !room.Streaming) return;

                var url = await room.GetLiveStreamUrlAsync().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(url)) return;

                lock (this.dvrLock)
                {
                    if (this.cts.IsCancellationRequested) return;
                    if (this.dvrRoomId == roomId && DvrGeneration!=0)
                        return;
                    this.StopDvrLocked();
                    var dir = Path.Combine(DvrRoot, roomId.ToString(CultureInfo.InvariantCulture));
                    Directory.CreateDirectory(dir);
                    foreach (var old in Directory.EnumerateFiles(dir))
                        if ((Path.GetFileName(old).StartsWith("seg-", StringComparison.Ordinal) && Path.GetExtension(old) == ".ts") || Path.GetFileName(old) == "index.m3u8")
                            File.Delete(old);

                    var ffmpeg = VideoCompressService.FfmpegPath;
                    if (!File.Exists(ffmpeg)) ffmpeg = "ffmpeg";
                    var args = "-hide_banner -loglevel warning " +
                               "-user_agent \"Mozilla/5.0\" " +
                               $"-referer \"https://live.bilibili.com/{roomId}\" " +
                               $"-i \"{url}\" -c copy -f hls -hls_time 2 -hls_list_size 0 " +
                               "-hls_playlist_type event " +
                               $"-hls_segment_filename \"{Path.Combine(dir, "seg-%06d.ts")}\" " +
                               $"\"{Path.Combine(dir, "index.m3u8")}\"";
                    var psi = new ProcessStartInfo
                    {
                        FileName = ffmpeg,
                        Arguments = args,
                        WorkingDirectory = dir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = true,
                    };
                    var process = new Process { StartInfo = psi };
                    process.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data != null) logger.Debug("[DVR-FFmpeg] {Line}", e.Data);
                    };
                    process.Start();
                    this.dvrProcess = process;
                    this.dvrRoomId = roomId;
                    this.dvrStartedAt = DateTime.Now;
                    process.BeginErrorReadLine();
                    // 不读取 stdout 会阻塞 FFmpeg；这里持续清空。
                    _ = process.StandardOutput.ReadToEndAsync();
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[DVR] 启动失败 {RoomId}", roomId);
            }
        }

        public void StopDvr()
        {
            lock (this.dvrLock) this.StopDvrLocked();
        }

        private void StopDvrLocked()
        {
            try
            {
                if (this.dvrProcess != null && !this.dvrProcess.HasExited)
                    this.dvrProcess.Kill();
            }
            catch { }
            try { this.dvrProcess?.Dispose(); } catch { }
            this.dvrProcess = null;
            this.dvrRoomId = 0;
        }

        private static double ParseHlsDuration(string playlist)
        {
            try
            {
                var duration = 0d;
                foreach (var line in File.ReadLines(playlist))
                {
                    if (!line.StartsWith("#EXTINF:", StringComparison.Ordinal)) continue;
                    var text = line.Substring("#EXTINF:".Length).Trim().TrimEnd(',');
                    if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
                        duration += sec;
                }
                return duration;
            }
            catch { return 0; }
        }

        private async Task HandleDvrStatusAsync(NetworkStream stream)
        {
            try
            {
                var dir = this.dvrRoomId > 0
                    ? Path.Combine(DvrRoot, this.dvrRoomId.ToString(CultureInfo.InvariantCulture))
                    : "";
                var playlist = string.IsNullOrWhiteSpace(dir) ? "" : Path.Combine(dir, "index.m3u8");
                var ready = !string.IsNullOrWhiteSpace(playlist) && File.Exists(playlist);
                var duration = 0d;
                if (ready)
                {
                    try
                    {
                        foreach (var line in File.ReadLines(playlist))
                        {
                            if (!line.StartsWith("#EXTINF:", StringComparison.Ordinal)) continue;
                            var text = line.Substring("#EXTINF:".Length).Trim().TrimEnd(',');
                            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var sec))
                                duration += sec;
                        }
                    }
                    catch { }
                }
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    ready,
                    duration,
                    room = this.dvrRoomId,
                    url = ready ? $"/dvr/{this.dvrRoomId}/index.m3u8" : "",
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = ex.Message }).ConfigureAwait(false);
            }
        }

        private async Task ServeDvrFileAsync(NetworkStream stream, string path)
        {
            var parts = path.TrimStart('/').Split('/');
            if (parts.Length != 3 || !parts[0].Equals("dvr", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(parts[1], out var roomId) || roomId != this.dvrRoomId)
            {
                await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                return;
            }
            var name = parts[2];
            if (name.Contains("..") || name.Contains("/") || name.Contains("\\"))
            {
                await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                return;
            }
            var file = Path.Combine(DvrRoot, roomId.ToString(CultureInfo.InvariantCulture), name);
            if (!File.Exists(file))
            {
                await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                return;
            }
            var bytes = File.ReadAllBytes(file);
            var mime = name.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                ? "application/vnd.apple.mpegurl"
                : name.EndsWith(".ts", StringComparison.OrdinalIgnoreCase)
                    ? "video/mp2t"
                    : name.EndsWith(".m4s", StringComparison.OrdinalIgnoreCase)
                        ? "video/iso.segment"
                        : "application/octet-stream";
            var head = "HTTP/1.1 200 OK\r\n" +
                       $"Content-Type: {mime}\r\n" +
                       $"Content-Length: {bytes.Length}\r\n" +
                       "Cache-Control: no-store\r\n" +
                       "Access-Control-Allow-Origin: *\r\n" +
                       "Connection: close\r\n\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private IRoom? FindCurrentRoom()
        {
            try
            {
                return this.Recorder?.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == this.CurrentRoomId);
            }
            catch { return null; }
        }

        private async Task HandleClipStatusAsync(NetworkStream stream)
        {
            try
            {
                var room = this.FindCurrentRoom();
                var file = room?.CurrentRecordFilePath;
                if (room == null || string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                {
                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = true,
                        recording = false,
                        duration = 0d,
                        message = "当前没有正在录制的文件",
                    }).ConfigureAwait(false);
                    return;
                }

                var duration = MediaProbe.Probe(file)?.DurationSec ?? 0;
                // 正在写入的 FLV 元数据里可能还没有总时长，用文件创建到现在的
                // 时间作为回退，时间轴至少可以按当前录制长度工作。
                var elapsed = Math.Max(0, (DateTime.Now - File.GetCreationTime(file)).TotalSeconds);
                if (elapsed > duration) duration = elapsed;
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    recording = duration > 0,
                    duration,
                    file = Path.GetFileName(file),
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(stream, 200, new
                {
                    ok = false,
                    recording = false,
                    message = ex.Message,
                }).ConfigureAwait(false);
            }
        }

        // The completed HLS playlist trails the live edge. Its write time is the last
        // segment boundary, not the moment the user clicked the checkbox.
        internal DateTime EditorOrigin(string snapshot, double duration)
        {
            lock(dvrLock)
            {
                var last = File.Exists(snapshot) ? File.ReadLines(snapshot).LastOrDefault(l=>l.StartsWith("seg-",StringComparison.Ordinal)) : null;
                if(last!=null && Path.GetFileName(last)==last)
                {
                    var path=Path.Combine(Path.GetDirectoryName(snapshot)!,last);
                    if(File.Exists(path))return File.GetLastWriteTimeUtc(path).AddSeconds(-duration);
                }
                return dvrStartedAt.ToUniversalTime();
            }
        }

        internal (string Path, double Duration, bool Dvr) EditorSource()
        {
            var activeRoom = FindCurrentRoom();
            var input = activeRoom?.CurrentRecordFilePath;
            if (!string.IsNullOrEmpty(input) && File.Exists(input))
            {
                var duration = activeRoom?.Stats?.FileMaxTimestamp.TotalSeconds ?? 0;
                if (duration < 1) duration = MediaProbe.Probe(input!)?.DurationSec ?? 0;
                if (duration < 1) duration = (DateTime.UtcNow - File.GetCreationTimeUtc(input!)).TotalSeconds;
                if (duration > 1) return (input!, duration, false);
            }
            lock (dvrLock)
            {
                var dir = Path.Combine(DvrRoot, dvrRoomId.ToString(CultureInfo.InvariantCulture));
                var list = Path.Combine(dir, "index.m3u8");
                if (dvrRoomId != CurrentRoomId || !File.Exists(list)) throw new InvalidOperationException("回放缓存尚未就绪，请稍后更新范围");
                var snapshot = Path.Combine(dir, "editor-" + Guid.NewGuid().ToString("N") + ".m3u8");
                var data = File.ReadAllText(list).TrimEnd();
                if (!data.EndsWith("#EXT-X-ENDLIST", StringComparison.Ordinal)) data += "\n#EXT-X-ENDLIST";
                File.WriteAllText(snapshot, data + "\n", new UTF8Encoding(false));
                return (snapshot,ParseHlsDuration(snapshot),true);
            }
        }

        private readonly object clipLock=new();
        private string? cancelledExport;
        private string? activeExport;
        private CancellationTokenSource? clipCancellation;
        internal volatile int ClipPercent;
        internal void CancelClip(string? job)
        {
            if (string.IsNullOrEmpty(job)) return;
            lock (clipLock)
            {
                cancelledExport=job;
                if (activeExport==job)
                    try { clipCancellation?.Cancel(); } catch(ObjectDisposedException) { }
            }
        }
        private async Task HandleClipAsync(NetworkStream stream, HttpRequest request)
        {
            if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(stream, 405, new { ok = false, message = "Method Not Allowed" }).ConfigureAwait(false);
                return;
            }
            if (Interlocked.Exchange(ref this.clipBusy, 1) != 0)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "已有切片任务正在执行" }).ConfigureAwait(false);
                return;
            }

            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(cts.Token);

            ClipPercent=0;
            var exportToken=cancellation.Token;
            string? temporaryClip=null;
            string? snapshot = null;
            try
            {
                var room = this.FindCurrentRoom();
                var recordFile = room?.CurrentRecordFilePath;
                double start = 0, end = 0;
                var source = "";
                string? expectedFile = null;
                var title = "";
                var cover = "";
                try
                {
                    var jo = JObject.Parse(Encoding.UTF8.GetString(request.Body));
                    start = jo.Value<double?>("start") ?? 0;
                    end = jo.Value<double?>("end") ?? 0;
                    source = jo.Value<string>("source") ?? "";
                    expectedFile = jo.Value<string>("expectedFile");
                    lock(clipLock)
                    {
                        activeExport=jo.Value<string>("job");
                        clipCancellation=cancellation;
                        if (activeExport!=null && activeExport==cancelledExport) cancellation.Cancel();
                    }
                    title = jo.Value<string>("title") ?? "";
                    cover = jo.Value<string>("cover") ?? "";
                }
                catch { }

                exportToken.ThrowIfCancellationRequested();
                var useDvr = string.Equals(source, "dvr", StringComparison.OrdinalIgnoreCase);
                var dvrPlaylist = this.dvrRoomId > 0
                    ? Path.Combine(DvrRoot, this.dvrRoomId.ToString(CultureInfo.InvariantCulture), "index.m3u8")
                    : "";
                var file = useDvr ? dvrPlaylist : recordFile ?? "";
                if (!useDvr && expectedFile != null && !string.Equals(file, expectedFile, StringComparison.OrdinalIgnoreCase))
                {
                    await WriteJsonAsync(stream,200,new { ok=false,message="录制文件已切换，请更新范围后重选片段" }).ConfigureAwait(false);
                    return;
                }
                if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                {
                    await WriteJsonAsync(stream, 200, new { ok = false, message = "当前没有可切片的流" }).ConfigureAwait(false);
                    return;
                }

                var duration = useDvr
                    ? ParseHlsDuration(file)
                    : MediaProbe.Probe(file)?.DurationSec ?? 0;
                if (!useDvr)
                {
                    var elapsed = Math.Max(0, (DateTime.Now - File.GetCreationTime(file)).TotalSeconds);
                    if (elapsed > duration) duration = elapsed;
                }
                start = Math.Max(0, Math.Min(start, duration));
                end = Math.Max(start, Math.Min(end, duration));
                if (duration <= 0 || end - start < 0.5)
                {
                    await WriteJsonAsync(stream, 200, new { ok = false, message = "选择的时间范围无效" }).ConfigureAwait(false);
                    return;
                }

                var dir = expectedFile == null && !string.IsNullOrWhiteSpace(recordFile) && File.Exists(recordFile)
                    ? Path.GetDirectoryName(recordFile) ?? ""
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), kirakiraVersion.ProfileName, "Clips");
                Directory.CreateDirectory(dir);
                var baseName = !string.IsNullOrWhiteSpace(recordFile)
                    ? Path.GetFileNameWithoutExtension(recordFile)
                    : "dvr-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                foreach (var c in Path.GetInvalidFileNameChars()) title = title.Replace(c, '_');
                title = title.Trim().Trim('.');
                if (title.Length > 0) baseName = title.Substring(0, Math.Min(80, title.Length));
                var output = Path.Combine(dir,
                    baseName + "-clip-" + TimeSpan.FromSeconds(start).ToString(@"hhmmss") + "-" +
                    TimeSpan.FromSeconds(end).ToString(@"hhmmss") + ".mp4");
                var index = 1;
                var stem = Path.GetFileNameWithoutExtension(output);
                while (File.Exists(output))
                    output = Path.Combine(dir, stem + "-" + (index++) + ".mp4");

                var ffmpeg = VideoCompressService.FfmpegPath;
                if (!File.Exists(ffmpeg)) ffmpeg = "ffmpeg";
                var seek = start.ToString(CultureInfo.InvariantCulture);
                var length = (end - start).ToString(CultureInfo.InvariantCulture);
                // Freeze the event playlist so seeking uses the beginning of the cache.
                if (useDvr)
                {
                    snapshot = Path.Combine(Path.GetDirectoryName(file)!, Guid.NewGuid().ToString("N") + ".m3u8");
                    var playlist = File.ReadAllText(file).TrimEnd();
                    if (!playlist.EndsWith("#EXT-X-ENDLIST", StringComparison.Ordinal))
                        playlist += "\n#EXT-X-ENDLIST";
                    File.WriteAllText(snapshot, playlist + "\n", new UTF8Encoding(false));
                    file = snapshot;
                }
                temporaryClip=Path.Combine(dir,".export-"+Guid.NewGuid().ToString("N")+".mp4");
                var args = "-hide_banner -loglevel error -progress pipe:1 -nostats -n " +
                           $"-ss {seek} -i \"{file}\" -t {length} " +
                           (useDvr || expectedFile != null ? "-c:v libx264 -threads 4 -preset veryfast -crf 18 -c:a aac -b:a 192k -movflags +faststart "
                                   : "-c copy -avoid_negative_ts make_zero ") +
                           $"\"{temporaryClip}\"";
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    WorkingDirectory = dir,
                };
                using var process = new Process { StartInfo = psi };
                exportToken.ThrowIfCancellationRequested();
                process.Start();
                using var stopExport = exportToken.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                });
                var progress=Task.Run(async () =>
                {
                    string? line;
                    while ((line=await process.StandardOutput.ReadLineAsync().ConfigureAwait(false))!=null)
                        if (line.StartsWith("out_time_us=",StringComparison.Ordinal) &&
                            long.TryParse(line.Substring(12),out var micros))
                            ClipPercent=(int)Math.Max(0,Math.Min(99,micros/10000d/(end-start)));
                });
                var errorTask = process.StandardError.ReadToEndAsync();
                var exitTask = Task.Run(() => process.WaitForExit());
                await Task.WhenAll(exitTask, errorTask,progress).ConfigureAwait(false);
                if(exportToken.IsCancellationRequested)
                {
                    await WriteJsonAsync(stream,200,new {ok=false,message="已取消导出"}).ConfigureAwait(false);
                    return;
                }
                var error = errorTask.Result;
                if (process.ExitCode != 0 || !File.Exists(temporaryClip))
                {
                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = false,
                        message = string.IsNullOrWhiteSpace(error) ? "切片导出失败" : error.Trim(),
                    }).ConfigureAwait(false);
                    return;
                }

                var check=MediaProbe.Probe(temporaryClip);
                if (check==null || string.IsNullOrWhiteSpace(check.VideoCodec) ||
                    ((expectedFile!=null || useDvr) && Math.Abs(check.DurationSec-(end-start))>.5))
                    throw new InvalidDataException("导出片段时长异常，请更新范围");
                lock(clipLock)
                {
                    exportToken.ThrowIfCancellationRequested();
                    File.Move(temporaryClip,output);
                }
                temporaryClip=null;
                var savedCover = false;
                if (cover.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) && cover.Length < 2000000)
                {
                    try
                    {
                        var temp = Path.Combine(Path.GetDirectoryName(output), Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            File.WriteAllBytes(temp, Convert.FromBase64String(cover.Substring(23)));
                            Core.FolderCover.PublishClip(temp);
                        }
                        finally { File.Delete(temp); }
                        savedCover = true;
                    }
                    catch (IOException) { }
                    catch (FormatException) { }
                    catch (UnauthorizedAccessException) { }
                }
                await WriteJsonAsync(stream, 200, new
                {
                    ok = true,
                    savedCover,
                    path = output,
                    file = Path.GetFileName(output),
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = exportToken.IsCancellationRequested ? "已取消导出" : ex.Message }).ConfigureAwait(false);
            }
            finally
            {
                if (temporaryClip!=null)
                {
                    try { File.Delete(temporaryClip); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
                lock(clipLock) { activeExport=null; clipCancellation=null; }
                Interlocked.Exchange(ref this.clipBusy, 0);
                if (snapshot != null)
                {
                    try { File.Delete(snapshot); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private async Task HandleEmoticonsAsync(NetworkStream stream)
        {
            var result = await this.sender.GetEmoticonsAsync(this.CurrentRoomId, this.cts.Token).ConfigureAwait(false);
            await WriteJsonAsync(stream, 200, new
            {
                ok = result.ok,
                error = result.error,
                packs = result.packs.Select(p => new
                {
                    id = p.Id,
                    name = p.Name,
                    type = p.Type,
                    items = p.Items.Select(i => new
                    {
                        unique = i.Unique,
                        name = i.Name,
                        url = i.Url,
                        width = i.Width,
                        height = i.Height,
                        bulge = i.Bulge,
                        perm = i.Perm,
                    }).ToArray(),
                }).ToArray(),
            }).ConfigureAwait(false);
        }

        private static readonly string[] WheelBlockWords =
        {
            "傻逼", "沙比", "煞笔", "智障", "脑残", "弱智", "白痴", "废物",
            "死妈", "你妈", "妈的", "去死", "滚蛋", "nmsl", "cnm", "sb",
            "约炮", "色情", "黄片", "裸聊", "妓女", "婊子",
        };

        internal static bool WheelBlocked(string text)
        {
            var normalized = (text ?? "").Replace(" ", "").Replace("*", "").Replace("-", "")
                .Replace("_", "").ToLowerInvariant();
            return WheelBlockWords.Any(w => normalized.Contains(w));
        }

        public void StopWheel()
        {
            lock (this.wheelLock)
            {
                this.wheelRunning = false;
                try { this.wheelCts?.Cancel(); } catch { }
                this.wheelCts?.Dispose();
                this.wheelCts = null;
                this.wheelReason = "手动停止";
            }
        }

        private async Task HandleWheelStartAsync(NetworkStream stream, HttpRequest request)
        {
            if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(stream, 405, new { ok = false, message = "Method Not Allowed" }).ConfigureAwait(false);
                return;
            }

            string text = "";
            var interval = 3.0;
            var count = 20;
            try
            {
                var jo = JObject.Parse(Encoding.UTF8.GetString(request.Body));
                text = (jo.Value<string>("text") ?? "").Trim();
                interval = jo.Value<double?>("interval") ?? 3;
                count = jo.Value<int?>("count") ?? 20;
            }
            catch { }

            if (string.IsNullOrWhiteSpace(text))
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "弹幕内容不能为空" }).ConfigureAwait(false);
                return;
            }
            if (text.Length > DanmakuSender.MaxLength)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "弹幕太长" }).ConfigureAwait(false);
                return;
            }
            if (WheelBlocked(text))
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "这条内容不适合重复发送" }).ConfigureAwait(false);
                return;
            }
            if (!this.sender.IsReady)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "需要先登录" }).ConfigureAwait(false);
                return;
            }
            if (this.CurrentRoomId <= 0)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "没有选中房间" }).ConfigureAwait(false);
                return;
            }

            interval = Math.Max(1.0, Math.Min(60.0, interval));
            count = Math.Max(1, Math.Min(200, count));
            var busy = false;
            lock (this.wheelLock)
            {
                if (this.wheelRunning)
                    busy = true;
                else
                {
                    this.StopWheel();
                    this.wheelRunning = true;
                    this.wheelRoomId = this.CurrentRoomId;
                    this.wheelMessage = text;
                    this.wheelSent = 0;
                    this.wheelTotal = count;
                    this.wheelReason = "";
                    this.wheelCts = new CancellationTokenSource();
                    var token = this.wheelCts.Token;
                    this.wheelTask = Task.Run(() => this.RunWheelAsync(text, interval, count, token));
                }
            }

            if (busy)
            {
                await WriteJsonAsync(stream, 200, new { ok = false, message = "独轮车正在运行" }).ConfigureAwait(false);
                return;
            }
            await WriteJsonAsync(stream, 200, new { ok = true, interval, count }).ConfigureAwait(false);
        }

        private async Task RunWheelAsync(string text, double interval, int count, CancellationToken token)
        {
            var failures = 0;
            try
            {
                while (!token.IsCancellationRequested && this.wheelSent < count)
                {
                    var result = await this.sender.SendAsync(this.wheelRoomId, text, token).ConfigureAwait(false);
                    lock (this.wheelLock)
                    {
                        if (result.Ok)
                        {
                            this.wheelSent++;
                            failures = 0;
                        }
                        else
                        {
                            failures++;
                            this.wheelReason = result.Message;
                            if (failures >= 3)
                            {
                                this.wheelReason = "连续发送失败：" + result.Message;
                                this.wheelRunning = false;
                                return;
                            }
                        }
                        if (this.wheelSent >= count)
                        {
                            this.wheelReason = "已发送完成";
                            this.wheelRunning = false;
                            return;
                        }
                    }
                    await Task.Delay(TimeSpan.FromSeconds(interval), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                lock (this.wheelLock) this.wheelReason = ex.Message;
            }
            finally
            {
                lock (this.wheelLock) this.wheelRunning = false;
            }
        }

        private async Task HandleWheelStatusAsync(NetworkStream stream)
        {
            object body;
            lock (this.wheelLock)
            {
                body = new
                {
                    ok = true,
                    running = this.wheelRunning,
                    room = this.wheelRoomId,
                    message = this.wheelMessage,
                    sent = this.wheelSent,
                    total = this.wheelTotal,
                    reason = this.wheelReason,
                };
            }
            await WriteJsonAsync(stream, 200, body).ConfigureAwait(false);
        }

        private async Task HandleSendAsync(NetworkStream stream, HttpRequest request)
        {
            if (!request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(stream, 405, new { ok = false, message = "Method Not Allowed" }).ConfigureAwait(false);
                return;
            }

            string text = "";
            string emoticonUnique = "";
            try
            {
                var jo = JObject.Parse(Encoding.UTF8.GetString(request.Body));
                text = jo.Value<string>("text") ?? "";
                var em = jo["emoticon"] as JObject;
                emoticonUnique = em?.Value<string>("unique") ?? "";
            }
            catch { }

            if (this.CurrentRoomId <= 0)
            {
                await WriteJsonAsync(stream, 400, new { ok = false, message = "没有选中房间" }).ConfigureAwait(false);
                return;
            }

            bool tooFast;
            lock (this.sendLock)
            {
                tooFast = DateTime.UtcNow - this.lastSendAt < TimeSpan.FromSeconds(2);
                if (!tooFast) this.lastSendAt = DateTime.UtcNow;
            }

            if (tooFast)
            {
                await WriteJsonAsync(stream, 429, new
                {
                    ok = false,
                    message = "发送太快了，请等 2 秒再试",
                }).ConfigureAwait(false);
                return;
            }

            var result = string.IsNullOrWhiteSpace(emoticonUnique)
                ? await this.sender.SendAsync(this.CurrentRoomId, text, this.cts.Token).ConfigureAwait(false)
                : await this.sender.SendEmoticonAsync(this.CurrentRoomId, emoticonUnique, this.cts.Token).ConfigureAwait(false);
            await WriteJsonAsync(stream, 200, new
            {
                ok = result.Ok,
                code = result.Code,
                message = result.Message,
            }).ConfigureAwait(false);
        }

        private async Task ProxyStreamAsync(NetworkStream client, string query)
        {
            var qn = ParseIntQuery(query, "qn");
            var roomId = ParseIntQuery(query, "room");
            if (roomId <= 0) roomId = this.CurrentRoomId;

            LiveStreamInfo info;
            try
            {
                info = await this.provider.GetAsync(roomId, qn > 0 ? qn : (int?)null, this.cts.Token)
                    .ConfigureAwait(false);
                if (roomId == this.CurrentRoomId) this.CurrentQn = info.Qn;
            }
            catch (Exception ex)
            {
                await WriteJsonAsync(client, 502, new
                {
                    ok = false,
                    message = ex.Message,
                }).ConfigureAwait(false);
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, info.Url);
            request.Headers.Referrer = new Uri("https://live.bilibili.com/" + roomId);
            request.Headers.TryAddWithoutValidation("Origin", "https://live.bilibili.com");
            request.Headers.TryAddWithoutValidation("Accept", "*/*");

            using var upstream = await streamHttp.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, this.cts.Token).ConfigureAwait(false);
            if (!upstream.IsSuccessStatusCode)
            {
                logger.Warning("[直播播放] 上游取流失败 {Status} host={Host}",
                    (int)upstream.StatusCode, new Uri(info.Url).Host);
                await WriteJsonAsync(client, 502, new
                {
                    ok = false,
                    message = "直播源 HTTP " + (int)upstream.StatusCode,
                }).ConfigureAwait(false);
                return;
            }

            var head = "HTTP/1.1 200 OK\r\n" +
                       "Content-Type: video/x-flv\r\n" +
                       "Cache-Control: no-store\r\n" +
                       "Access-Control-Allow-Origin: *\r\n" +
                       "Connection: close\r\n\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await client.WriteAsync(headBytes, 0, headBytes.Length, this.cts.Token).ConfigureAwait(false);

            using var upstreamStream = await upstream.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            try
            {
                while (!this.cts.IsCancellationRequested)
                {
                    var read = await upstreamStream.ReadAsync(buffer, 0, buffer.Length, this.cts.Token)
                        .ConfigureAwait(false);
                    if (read <= 0) break;
                    await client.WriteAsync(buffer, 0, read, this.cts.Token).ConfigureAwait(false);
                    await client.FlushAsync(this.cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (SocketException) { }
        }

        private async Task ServeMonitorBackgroundAsync(NetworkStream client)
        {
            try
            {
                var path = this.MonitorBackgroundPath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    await WriteJsonAsync(client, 404, new { ok = false }).ConfigureAwait(false);
                    return;
                }

                var bytes = File.ReadAllBytes(path);
                var mime = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                    : path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp"
                    : path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ? "image/gif"
                    : "image/jpeg";
                var head = "HTTP/1.1 200 OK\r\n" +
                           "Content-Type: " + mime + "\r\n" +
                           "Content-Length: " + bytes.Length + "\r\n" +
                           "Cache-Control: public, max-age=3600\r\n" +
                           "Connection: close\r\n\r\n";
                var headBytes = Encoding.ASCII.GetBytes(head);
                await client.WriteAsync(headBytes, 0, headBytes.Length, this.cts.Token).ConfigureAwait(false);
                await client.WriteAsync(bytes, 0, bytes.Length, this.cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "[直播播放] 监控室背景读取失败");
                await WriteJsonAsync(client, 404, new { ok = false }).ConfigureAwait(false);
            }
        }

        private async Task ProxyCoverAsync(NetworkStream client, string query)
        {
            var raw = ParseStringQuery(query, "url");
            if (string.IsNullOrWhiteSpace(raw) ||
                !Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                await WriteJsonAsync(client, 400, new { ok = false, message = "无效封面" }).ConfigureAwait(false);
                return;
            }

            if (!uri.Host.EndsWith("hdslb.com", StringComparison.OrdinalIgnoreCase) &&
                !uri.Host.EndsWith("biliimg.com", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(client, 400, new { ok = false, message = "封面域名不受支持" }).ConfigureAwait(false);
                return;
            }

            byte[]? bytes;
            lock (this.coverLock) this.coverCache.TryGetValue(uri.AbsoluteUri, out bytes);
            if (bytes == null)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Referrer = new Uri("https://live.bilibili.com/");
                    request.Headers.TryAddWithoutValidation("Accept", "image/avif,image/webp,image/*,*/*;q=0.8");
                    using var response = await streamHttp.SendAsync(
                        request, HttpCompletionOption.ResponseContentRead, this.cts.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        await WriteJsonAsync(client, 502, new { ok = false, message = "封面 HTTP " + (int)response.StatusCode })
                            .ConfigureAwait(false);
                        return;
                    }
                    bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (bytes.Length > 5 * 1024 * 1024)
                    {
                        await WriteJsonAsync(client, 502, new { ok = false, message = "封面过大" }).ConfigureAwait(false);
                        return;
                    }
                    lock (this.coverLock)
                    {
                        if (this.coverCache.Count > 200) this.coverCache.Clear();
                        this.coverCache[uri.AbsoluteUri] = bytes;
                    }
                }
                catch (Exception ex)
                {
                    logger.Debug(ex, "[直播播放] 封面代理失败");
                    await WriteJsonAsync(client, 502, new { ok = false, message = "封面加载失败" }).ConfigureAwait(false);
                    return;
                }
            }

            var mime = uri.AbsolutePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            var head = "HTTP/1.1 200 OK\r\n" +
                       "Content-Type: " + mime + "\r\n" +
                       "Content-Length: " + bytes.Length + "\r\n" +
                       "Cache-Control: public, max-age=3600\r\n" +
                       "Connection: close\r\n\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await client.WriteAsync(headBytes, 0, headBytes.Length, this.cts.Token).ConfigureAwait(false);
            await client.WriteAsync(bytes, 0, bytes.Length, this.cts.Token).ConfigureAwait(false);
        }

        private async Task ServeStaticAsync(NetworkStream stream, string path)
        {
            if (path == "/") path = "/index.html";
            var name = Path.GetFileName(path);
            if (string.IsNullOrWhiteSpace(name) || name.Contains(".."))
            {
                await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                return;
            }

            var file = Path.Combine(WebRoot, name);
            if (!File.Exists(file))
            {
                await WriteJsonAsync(stream, 404, new { error = "not found" }).ConfigureAwait(false);
                return;
            }

            var bytes = File.ReadAllBytes(file);
            var mime = name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? "text/html; charset=utf-8"
                : name.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? "text/css; charset=utf-8"
                : name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? "application/javascript; charset=utf-8"
                : name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png"
                : "application/octet-stream";

            var head = "HTTP/1.1 200 OK\r\n" +
                       "Content-Type: " + mime + "\r\n" +
                       "Content-Length: " + bytes.Length + "\r\n" +
                       "Cache-Control: no-store\r\n" +
                       "Connection: close\r\n\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static async Task WriteJsonAsync(NetworkStream stream, int status, object body)
        {
            var json = JsonConvert.SerializeObject(body);
            var bytes = Encoding.UTF8.GetBytes(json);
            var reason = status == 200 ? "OK" : status == 400 ? "Bad Request" : status == 405 ? "Method Not Allowed" : status == 429 ? "Too Many Requests" : "Bad Gateway";
            var head = $"HTTP/1.1 {status} {reason}\r\n" +
                       "Content-Type: application/json; charset=utf-8\r\n" +
                       $"Content-Length: {bytes.Length}\r\n" +
                       "Cache-Control: no-store\r\n" +
                       "Connection: close\r\n\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static async Task<HttpRequest?> ReadRequestAsync(NetworkStream stream)
        {
            var buffer = new List<byte>();
            var temp = new byte[4096];
            var headerEnd = -1;
            while (buffer.Count < 64 * 1024)
            {
                var read = await stream.ReadAsync(temp, 0, temp.Length).ConfigureAwait(false);
                if (read <= 0) return null;
                for (var i = 0; i < read; i++) buffer.Add(temp[i]);
                var text = Encoding.ASCII.GetString(buffer.ToArray());
                headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0) break;
            }

            if (headerEnd < 0) return null;
            var headerText = Encoding.ASCII.GetString(buffer.Take(headerEnd).ToArray());
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return null;
            var first = lines[0].Split(' ');
            if (first.Length < 2) return null;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                var idx = line.IndexOf(':');
                if (idx <= 0) continue;
                headers[line.Substring(0, idx).Trim()] = line.Substring(idx + 1).Trim();
            }

            var contentLength = headers.TryGetValue("Content-Length", out var cl) &&
                                int.TryParse(cl, out var n) ? n : 0;
            var body = new byte[contentLength];
            var already = buffer.Count - headerEnd - 4;
            var copied = Math.Min(already, contentLength);
            if (copied > 0)
                Array.Copy(buffer.ToArray(), headerEnd + 4, body, 0, copied);

            var remaining = contentLength - copied;
            var offset = copied;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(body, offset, remaining).ConfigureAwait(false);
                if (read <= 0) break;
                offset += read;
                remaining -= read;
            }

            return new HttpRequest
            {
                Method = first[0],
                Path = first[1].Split('?')[0],
                Query = first[1].Contains('?') ? first[1].Substring(first[1].IndexOf('?') + 1) : "",
                Body = body,
            };
        }

        private static int ParseIntQuery(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return 0;
            foreach (var part in query.Split('&'))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0) continue;
                if (!part.Substring(0, idx).Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                return int.TryParse(part.Substring(idx + 1), out var value) ? value : 0;
            }
            return 0;
        }

        private static string ParseStringQuery(string query, string key)
        {
            if (string.IsNullOrEmpty(query)) return "";
            foreach (var part in query.Split('&'))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0) continue;
                if (!part.Substring(0, idx).Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                return Uri.UnescapeDataString(part.Substring(idx + 1).Replace("+", " "));
            }
            return "";
        }

        private sealed class HttpRequest
        {
            public string Method { get; set; } = "";
            public string Path { get; set; } = "";
            public string Query { get; set; } = "";
            public byte[] Body { get; set; } = Array.Empty<byte>();
        }
    }

    internal sealed class MonitorRoomInfo
    {
        public MonitorRoomInfo(int roomId, string name, string coverUrl, bool live)
        {
            this.RoomId = roomId;
            this.Name = name;
            this.CoverUrl = coverUrl;
            this.Live = live;
        }

        public int RoomId { get; }
        public string Name { get; }
        public string CoverUrl { get; }
        public bool Live { get; }
    }
}
