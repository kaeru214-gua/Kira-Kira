using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    public sealed class UploadedVideoPart
    {
        public string Filename { get; set; } = string.Empty;
        public long Cid { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Desc { get; set; } = string.Empty;
    }

    public sealed class BiliArchivePayload
    {
        public List<UploadedVideoPart> Videos { get; set; } = new List<UploadedVideoPart>();
        public string Cover { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public int Copyright { get; set; } = 2;
        public int Tid { get; set; }
        public string Tag { get; set; } = string.Empty;
        public string Desc { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string Dynamic { get; set; } = string.Empty;
        public bool NoReprint { get; set; } = true;
        public bool CloseDanmu { get; set; }
        public bool CloseReply { get; set; }
    }

    internal sealed class ArchiveRejectedException : Exception
    {
        internal ArchiveRejectedException(string message) : base(message) { }
    }

    public sealed class BiliCaptchaRequiredException : Exception
    {
        public BiliCaptchaRequiredException(JObject response) : base("投稿需要验证码") { this.Response = response; }
        public JObject Response { get; }
    }

    /// <summary>视频超过 B 站 16GB 单文件上限。</summary>
    public sealed class VideoTooLargeException : Exception
    {
        public string FilePath { get; }
        public VideoTooLargeException(string filePath, long size)
            : base("视频超过 16GB 限制: " + Path.GetFileName(filePath)
                   + "（" + (size / 1024.0 / 1024 / 1024).ToString("0.00") + "GB）")
        {
            this.FilePath = filePath;
        }
    }

    /// <summary>一次 upos 上传的上下文（供断点续传持久化）。</summary>
    internal sealed class UploadContext
    {
        public long Size { get; set; }
        public bool Finished { get; set; }
        public string Auth { get; set; } = string.Empty;
        public long BizId { get; set; }
        public long ChunkSize { get; set; }
        public string UploadUrl { get; set; } = string.Empty;
        public string UploadId { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public int ChunkCount { get; set; }
        public Dictionary<int, string> Etags { get; set; } = new Dictionary<int, string>();
    }

    public sealed class BiliUploadService
    {
        private static readonly ILogger logger = Log.ForContext<BiliUploadService>();
        private const int MaxConcurrentChunks = 4;
        private const int MaxAttempts = 3;
        public const long MaxVideoBytes = 16L * 1024 * 1024 * 1024; // B 站单文件上限 16GB

        private readonly HttpClient client;
        private readonly string csrf;

        public BiliUploadService(string cookie)
        {
            account = ExtractCookieValue(cookie, "DedeUserID") ?? CompressionCheckpoint.Fingerprint(cookie);
            this.csrf = ExtractCookieValue(cookie, "bili_jct") ?? string.Empty;
            var handler = new HttpClientHandler { UseCookies = false, UseDefaultCredentials = false, AllowAutoRedirect = true };
            this.client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) };
            this.client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.0.0 Safari/537.36 Edg/132.0.0.0");
            this.client.DefaultRequestHeaders.Referrer = new Uri("https://member.bilibili.com/");
            this.client.DefaultRequestHeaders.Add("Cookie", cookie);
        }

        public bool HasCsrf => !string.IsNullOrWhiteSpace(this.csrf);

        private static string? ExtractCookieValue(string cookie, string key)
        {
            foreach (var part in cookie.Split(';'))
            {
                var kv = part.Trim().Split('=');
                if (kv.Length >= 2 && kv[0].Trim() == key) return kv[1].Trim();
            }
            return null;
        }

        // ==================== 通用重试 ====================

        private async Task<T> RetryAsync<T>(Func<Task<T>> action, string what, CancellationToken ct, int max = MaxAttempts)
        {
            Exception? last = null;
            for (var attempt = 1; attempt <= max; attempt++)
            {
                try { return await action().ConfigureAwait(false); }
                catch (ExpiredUploadException) { throw; }
                catch (OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when(ex is System.Net.Http.HttpRequestException || ex is TimeoutException ||
                    ex is TaskCanceledException || ex is IOException && ex is not FileNotFoundException && ex is not DirectoryNotFoundException)
                {
                    last = ex;
                    if (attempt == max) break;
                    logger.Warning("[上传] {What} 第 {Attempt}/{Max} 次失败，重试: {Msg}",
                        what, attempt, max, ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
                }
            }
            throw last!;
        }

        // ==================== 上传一个视频 ====================

        private static async Task WaitForFileStableAsync(string filePath, CancellationToken ct)
        {
            long lastLength = -1;
            var stableChecks = 0;
            for (var attempt = 0; attempt < 120; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var length = new FileInfo(filePath).Length;
                if (length > 0 && length == lastLength) stableChecks++;
                else stableChecks = 0;
                lastLength = length;
                if (stableChecks >= 2) return;
                await Task.Delay(1500, ct).ConfigureAwait(false);
            }
            throw new IOException("文件大小持续变化，暂时无法上传：" + filePath);
        }

        private static async Task WaitForFileUnlockedAsync(string filePath, CancellationToken ct)
        {
            for (var attempt = 0; attempt < 1800; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var probe = new FileStream(filePath, FileMode.Open, FileAccess.Read,
                        FileShare.Read);
                    return;
                }
                catch (IOException)
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                }
            }
            throw new IOException("文件仍被其他进程占用，暂时无法上传：" + filePath);
        }

        private readonly string account;
        private readonly HashSet<string> completed = new HashSet<string>();
        private sealed class ExpiredUploadException : IOException { }

        public Task<(string filename, long cid)> UploadVideoAsync(string filePath, IProgress<double>? progress, CancellationToken ct)
            => UploadFileAsync(filePath, progress, ct, null);

        DateTime verifiedUntil;
        internal static async Task<string> LoginStatus(UserSession? session){
            if(session==null||string.IsNullOrWhiteSpace(session.Cookie))return "未登录，请到「我的」登录";
            try{
                var service=new BiliUploadService(session.Cookie);
                using(service.client){
                    await service.VerifyAccount(CancellationToken.None).ConfigureAwait(false);
                    return service.verifiedUntil>DateTime.UtcNow&&session.Uid.ToString()==service.account?
                        session.Username+"   ·   登录有效":"未能核实登录状态，请检查网络和账号";
                }
            }catch(InvalidOperationException){return "登录已失效或账号已切换，请重新登录";}
            catch{return "暂时无法核实登录状态";}
        }
        // Pause only at request boundaries. Never abort a submission with an unknown outcome.
        static readonly object TransferGate=new object();
        static TaskCompletionSource<bool>? pause;
        internal static bool TransfersPaused { get { lock(TransferGate)return pause!=null; } }
        internal static void SetPaused(bool value){
            lock(TransferGate){
                if(value)pause??=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                else{pause?.TrySetResult(true);pause=null;}
            }
        }
        internal static async Task WaitForTransfer(CancellationToken ct){
            while(true){
                ct.ThrowIfCancellationRequested();
                Task resume;
                lock(TransferGate){
                    if(pause==null)return;
                    resume=pause.Task;
                }
                var stopped=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using(ct.Register(()=>stopped.TrySetResult(true)))
                    await Task.WhenAny(resume,stopped.Task).ConfigureAwait(false);
            }
        }
        internal async Task VerifyBeforeCommit(CancellationToken ct){
            await WaitForTransfer(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var current=UserSessionStore.Load();
            if(current==null||long.TryParse(account,out long uid)&&current.Uid!=uid||
                !long.TryParse(account,out _)&&CompressionCheckpoint.Fingerprint(current.Cookie)!=account)
                throw new InvalidOperationException("账号已切换或退出，请核对登录状态再继续。");
            await VerifyAccount(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        async Task VerifyAccount(CancellationToken ct){
            if(DateTime.UtcNow<verifiedUntil)return;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(10000);
            try{
                using var response=await client.GetAsync("https://api.bilibili.com/x/web-interface/nav",timeout.Token).ConfigureAwait(false);
                if(!response.IsSuccessStatusCode)return;
                var data=JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                if((int?)data["code"]==-101 || ((int?)data["code"]==0 && (bool?)data["data"]?["isLogin"]==false))
                    throw new InvalidOperationException("B 站登录已失效，请到「我的」重新登录后再试。");
                if((bool?)data["data"]?["isLogin"]==true){
                    if(long.TryParse(account,out var uid)&&(long?)data["data"]?["mid"]!=uid)
                        throw new InvalidOperationException("登录账号已变更，请重新确认。");
                    verifiedUntil=DateTime.UtcNow.AddMinutes(5);
                }
            }catch(Exception ex)when(ex is HttpRequestException||ex is OperationCanceledException||ex is JsonException){
                ct.ThrowIfCancellationRequested();
            }
        }
        internal async Task<(string filename, long cid)> UploadFileAsync(string filePath, IProgress<double>? progress,
            CancellationToken ct, string? splitIdentity)
        {
            await WaitForTransfer(ct).ConfigureAwait(false);
            await VerifyAccount(ct).ConfigureAwait(false);
            await WaitForFileUnlockedAsync(filePath, ct).ConfigureAwait(false);
            await WaitForFileStableAsync(filePath, ct).ConfigureAwait(false);
            using var fs = File.OpenRead(filePath);
            var name = Path.GetFileName(filePath);
            long size = fs.Length;
            if (size > MaxVideoBytes) throw new VideoTooLargeException(filePath, size);
            var key = ResumeStore.Key(account, splitIdentity ?? CompressionCheckpoint.Identity(filePath));
            var saved = ResumeStore.Load(key);
            if (saved != null && saved.Size == size && saved.ChunkSize > 0 && saved.ChunkSize <= int.MaxValue &&
                saved.ChunkCount == (size - 1) / saved.ChunkSize + 1 && saved.Etags != null &&
                saved.Etags.Keys.All(i => i > 0 && i <= saved.ChunkCount))
            {
                if (saved.Finished)
                {
                    completed.Add(key);
                    progress?.Report(100);
                    return (saved.Key, saved.BizId);
                }
                try
                {
                    logger.Information("[上传] 继续 {File}，已确认 {Done}/{Total} 片",name,saved.Etags.Count,saved.ChunkCount);
                    return await Transfer(saved).ConfigureAwait(false);
                }
                catch (ExpiredUploadException)
                {
                    logger.Warning("[上传] 服务器已拒绝旧会话，重新申请 {File}", name);
                    ResumeStore.Delete(key);
                }
            }
            ct.ThrowIfCancellationRequested();
            var fresh = await InitUploadAsync(name, size, ct).ConfigureAwait(false);
            fresh.Size = size;
            ResumeStore.Save(key, fresh);
            return await Transfer(fresh).ConfigureAwait(false);

            async Task<(string filename, long cid)> Transfer(UploadContext ctx)
            {
                var gate = new object();
                var chunks = ctx.ChunkCount;
                long accepted = ctx.Etags.Keys.Sum(i => Math.Min(ctx.ChunkSize, size - (i - 1) * ctx.ChunkSize));
                progress?.Report(100d * accepted / size);
                int next = 0;
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = stop.Token;
                async Task Worker()
                {
                    try
                    {
                        while (true)
                        {
                            await WaitForTransfer(token).ConfigureAwait(false);
                            int part;
                            long start;
                            byte[] data;
                            lock (gate)
                            {
                                token.ThrowIfCancellationRequested();
                                do { part = ++next; } while (ctx.Etags.ContainsKey(part));
                                if (part > chunks) return;
                                start = (part - 1) * ctx.ChunkSize;
                                data = new byte[(int)Math.Min(ctx.ChunkSize, size - start)];
                                fs.Position = start;
                                for (int pos = 0; pos < data.Length;)
                                {
                                    int read = fs.Read(data, pos, data.Length - pos);
                                    if (read == 0) throw new EndOfStreamException();
                                    pos += read;
                                }
                            }
                            var url = ctx.UploadUrl + "?partNumber=" + part + "&uploadId=" + Uri.EscapeDataString(ctx.UploadId)
                                + "&chunk=" + (part - 1) + "&chunks=" + chunks + "&size=" + data.Length
                                + "&start=" + start + "&end=" + (start + data.Length) + "&total=" + size;
                            var etag = await PutChunkAsync(url,ctx.Auth,data,data.Length,token).ConfigureAwait(false);
                            lock (gate)
                            {
                                ctx.Etags[part] = etag;
                                ResumeStore.Save(key,ctx);
                                accepted += data.Length;
                                progress?.Report(100d * accepted / size);
                            }
                        }
                    }
                    catch { stop.Cancel(); throw; }
                }
                // Wait for every outstanding PUT and checkpoint before releasing the input.
                await Task.WhenAll(Enumerable.Range(0, Math.Min(chunks,MaxConcurrentChunks)).Select(_ => Worker())).ConfigureAwait(false);
                await WaitForTransfer(ct).ConfigureAwait(false);
                var url = ctx.UploadUrl + "?output=json&name=" + Uri.EscapeDataString(name)
                    + "&profile=" + Uri.EscapeDataString("ugcfx/bup") + "&uploadId=" + Uri.EscapeDataString(ctx.UploadId)
                    + "&biz_id=" + ctx.BizId;
                var parts = new JArray();
                for (int i=1;i<=chunks;i++)
                    parts.Add(new JObject { ["partNumber"]=i, ["eTag"]=ctx.Etags[i] });
                var response = await PostJsonAsync(url,ctx.Auth,new JObject { ["parts"]=parts },ct).ConfigureAwait(false);
                if ((int?)response["OK"] != 1) throw new IOException("服务器未确认合并，已保留上传进度");
                ctx.Finished = true;
                ctx.Auth = "";
                ResumeStore.Save(key,ctx);
                completed.Add(key);
                return (ctx.Key,ctx.BizId);
            }
        }

        private async Task<UploadContext> InitUploadAsync(string name, long size, CancellationToken ct)
        {
            var preUrl = "https://member.bilibili.com/preupload?name=" + Uri.EscapeDataString(name)
                + "&r=upos&profile=" + Uri.EscapeDataString("ugcfx/bup") + "&size=" + size;
            var pre = await this.GetJsonAsync(preUrl, null, ct).ConfigureAwait(false);
            if ((pre["OK"]?.ToObject<int>() ?? 0) != 1) throw new Exception("预上传失败: " + pre.ToString(Formatting.None));

            var auth = pre["auth"]?.ToString() ?? throw new Exception("预上传缺少 auth");
            var bizId = pre["biz_id"]?.ToObject<long>() ?? 0;
            var chunkSize = pre["chunk_size"]?.ToObject<long>() ?? 10485760;
            var endpoint = (pre["endpoint"]?.ToString() ?? string.Empty).TrimEnd('/');
            var uposUri = pre["upos_uri"]?.ToString() ?? string.Empty;

            var uposPath = uposUri.Replace("upos://", string.Empty);

            // endpoint 可能是 //host、https://host 或裸 host，三种都要拼对
            string uploadUrl;
            if (endpoint.StartsWith("//"))
                uploadUrl = "https:" + endpoint + "/" + uposPath;
            else if (endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                  || endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                uploadUrl = endpoint + "/" + uposPath;
            else
                uploadUrl = "https://" + endpoint + "/" + uposPath;

            var key = Path.GetFileNameWithoutExtension(uposPath);

            // upos 分片初始化必须用 POST，参数是 ?uploads（不带等号）
            var metaUrl = uploadUrl + "?uploads&output=json&profile=" + Uri.EscapeDataString("ugcfx/bup")
                + "&filesize=" + size + "&partsize=" + chunkSize + "&biz_id=" + bizId;

            var meta = await this.PostEmptyAsync(metaUrl, auth, ct).ConfigureAwait(false);
            var uploadId = meta["upload_id"]?.ToString();
            if (string.IsNullOrEmpty(uploadId))
            {
                // 兜底：个别 CDN 只接受 GET
                meta = await this.GetJsonAsync(metaUrl, auth, ct).ConfigureAwait(false);
                uploadId = meta["upload_id"]?.ToString();
            }
            if (string.IsNullOrEmpty(uploadId))
                throw new Exception("上传元数据缺少 upload_id，响应: " + meta.ToString(Formatting.None));

            var chunks = (int)((size + chunkSize - 1) / chunkSize);
            return new UploadContext
            {
                Auth = auth, BizId = bizId, ChunkSize = chunkSize,
                UploadUrl = uploadUrl, UploadId = uploadId!, Key = key, ChunkCount = chunks,
            };
        }

        // ==================== 封面 / 分区 / 投稿 ====================

        public async Task<string> UploadCoverAsync(string imagePath)
        {
            return await this.RetryAsync(async () =>
            {
                var dataUri = ToCoverDataUri(imagePath);
                var url = "https://member.bilibili.com/x/vu/web/cover/up?csrf=" + Uri.EscapeDataString(this.csrf);
                // 不能用 FormUrlEncodedContent：它内部用 Uri.EscapeDataString 编码字段值，
                // 超过 65519 字符会抛「无效的 URI: URI 字符串太长」。这里手工编码。
                var body = "cover=" + UrlEncodeLong(dataUri);
                using var content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
                var jo = await this.PostFormAsync(url, content, CancellationToken.None).ConfigureAwait(false);
                if ((jo["code"]?.ToObject<int>() ?? -1) != 0) throw new Exception("上传封面失败: " + jo.ToString(Formatting.None));
                return jo["data"]?["url"]?.ToString() ?? throw new Exception("封面 URL 缺失");
            }, "上传封面", CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>把封面等比缩到最长边 1280 并压成 JPEG，返回 data URI（避免超大 base64）。</summary>
        private static string ToCoverDataUri(string imagePath)
        {
            const int MaxEdge = 1280;

            using var fs = File.OpenRead(imagePath);
            using var src = System.Drawing.Image.FromStream(fs);

            var scale = Math.Min(1.0, Math.Min((double)MaxEdge / src.Width, (double)MaxEdge / src.Height));
            var w = Math.Max(1, (int)(src.Width * scale));
            var h = Math.Max(1, (int)(src.Height * scale));

            using var bmp = new System.Drawing.Bitmap(w, h);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(src, 0, 0, w, h);
            }

            using var ms = new MemoryStream();
            var codec = GetJpegCodec();
            if (codec != null)
            {
                using var eps = new System.Drawing.Imaging.EncoderParameters(1);
                eps.Param[0] = new System.Drawing.Imaging.EncoderParameter(
                    System.Drawing.Imaging.Encoder.Quality, 85L);
                bmp.Save(ms, codec, eps);
            }
            else
            {
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Jpeg);
            }

            var b64 = Convert.ToBase64String(ms.ToArray());
            logger.Information("[上传] 封面 {File} -> {W}x{H}, base64 {Kb}KB",
                Path.GetFileName(imagePath), w, h, b64.Length * 3 / 4 / 1024);
            return "data:image/jpeg;base64," + b64;
        }

        private static System.Drawing.Imaging.ImageCodecInfo? GetJpegCodec()
        {
            foreach (var c in System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders())
                if (c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid) return c;
            return null;
        }

        public async Task<int> PredictTidAsync(string filename, string title)
        {
            return await this.RetryAsync(async () =>
            {
                var url = "https://member.bilibili.com/x/vupre/web/archive/types/predict?csrf=" + Uri.EscapeDataString(this.csrf);
                var content = new FormUrlEncodedContent(new[]
                {
                    new KeyValuePair<string, string>("filename", filename ?? string.Empty),
                    new KeyValuePair<string, string>("title", title ?? string.Empty),
                });
                var jo = await this.PostFormAsync(url, content, CancellationToken.None).ConfigureAwait(false);
                if ((jo["code"]?.ToObject<int>() ?? -1) != 0) throw new Exception("预测分区失败: " + jo.ToString(Formatting.None));
                var arr = jo["data"] as JArray;
                if (arr == null || arr.Count == 0) return 0;
                return arr[0]?["id"]?.ToObject<int>() ?? 0;
            }, "预测分区", CancellationToken.None).ConfigureAwait(false);
        }

        // A timeout after POST can mean the archive was accepted. Never replay it blindly.
        public Task<(long aid, string bvid)> SubmitArchiveAsync(BiliArchivePayload p)
            => SubmitArchiveCoreAsync(p);

        private async Task<(long aid, string bvid)> SubmitArchiveCoreAsync(BiliArchivePayload p)
        {
            var ts = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            var url = "https://member.bilibili.com/x/vu/web/add/v3?ts=" + ts + "&csrf=" + Uri.EscapeDataString(this.csrf);

            var videos = new JArray();
            foreach (var v in p.Videos)
            {
                videos.Add(new JObject
                {
                    ["filename"] = v.Filename, ["title"] = v.Title, ["desc"] = v.Desc, ["cid"] = v.Cid,
                });
            }

            var body = new JObject
            {
                ["videos"] = videos, ["cover"] = p.Cover, ["title"] = p.Title, ["copyright"] = p.Copyright,
                ["tid"] = p.Tid, ["tag"] = p.Tag, ["desc_format_id"] = 9999, ["desc"] = p.Desc,
                ["source"] = p.Source, ["recreate"] = -1, ["dynamic"] = p.Dynamic, ["interactive"] = 0,
                ["act_reserve_create"] = 0, ["no_disturbance"] = 0, ["no_reprint"] = p.NoReprint ? 1 : 0,
                ["subtitle"] = new JObject { ["open"] = 0, ["lan"] = string.Empty },
                ["dolby"] = 0, ["lossless_music"] = 0, ["up_selection_reply"] = false,
                ["up_close_reply"] = p.CloseReply, ["up_close_danmu"] = p.CloseDanmu, ["web_os"] = 3, ["csrf"] = this.csrf,
            };

            var content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
            var resp = await this.client.PostAsync(url, content).ConfigureAwait(false);
            var respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            var jo = JObject.Parse(respBody);
            var code = jo["code"]?.ToObject<int>() ?? -1;

            if (code == -210 || code == -352 || jo["data"]?["gt"] != null) throw new BiliCaptchaRequiredException(jo);
            if (jo["code"]?.Type != JTokenType.Integer || !resp.IsSuccessStatusCode)
                throw new InvalidDataException("投稿结果未知，请核对创作中心");
            if (code != 0) throw new ArchiveRejectedException("投稿失败(code " + code + "): " + (jo["message"]?.ToString() ?? respBody));

            var aid = jo["data"]?["aid"]?.ToObject<long>() ?? 0;
            var bvid = jo["data"]?["bvid"]?.ToString() ?? string.Empty;
            if (aid <= 0 || string.IsNullOrWhiteSpace(bvid)) throw new InvalidDataException("投稿结果未知，请核对创作中心");
            ClearCompleted();
            return (aid, bvid);
        }

        internal void ClearCompleted()
        {
            foreach (var key in completed) ResumeStore.Delete(key);
            completed.Clear();
        }

        // ==================== HTTP 基础方法（带重试） ====================

        /// <summary>无 body 的 POST（upos 分片初始化用）。</summary>
        private async Task<JObject> PostEmptyAsync(string url, string? uposAuth, CancellationToken ct)
        {
            return await this.RetryAsync(async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                if (uposAuth != null) req.Headers.TryAddWithoutValidation("X-Upos-Auth", uposAuth);
                using var resp = await this.client.SendAsync(req, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                return JObject.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }, "POST(empty) " + url, ct).ConfigureAwait(false);
        }

        private async Task<JObject> GetJsonAsync(string url, string? uposAuth, CancellationToken ct)
        {
            return await this.RetryAsync(async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (uposAuth != null) req.Headers.TryAddWithoutValidation("X-Upos-Auth", uposAuth);
                using var resp = await this.client.SendAsync(req, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                return JObject.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }, "GET " + (url.Length > 80 ? url.Substring(0, 80) : url), ct).ConfigureAwait(false);
        }

        private async Task<JObject> PostJsonAsync(string url, string? uposAuth, JObject body, CancellationToken ct)
        {
            return await this.RetryAsync(async () =>
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                if (uposAuth != null) req.Headers.TryAddWithoutValidation("X-Upos-Auth", uposAuth);
                req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                using var resp = await this.client.SendAsync(req, ct).ConfigureAwait(false);
                var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                CheckUploadResponse(resp,text);
                return JObject.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
            }, "POST " + url, ct).ConfigureAwait(false);
        }

        /// <summary>分段安全的长字符串 form 编码（避免 Uri.EscapeDataString 的长度限制）。</summary>
        private static string UrlEncodeLong(string s)
        {
            var sb = new StringBuilder(s.Length + s.Length / 4);
            foreach (var c in s)
            {
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '-' || c == '_' || c == '.' || c == '~')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('%');
                    sb.Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }

        private async Task<JObject> PostFormAsync(string url, HttpContent content, CancellationToken ct)
        {
            return await this.RetryAsync(async () =>
            {
                using var resp = await this.client.PostAsync(url, content, ct).ConfigureAwait(false);
                var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                return JObject.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }, "POST " + url, ct).ConfigureAwait(false);
        }

        private static void CheckUploadResponse(HttpResponseMessage response,string text)
        {
            if ((int)response.StatusCode is 401 or 403 or 404 or 410 ||
                text.IndexOf("NoSuchUpload",StringComparison.OrdinalIgnoreCase) >= 0)
                throw new ExpiredUploadException();
            response.EnsureSuccessStatusCode();
        }

        // A single clock shared by automatic and manual transfers, including retries.
        internal static int EffectiveLimit(int configured,bool recording,bool recognizing){
            // Treat an explicit limit as a ceiling, including when activity changes mid-chunk.
            int ceiling=recording?2:recognizing?4:0;
            return ceiling==0?configured:configured==0?ceiling:Math.Min(configured,ceiling);
        }
        internal static volatile bool LiveViewing,VideoViewing;
        internal static bool Viewing=>LiveViewing||VideoViewing;
        internal static int UploadLimit=>EffectiveLimit(BiliUploadSettings.LimitMiB,LocalInference.Recording||Viewing,VideoCompressService.Recognizing);
        sealed class PacedContent:HttpContent {
            static readonly SemaphoreSlim slot=new SemaphoreSlim(1,1);
            readonly byte[] bytes;
            readonly int count;
            readonly CancellationToken token;
            public PacedContent(byte[] data,int length,CancellationToken ct){bytes=data;count=length;token=ct;}
            protected override bool TryComputeLength(out long length){length=count;return true;}
            protected override async Task SerializeToStreamAsync(Stream stream,System.Net.TransportContext? context){
                for(int pos=0;pos<count;){
                    token.ThrowIfCancellationRequested();
                    int n=Math.Min(128*1024,count-pos);
                    if(UploadLimit>0){
                        await slot.WaitAsync(token).ConfigureAwait(false);
                        try {
                            int rate=UploadLimit;
                            if(rate>0)await Task.Delay(Math.Max(1,(int)Math.Ceiling(n*1000d/1048576/rate)),token).ConfigureAwait(false);
                        }finally{slot.Release();}
                    }
                    await stream.WriteAsync(bytes,pos,n,token).ConfigureAwait(false);
                    pos+=n;
                }
            }
        }
        private async Task<string> PutChunkAsync(string url, string auth, byte[] buffer, int length, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Put, url);
                    req.Headers.TryAddWithoutValidation("X-Upos-Auth", auth);
                    req.Content = new PacedContent(buffer,length,ct);
                    req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    using var resp = await this.client.SendAsync(req, ct).ConfigureAwait(false);
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    CheckUploadResponse(resp,text);
                    if (text.Contains("MULTIPART_PUT_SUCCESS"))
                        return (resp.Headers.ETag?.Tag ?? string.Empty).Trim('"');
                    throw new Exception("分片上传失败: " + text);
                }
                catch (ExpiredUploadException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (attempt < MaxAttempts)
                {
                    logger.Warning("[上传] 分片第 {Attempt}/{Max} 次失败，重试: {Msg}", attempt, MaxAttempts, ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
                }
            }
        }
    }

    // Checkpoints contain temporary upload credentials. Keep them out of the media folder.
    internal static class ResumeStore
    {
        private static readonly object Gate = new object();
        private static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName, "upload-progress");
        internal static string Key(string account, string identity) =>
            CompressionCheckpoint.Fingerprint(account + "|" + identity);

        public static UploadContext? Load(string key)
        {
            lock (Gate)
            {
                var path = Path.Combine(Root,key + ".state");
                if (!File.Exists(path)) return null;
                try
                {
                    var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
                    return JsonConvert.DeserializeObject<UploadContext>(Encoding.UTF8.GetString(bytes));
                }
                catch (Exception ex) { Log.Warning(ex, "[上传] 断点不可用"); return null; }
            }
        }

        public static void Save(string key, UploadContext ctx)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Root);
                var path = Path.Combine(Root,key + ".state");
                var tmp = path + "." + Guid.NewGuid().ToString("N");
                byte[] data;
                try
                {
                    data = ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ctx)),
                        Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
                }
                catch (CryptographicException ex)
                {
                    // Do not persist credentials in plaintext if the Windows profile is unavailable.
                    Log.Warning(ex,"[上传] Windows 无法保护断点，本次继续上传但不保存新进度");
                    return;
                }
                try
                {
                    using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        file.Write(data,0,data.Length);
                        file.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(tmp,path,null);
                    else File.Move(tmp,path);
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }

        public static void Delete(string key)
        {
            lock (Gate)
            {
                try { File.Delete(Path.Combine(Root,key + ".state")); }
                catch (Exception ex) { Log.Warning(ex, "[上传] 清理断点失败"); }
            }
        }
    }
}
