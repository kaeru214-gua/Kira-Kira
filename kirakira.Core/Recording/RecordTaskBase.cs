using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using kirakira.Core.Api;
using kirakira.Core.Api.Model;
using kirakira.Core.Config;
using kirakira.Core.Event;
using kirakira.Core.Scripting;
using kirakira.Core.Templating;
using Serilog;
using Timer = System.Timers.Timer;

namespace kirakira.Core.Recording
{
    internal abstract class RecordTaskBase : IRecordTask
    {
        private const string HttpHeaderAccept = "*/*";
        private const string HttpHeaderOrigin = Api.Http.HttpApiClient.HttpHeaderOrigin;
        private const string HttpHeaderReferer = Api.Http.HttpApiClient.HttpHeaderReferer;
        private const string HttpHeaderUserAgent = Api.Http.HttpApiClient.HttpHeaderUserAgent;

        private const int timer_inverval = 2;
        protected readonly Timer timer = new Timer(1000 * timer_inverval);
        protected readonly Random random = new Random();
        protected readonly CancellationTokenSource cts = new CancellationTokenSource();
        protected readonly CancellationToken ct;

        protected readonly IRoom room;
        protected readonly ILogger logger;
        protected readonly IApiClient apiClient;
        private readonly FileNameGenerator fileNameGenerator;
        private readonly UserScriptRunner userScriptRunner;

        private int partIndex = 0;

        protected string? streamHost;
        protected string? streamHostFull;
        protected bool started = false;
        protected bool timeoutTriggered = false;
        protected int qn;
        private Process? hlsProcess;

        /// <summary>没有 FLV 时，是否允许回退到 HLS 录制。</summary>
        protected virtual bool SupportsHlsFallback => false;

        private readonly object ioStatsLock = new();
        protected int ioNetworkDownloadedBytes;

        protected Stopwatch ioDiskStopwatch = new();
        protected object ioDiskStatsLock = new();
        protected TimeSpan ioDiskWriteDuration;
        protected int ioDiskWrittenBytes;

        private DateTimeOffset ioStatsLastTrigger;
        private TimeSpan durationSinceNoDataReceived;
        private bool useAddressFamilyFallback;

        protected RecordTaskBase(IRoom room, ILogger logger, IApiClient apiClient, UserScriptRunner userScriptRunner)
        {
            this.room = room ?? throw new ArgumentNullException(nameof(room));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
            this.userScriptRunner = userScriptRunner ?? throw new ArgumentNullException(nameof(userScriptRunner));

            this.fileNameGenerator = new FileNameGenerator(room.RoomConfig, logger);
            this.ct = this.cts.Token;

            this.timer.Elapsed += this.Timer_Elapsed_TriggerIOStats;
        }

        public Guid SessionId { get; } = Guid.NewGuid();

        public int Qn => this.qn;

        public bool IsClipTask { get; set; }

        #region Events

        public event EventHandler<IOStatsEventArgs>? IOStats;
        public event EventHandler<RecordingStatsEventArgs>? RecordingStats;
        public event EventHandler<RecordFileOpeningEventArgs>? RecordFileOpening;
        public event EventHandler<RecordFileClosedEventArgs>? RecordFileClosed;
        public event EventHandler? RecordSessionEnded;

        protected void OnIOStats(IOStatsEventArgs e) => IOStats?.Invoke(this, e);
        protected void OnRecordingStats(RecordingStatsEventArgs e) => RecordingStats?.Invoke(this, e);
        protected void OnRecordFileOpening(RecordFileOpeningEventArgs e)
        {
            this.currentMainFilePath = e.FullPath;
            RecordFileOpening?.Invoke(this, e);
        }
        protected void OnRecordFileClosed(RecordFileClosedEventArgs e) => RecordFileClosed?.Invoke(this, e);
        protected void OnRecordSessionEnded(EventArgs e) => RecordSessionEnded?.Invoke(this, e);

        #endregion

        
        // ==================== 裁剪功能 ====================

        private readonly object clipLock = new object();
        protected string? currentMainFilePath;
        private FileStream? clipFileStream;
        private string? clipTempFilePath;
        private DateTimeOffset clipStartTime;

        public event EventHandler<ClipEventArgs>? ClipStarted;
        public event EventHandler<ClipEventArgs>? ClipEnded;

        public bool IsClipping => this.IsClipTask;

        /// <summary>当前录制文件完整路径（含文件名），未开文件时为 null。</summary>
        public string? CurrentFilePath => this.currentMainFilePath;

        /// <summary>
        /// 从直播流读到的字节调用。正在裁剪则直接写入裁剪文件。
        /// </summary>
        protected void BufferForClip(byte[] data, int offset, int count)
        {
            if (count <= 0) return;

            lock (this.clipLock)
            {
                if (this.clipFileStream is not { } fs) return;

                try
                {
                    fs.Write(data, offset, count);
                }
                catch (Exception ex)
                {
                    this.logger.Warning(ex, "写入裁剪文件失败");
                    try { fs.Dispose(); } catch { }
                    this.clipFileStream = null;
                    this.clipTempFilePath = null;
                }
            }
        }

        public void StartClip()
        {
            bool raised = false;
            lock (this.clipLock)
            {
                if (this.clipFileStream != null) return;

                try
                {
                    var mainPath = this.currentMainFilePath;
                    if (string.IsNullOrWhiteSpace(mainPath))
                    {
                        this.logger.Warning("无法开始裁剪：currentMainFilePath 为空");
                        return;
                    }
                    var dir = Path.GetDirectoryName(mainPath);
                    if (string.IsNullOrWhiteSpace(dir)) return;
                    Directory.CreateDirectory(dir);

                    var name = Path.GetFileNameWithoutExtension(mainPath);
                    var now = DateTimeOffset.Now;
                    var startStr = now.ToString("HHmmss");
                    var tempPath = Path.Combine(dir, $"{name}-clip-{startStr}-XXX.flv");

                    var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.Read);

                    // FLV Header: "FLV" + version 1 + flags(A+V) + dataOffset 9
                    var header = new byte[] { (byte)'F', (byte)'L', (byte)'V', 0x01, 0x05, 0x00, 0x00, 0x00, 0x09, 0x00, 0x00, 0x00, 0x00 };
                    fs.Write(header, 0, header.Length);
                    fs.Flush();

                    this.clipFileStream = fs;
                    this.clipTempFilePath = tempPath;
                    this.clipStartTime = now;
                    raised = true;

                    this.logger.Information("开始裁剪：{Path}", tempPath);
                }
                catch (Exception ex)
                {
                    this.logger.Warning(ex, "开始裁剪失败");
                    try { this.clipFileStream?.Dispose(); } catch { }
                    this.clipFileStream = null;
                    this.clipTempFilePath = null;
                    return;
                }
            }

            if (raised)
                ClipStarted?.Invoke(this, new ClipEventArgs(this.clipTempFilePath ?? string.Empty, this.clipStartTime));
        }

        public void EndClip()
        {
            string? finalPath = null;
            long fileSize = 0;
            DateTimeOffset start;
            DateTimeOffset end;

            lock (this.clipLock)
            {
                if (this.clipFileStream == null) return;

                try { this.clipFileStream.Flush(); } catch { }
                try { fileSize = this.clipFileStream.Length; } catch { }
                try { this.clipFileStream.Dispose(); } catch { }
                this.clipFileStream = null;

                var temp = this.clipTempFilePath;
                this.clipTempFilePath = null;
                start = this.clipStartTime;
                end = DateTimeOffset.Now;

                if (temp != null)
                {
                    try
                    {
                        var endStr = end.ToString("HHmmss");
                        var finalName = temp.Replace("-XXX.flv", $"-{endStr}.flv");
                        File.Move(temp, finalName);
                        finalPath = finalName;
                    }
                    catch (Exception ex)
                    {
                        this.logger.Warning(ex, "重命名裁剪文件失败");
                        finalPath = temp;
                    }
                }
            }

            if (finalPath != null)
            {
                this.logger.Information("裁剪结束：{Path}（{Size} 字节）", finalPath, fileSize);
                ClipEnded?.Invoke(this, new ClipEventArgs(finalPath, start, end));
            }
        }


        public virtual void RequestStop()
        {
            this.cts.Cancel();
            try
            {
                if (this.hlsProcess != null && !this.hlsProcess.HasExited)
                    this.hlsProcess.Kill();
            }
            catch { }
        }

        public virtual void SplitOutput() { }

        public async virtual Task StartAsync()
        {
            if (this.started)
                throw new InvalidOperationException("Only one StartAsync call allowed per instance.");
            this.started = true;

            string fullUrl;
            StreamCodecQn codecQn;
            try
            {
                (fullUrl, codecQn) = await this.FetchStreamUrlAsync(this.room.RoomConfig.RoomId).ConfigureAwait(false);
            }
            catch (Exception ex) when (this.SupportsHlsFallback)
            {
                this.logger.Warning(ex, "没有可用的 FLV 流，尝试 HLS 回退录制");
                await this.StartHlsFallbackAsync().ConfigureAwait(false);
                return;
            }

            this.qn = codecQn.Qn;
            this.streamHost = new Uri(fullUrl).Host;
            var qnDesc = StreamQualityNumber.MapToString(codecQn.Qn);

            this.logger.Information("连接直播服务器 {Host} 录制画质 {Qn} ({QnDescription})", this.streamHost, codecQn, qnDesc);
            this.logger.Debug("直播流地址 {Url}", fullUrl);

            var stream = await this.GetStreamAsync(fullUrl: fullUrl, timeout: (int)this.room.RoomConfig.TimingStreamConnect).ConfigureAwait(false);

            this.ioStatsLastTrigger = DateTimeOffset.UtcNow;
            this.durationSinceNoDataReceived = TimeSpan.Zero;

            this.ct.Register(state => _ = Task.Run(async () =>
            {
                try
                {
                    if (state is not WeakReference<Stream> weakRef)
                        return;

                    await Task.Delay(1000);

                    if (weakRef.TryGetTarget(out var weakStream))
                    {
#if NET6_0_OR_GREATER
                        await weakStream.DisposeAsync();
#else
                        weakStream.Dispose();
#endif
                    }
                }
                catch (Exception)
                { }
            }), state: new WeakReference<Stream>(stream), useSynchronizationContext: false);

            this.StartRecordingLoop(stream);
        }

        protected abstract void StartRecordingLoop(Stream stream);

        private void Timer_Elapsed_TriggerIOStats(object? sender, ElapsedEventArgs e)
        {
            int networkDownloadBytes, diskWriteBytes;
            TimeSpan durationDiff, diskWriteDuration;
            DateTimeOffset startTime, endTime;


            lock (this.ioStatsLock) // 锁 timer elapsed 事件本身防止并行运行
            {
                // networks
                networkDownloadBytes = Interlocked.Exchange(ref this.ioNetworkDownloadedBytes, 0); // 锁网络统计
                endTime = DateTimeOffset.UtcNow;
                startTime = this.ioStatsLastTrigger;
                this.ioStatsLastTrigger = endTime;
                durationDiff = endTime - startTime;

                this.durationSinceNoDataReceived = networkDownloadBytes > 0 ? TimeSpan.Zero : this.durationSinceNoDataReceived + durationDiff;

                // disks
                lock (this.ioDiskStatsLock) // 锁硬盘统计
                {
                    diskWriteDuration = this.ioDiskWriteDuration;
                    diskWriteBytes = this.ioDiskWrittenBytes;
                    this.ioDiskWriteDuration = TimeSpan.Zero;
                    this.ioDiskWrittenBytes = 0;
                }
            }

            var netMbps = networkDownloadBytes * (8d / 1024d / 1024d) / durationDiff.TotalSeconds;
            var diskMBps = diskWriteBytes / (1024d * 1024d) / diskWriteDuration.TotalSeconds;

            this.OnIOStats(new IOStatsEventArgs
            {
                StreamHost = this.streamHost,
                NetworkBytesDownloaded = networkDownloadBytes,
                Duration = durationDiff,
                StartTime = startTime,
                EndTime = endTime,
                NetworkMbps = netMbps,
                DiskBytesWritten = diskWriteBytes,
                DiskWriteDuration = diskWriteDuration,
                DiskMBps = diskMBps,
            });

            if ((!this.timeoutTriggered) && (this.durationSinceNoDataReceived.TotalMilliseconds > this.room.RoomConfig.TimingWatchdogTimeout))
            {
                this.timeoutTriggered = true;
                this.logger.Warning("检测到录制卡住，可能是网络或硬盘原因，将会主动断开连接");
                this.RequestStop();
            }
        }

        protected (string fullPath, string relativePath) CreateFileName()
        {
            this.partIndex++;

            var output = this.fileNameGenerator.CreateFilePath(new FileNameTemplateContext
            {
                Name = FileNameGenerator.RemoveInvalidFileName(this.room.Name, ignore_slash: false),
                Title = FileNameGenerator.RemoveInvalidFileName(this.room.Title, ignore_slash: false),
                RoomId = this.room.RoomConfig.RoomId,
                ShortId = this.room.ShortId,
                Uid = this.room.Uid,
                AreaParent = FileNameGenerator.RemoveInvalidFileName(this.room.AreaNameParent, ignore_slash: false),
                AreaChild = FileNameGenerator.RemoveInvalidFileName(this.room.AreaNameChild, ignore_slash: false),
                PartIndex = this.partIndex,
                Qn = this.qn,
                Json = this.room.RawBilibiliApiJsonData,
            });

            if (this.IsClipTask && !string.IsNullOrWhiteSpace(output.FullPath) && !string.IsNullOrWhiteSpace(output.RelativePath))
            {
                // 裁剪任务：文件名加 -clip-HHmmss 后缀
                var suffix = "-clip-" + DateTimeOffset.Now.ToString("HHmmss");
                var fullExt = Path.GetExtension(output.FullPath!);
                var relExt = Path.GetExtension(output.RelativePath);
                var newFull = output.FullPath!.Substring(0, output.FullPath!.Length - fullExt.Length) + suffix + fullExt;
                var newRel = output.RelativePath.Substring(0, output.RelativePath.Length - relExt.Length) + suffix + relExt;
                return (newFull, newRel);
            }

            return (output.FullPath!, output.RelativePath);
        }

        #region Api Requests

        private HttpClient CreateHttpClient()
        {
            var handler = Api.Http.HttpClientWithBindAddress.CreateHandler(
                this.room.RoomConfig.NetworkTransportBindAddress,
                this.room.RoomConfig.NetworkTransportUseSystemProxy,
                allowAutoRedirect: false);

            var httpClient = new HttpClient(handler);
            var headers = httpClient.DefaultRequestHeaders;
            headers.Add("Accept", HttpHeaderAccept);
            headers.Add("Origin", HttpHeaderOrigin);
            headers.Add("Referer", HttpHeaderReferer);
            headers.Add("User-Agent", HttpHeaderUserAgent);
            return httpClient;
        }

        internal static readonly char[] QnParseSeparator = new[] { ',', '，', '、', ' ' };
        private static IReadOnlyList<StreamCodecQn> ParseAllowedQn(string? allowedQn)
        {
            if (string.IsNullOrWhiteSpace(allowedQn)) return Array.Empty<StreamCodecQn>();

            var qns = allowedQn!.Split(QnParseSeparator, StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(static x =>
                {
                    // 纯数字 = 不限定编码：AVC 优先、HEVC 兜底。
                    // B 站不少直播间「原画」只提供 HEVC，写死 AVC 会一直匹配失败。
                    if (int.TryParse(x, out var num))
                    {
                        return new[]
                        {
                            new StreamCodecQn { Qn = num, Codec = StreamCodec.AVC },
                            new StreamCodecQn { Qn = num, Codec = StreamCodec.HEVC },
                        };
                    }

                    if (x.StartsWith("avc", StringComparison.OrdinalIgnoreCase) && int.TryParse(x[3..], out num))
                    {
                        return new[] { new StreamCodecQn { Qn = num, Codec = StreamCodec.AVC } };
                    }

                    if (x.StartsWith("hevc", StringComparison.OrdinalIgnoreCase) && int.TryParse(x[4..], out num))
                    {
                        return new[] { new StreamCodecQn { Qn = num, Codec = StreamCodec.HEVC } };
                    }

                    // invalid
                    return Array.Empty<StreamCodecQn>();
                })
                .Where(x => x.Qn >= 0)
                .Distinct()
                .ToList();

            return qns;
        }

        /// <summary>获取当前直播流地址（fresh，用于抓帧）。</summary>
        public async Task<string> GetCurrentStreamUrlAsync()
        {
            try
            {
                var (url, _) = await this.FetchStreamUrlAsync(this.room.RoomConfig.RoomId).ConfigureAwait(false);
                return url;
            }
            catch (Exception) when (this.SupportsHlsFallback)
            {
                var (url, _) = await this.FetchHlsStreamUrlAsync(this.room.RoomConfig.RoomId).ConfigureAwait(false);
                return url;
            }
        }

        private async Task StartHlsFallbackAsync()
        {
            var (url, qn) = await this.FetchHlsStreamUrlAsync(this.room.RoomConfig.RoomId).ConfigureAwait(false);
            this.qn = qn;
            this.streamHost = new Uri(url).Host;
            this.logger.Information("使用 HLS 回退录制 {Host} 画质 {Qn}", this.streamHost, qn);
            this.logger.Debug("HLS 地址 {Url}", url);

            var ffmpeg = Path.Combine(AppContext.BaseDirectory, "lib", "shana", "ShanaEncoder.sha");
            if (!File.Exists(ffmpeg)) ffmpeg = "ffmpeg";
            var referer = $"https://live.bilibili.com/{this.room.RoomConfig.RoomId}";
            var arguments = "-hide_banner -loglevel warning " +
                            $"-user_agent \"Mozilla/5.0\" -referer \"{referer}\" " +
                            $"-i \"{url}\" -c copy -f flv pipe:1";

            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(ffmpeg) ?? AppContext.BaseDirectory,
            };
            var process = new Process { StartInfo = psi };
            var hlsLog = Path.Combine(AppContext.BaseDirectory, "logs",
                $"hls-{this.room.RoomConfig.RoomId}-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(hlsLog) ?? AppContext.BaseDirectory);
            }
            catch { }
            process.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                this.logger.Debug("[HLS-FFmpeg] {Line}", e.Data);
                try { File.AppendAllText(hlsLog, e.Data + Environment.NewLine); } catch { }
            };
            this.hlsProcess = process;
            process.Start();
            process.BeginErrorReadLine();
            this.ct.Register(() =>
            {
                try
                {
                    if (!process.HasExited) process.Kill();
                }
                catch { }
            });

            this.StartRecordingLoop(process.StandardOutput.BaseStream);
        }

        private async Task<(string url, int qn)> FetchHlsStreamUrlAsync(int roomid)
        {
            var resp = await this.apiClient.GetStreamUrlAsync(roomid, 10000).ConfigureAwait(false);
            var streams = resp?.Data?.PlayurlInfo?.Playurl?.Streams;
            var hls = streams?.FirstOrDefault(x =>
                string.Equals(x.ProtocolName, "http_hls", StringComparison.OrdinalIgnoreCase));
            if (hls?.Formats == null)
                throw new NoMatchingQnValueException("没有 http_hls 流");

            var allowed = ParseAllowedQn(this.room.RoomConfig.RecordingQuality);
            foreach (var codecQn in allowed)
            {
                foreach (var format in hls.Formats)
                {
                    var codecName = codecQn.Codec == StreamCodec.HEVC ? "hevc" : "avc";
                    var codec = format.Codecs?.FirstOrDefault(x =>
                        string.Equals(x.CodecName, codecName, StringComparison.OrdinalIgnoreCase)
                        && (x.AcceptQn.Contains(codecQn.Qn) || x.CurrentQn == codecQn.Qn));
                    if (codec == null) continue;

                    var info = codec.UrlInfos?.FirstOrDefault();
                    var baseUrl = codec.BaseUrl ?? "";
                    var url = baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? baseUrl
                        : (info?.Host ?? "") + baseUrl;
                    if (info != null && !string.IsNullOrWhiteSpace(info.Extra))
                        url += info.Extra;
                    if (!string.IsNullOrWhiteSpace(url))
                        return (url, codecQn.Qn);
                }
            }

            // accept_qn 为空时也尝试当前 qn。
            foreach (var format in hls.Formats)
            {
                foreach (var codec in format.Codecs ?? Array.Empty<RoomPlayInfo.CodecItem>())
                {
                    var info = codec.UrlInfos?.FirstOrDefault();
                    var baseUrl = codec.BaseUrl ?? "";
                    var url = baseUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? baseUrl
                        : (info?.Host ?? "") + baseUrl;
                    if (info != null && !string.IsNullOrWhiteSpace(info.Extra))
                        url += info.Extra;
                    if (!string.IsNullOrWhiteSpace(url))
                        return (url, codec.CurrentQn > 0 ? codec.CurrentQn : 10000);
                }
            }

            throw new NoMatchingQnValueException("没有可用的 HLS 编码");
        }

        protected async Task<(string url, StreamCodecQn codecQn)> FetchStreamUrlAsync(int roomid)
        {
            var allowedQn = ParseAllowedQn(this.room.RoomConfig.RecordingQuality);

            // 优先使用用户脚本获取直播流地址
            if (this.userScriptRunner.CallOnFetchStreamUrl(this.logger, roomid, allowedQn) is { } urlFromScript)
            {
                this.logger.Information("使用用户脚本返回的直播流地址 {Url}", urlFromScript);
                return (urlFromScript, new StreamCodecQn { Codec = StreamCodec.AVC, Qn = -1 });
            }

            const int DefaultQn = 10000;
            var codecItems = await this.apiClient.GetCodecItemInStreamUrlAsync(roomid: roomid, qn: DefaultQn).ConfigureAwait(false);
            //?? throw new Exception("no supported stream url, qn: " + DefaultQn);

            var allAvailableCodecQn = new List<StreamCodecQn>();

            if (codecItems.avc is not null)
            {
                allAvailableCodecQn.AddRange(codecItems.avc.AcceptQn.Select(x => new StreamCodecQn
                {
                    Codec = StreamCodec.AVC,
                    Qn = x
                }));
            }
            if (codecItems.hevc is not null)
            {
                allAvailableCodecQn.AddRange(codecItems.hevc.AcceptQn.Select(x => new StreamCodecQn
                {
                    Codec = StreamCodec.HEVC,
                    Qn = x
                }));
            }

            StreamCodecQn selectedCodecQn;
            // Select first avaiable qn
            foreach (var qn in allowedQn)
            {
                if (allAvailableCodecQn.Contains(qn))
                {
                    selectedCodecQn = qn;
                    goto match_qn_success;
                }
            }

            // 命中不了时：只要还有可用画质，就自动降级到可用的最高档，
            // 避免选了 4K/杜比而房间只提供 10000/400/250 时一直失败。
            if (allAvailableCodecQn.Count > 0)
            {
                selectedCodecQn = allAvailableCodecQn
                    .GroupBy(x => x.Qn)
                    .OrderByDescending(g => g.Key)
                    .First()
                    .OrderBy(x => x.Codec)
                    .First();

                this.logger.Warning("设置画质 {QnSettings} 不可用，自动降级到可用最高画质 {SelectedQn}",
                    allowedQn, selectedCodecQn);
                goto match_qn_success;
            }

            // 完全没有任何可用画质：通常是没开播 / 只提供 HLS，稍后重试。
            this.logger.Information("没有符合设置要求的画质，稍后再试。设置画质 {QnSettings}, 可用画质 {AcceptQn}",
                allowedQn, allAvailableCodecQn);
            throw new NoMatchingQnValueException();

        match_qn_success:
            this.logger.Debug("设置画质 {QnSettings}, 可用画质 {AcceptQn}, 最终选择 {SelectedQn}", allowedQn, allAvailableCodecQn, selectedCodecQn);

            if (selectedCodecQn.Qn != DefaultQn)
            {
                // 最终选择的 qn 与默认不同，需要重新请求一次
                codecItems = await this.apiClient.GetCodecItemInStreamUrlAsync(roomid: roomid, qn: selectedCodecQn.Qn).ConfigureAwait(false);
            }

            var item = selectedCodecQn.Codec switch
            {
                StreamCodec.AVC => codecItems.avc,
                StreamCodec.HEVC => codecItems.hevc,
                _ => throw new Exception("unknown codec")
            };

            if (item is null)
                throw new Exception("no supported stream url for " + selectedCodecQn);

            if (item.CurrentQn != selectedCodecQn.Qn)
                this.logger.Warning("返回的直播流地址的画质是 {CurrentQn} 而不是请求的 {SelectedQn}", item.CurrentQn, selectedCodecQn);

            var url_infos = item.UrlInfos;
            if (url_infos is null || url_infos.Length == 0)
                throw new Exception("no url_info");

            // https:// xy0x0x0x0xy.mcdn.bilivideo.cn:486
            var url_infos_without_mcdn = url_infos.Where(x => !x.Host.Contains(".mcdn.")).ToArray();
            var candidates = (url_infos_without_mcdn.Length != 0 ? url_infos_without_mcdn : url_infos)
                .Select(x => x.Host + item.BaseUrl + x.Extra)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList();
            if (candidates.Count == 0)
                throw new Exception("no stream url candidate");

            // 同一画质可能返回多个 CDN 节点；先探测能读到 FLV 头的节点，
            // 避免第一个节点 TLS 重置时录出 0 KB、反复重连。
            var working = await this.ProbeFlvUrlAsync(candidates,
                Math.Max(3000, (int)this.room.RoomConfig.TimingStreamConnect)).ConfigureAwait(false);
            var fullUrl = working ?? candidates[this.random.Next(candidates.Count)];
            if (working != null)
                this.logger.Information("直播流节点探测通过 {Host}", new Uri(working).Host);

            return (fullUrl, new StreamCodecQn { Codec = selectedCodecQn.Codec, Qn = item.CurrentQn });
        }

        private async Task<string?> ProbeFlvUrlAsync(List<string> urls, int timeoutMs)
        {
            using var client = this.CreateHttpClient();
            foreach (var url in urls)
            {
                using var cts = new CancellationTokenSource(Math.Max(1500, timeoutMs));
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    using var response = await client.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                    var header = new byte[3];
                    var read = await stream.ReadAsync(header, 0, header.Length, cts.Token).ConfigureAwait(false);
                    if (read == 3 && header[0] == (byte)'F' && header[1] == (byte)'L' && header[2] == (byte)'V')
                        return url;
                    this.logger.Warning("直播流节点返回的不是 FLV，跳过 {Host}", new Uri(url).Host);
                }
                catch (Exception ex)
                {
                    try { this.logger.Debug(ex, "直播流节点探测失败 {Host}", new Uri(url).Host); } catch { }
                }
            }
            return null;
        }

        protected async Task<Stream> GetStreamAsync(string fullUrl, int timeout)
        {
            var client = this.CreateHttpClient();

            var streamHostInfoBuilder = new StringBuilder();

            while (true)
            {
                var allowedAddressFamily = this.useAddressFamilyFallback
                    ? AllowedAddressFamily.Any
                    : this.room.RoomConfig.NetworkTransportAllowedAddressFamily;
                HttpRequestMessage request;
                Uri originalUri;

                if (this.userScriptRunner.CallOnTransformStreamUrl(this.logger, fullUrl) is { } scriptResult)
                {
                    var (scriptUrl, scriptIp) = scriptResult;

                    this.logger.Debug("用户脚本重定向了直播流地址 {NewUrl}, 旧地址 {OldUrl}", scriptUrl, fullUrl);

                    fullUrl = scriptUrl;
                    originalUri = new Uri(fullUrl);


                    if (scriptIp is not null)
                    {
                        this.logger.Debug("用户脚本指定了服务器 IP {IP}", scriptIp);

                        var uri = new Uri(fullUrl);
                        var builder = new UriBuilder(uri)
                        {
                            Host = scriptIp
                        };

                        request = new HttpRequestMessage(HttpMethod.Get, builder.Uri);
                        request.Headers.Host = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port;

                        streamHostInfoBuilder.Append(originalUri.Host);
                        streamHostInfoBuilder.Append(" [");
                        streamHostInfoBuilder.Append(scriptIp);
                        streamHostInfoBuilder.Append(']');

                        goto sendRequest;
                    }
                }
                else
                {
                    originalUri = new Uri(fullUrl);
                }

                if (allowedAddressFamily == AllowedAddressFamily.System)
                {
                    this.logger.Debug("NetworkTransportAllowedAddressFamily is System");
                    request = new HttpRequestMessage(HttpMethod.Get, originalUri);

                    streamHostInfoBuilder.Append(originalUri.Host);
                }
                else
                {
                    var ips = await Dns.GetHostAddressesAsync(originalUri.DnsSafeHost);

                    var filtered = ips.Where(x => allowedAddressFamily switch
                    {
                        AllowedAddressFamily.Ipv4 => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork,
                        AllowedAddressFamily.Ipv6 => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6,
                        AllowedAddressFamily.Any => true,
                        _ => false
                    }).ToArray();

                    var selected = filtered.Length > 0 ? filtered[this.random.Next(filtered.Length)] : null;
                    if (selected is null && allowedAddressFamily == AllowedAddressFamily.Ipv4)
                    {
                        this.useAddressFamilyFallback = true;
                        this.logger.Warning("IPv4 没有可用地址，自动切换为 Any 重试");
                        continue;
                    }

                    this.logger.Debug("指定直播服务器地址 {DnsHost}: {SelectedIp}, Allowed: {AllowedAddressFamily}, {IPAddresses}", originalUri.DnsSafeHost, selected, allowedAddressFamily, ips);

                    streamHostInfoBuilder.Append(originalUri.Host);
                    streamHostInfoBuilder.Append(" [");
                    streamHostInfoBuilder.Append(selected);
                    streamHostInfoBuilder.Append(']');

                    if (selected is null)
                    {
                        throw new Exception("DNS 没有返回符合要求的 IP 地址");
                    }

                    var builder = new UriBuilder(originalUri)
                    {
                        Host = selected.ToString()
                    };

                    request = new HttpRequestMessage(HttpMethod.Get, builder.Uri);
                    request.Headers.Host = originalUri.IsDefaultPort ? originalUri.Host : originalUri.Host + ":" + originalUri.Port;
                }

            sendRequest:

                HttpResponseMessage resp;
                try
                {
                    resp = await client.SendAsync(request,
                         HttpCompletionOption.ResponseHeadersRead,
                         new CancellationTokenSource(timeout).Token)
                         .ConfigureAwait(false);
                }
                catch (Exception ex) when (allowedAddressFamily == AllowedAddressFamily.Ipv4)
                {
                    this.useAddressFamilyFallback = true;
                    request.Dispose();
                    this.logger.Warning(ex, "IPv4 连接直播流失败，自动切换为 Any 重试");
                    continue;
                }
                switch (resp.StatusCode)
                {
                    case HttpStatusCode.OK:
                        {
                            this.logger.Information("开始接收直播流");
                            this.streamHostFull = streamHostInfoBuilder.ToString();
                            var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                            return stream;
                        }
                    case HttpStatusCode.Moved:
                    case HttpStatusCode.Redirect:
                        {
                            fullUrl = new Uri(originalUri, resp.Headers.Location!).ToString();
                            this.logger.Debug("跳转到 {Url}, 原文本 {Location}", fullUrl, resp.Headers.Location!.OriginalString);
                            resp.Dispose();
                            streamHostInfoBuilder.Append('\n');
                            break;
                        }
                    default:
                        throw new Exception(string.Format("尝试下载直播流时服务器返回了 ({0}){1}", resp.StatusCode, resp.ReasonPhrase));
                }
            }
        }
        #endregion
    }
}
