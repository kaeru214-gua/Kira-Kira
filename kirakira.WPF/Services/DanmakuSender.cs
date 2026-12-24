using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>
    /// 发送直播弹幕：B 站发送走 HTTP 表单，不是 WebSocket。
    /// 需要 SESSDATA（身份）和 bili_jct（CSRF）。
    /// </summary>
    internal sealed class DanmakuSender
    {
        private static readonly ILogger logger = Log.ForContext<DanmakuSender>();
        private static readonly HttpClient http;

        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/132.0.0.0 Safari/537.36 Edg/132.0.0.0";

        public const int MaxLength = 30;

        static DanmakuSender()
        {
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        }

        public bool IsReady
        {
            get
            {
                var (sess, jct) = ReadCredentials();
                return !string.IsNullOrWhiteSpace(sess) && !string.IsNullOrWhiteSpace(jct);
            }
        }

        public async Task<DanmakuSendResult> SendAsync(
            int roomId, string text, CancellationToken cancellationToken = default)
        {
            text = (text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(text))
                return new DanmakuSendResult(false, -1, "弹幕内容不能为空");
            if (text.Length > MaxLength)
                return new DanmakuSendResult(false, -1, $"弹幕最长 {MaxLength} 个字");

            var (sess, jct) = ReadCredentials();
            if (string.IsNullOrWhiteSpace(sess) || string.IsNullOrWhiteSpace(jct))
                return new DanmakuSendResult(false, -1, "请先在「用户」页扫码登录");

            try
            {
                var body = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["bubble"] = "0",
                    ["msg"] = text,
                    ["color"] = "16777215",
                    ["mode"] = "1",
                    ["fontsize"] = "25",
                    ["roomid"] = roomId.ToString(CultureInfo.InvariantCulture),
                    ["rnd"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    ["csrf"] = jct,
                    ["csrf_token"] = jct,
                });

                using var request = new HttpRequestMessage(
                    HttpMethod.Post, "https://api.live.bilibili.com/msg/send")
                {
                    Content = body,
                };
                request.Headers.Referrer = new Uri("https://live.bilibili.com/" + roomId);
                request.Headers.TryAddWithoutValidation("Origin", "https://live.bilibili.com");
                request.Headers.TryAddWithoutValidation("Cookie", $"SESSDATA={sess}; bili_jct={jct}");

                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var jo = JObject.Parse(raw);
                var code = jo.Value<int?>("code") ?? -1;
                var message = jo.Value<string>("message") ?? "";

                if (code == 0)
                {
                    logger.Information("[弹幕] 发送成功 room={Room} len={Len}", roomId, text.Length);
                    return new DanmakuSendResult(true, 0, "");
                }

                logger.Warning("[弹幕] 发送失败 room={Room} code={Code} message={Message}",
                    roomId, code, message);
                return new DanmakuSendResult(false, code, message);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[弹幕] 发送请求失败");
                return new DanmakuSendResult(false, -1, ex.Message);
            }
        }

        /// <summary>读取当前直播间可用的表情包（通用/UP主/房间）。</summary>
        public async Task<(bool ok, string error, List<LiveEmoticonPack> packs)> GetEmoticonsAsync(
            int roomId, CancellationToken cancellationToken = default)
        {
            var (sess, jct) = ReadCredentials();
            if (string.IsNullOrWhiteSpace(sess) || string.IsNullOrWhiteSpace(jct))
                return (false, "请先在「用户」页扫码登录", new List<LiveEmoticonPack>());

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.live.bilibili.com/xlive/web-ucenter/v2/emoticon/GetEmoticons" +
                    "?platform=pc&room_id=" + roomId.ToString(CultureInfo.InvariantCulture));
                request.Headers.Referrer = new Uri("https://live.bilibili.com/" + roomId);
                request.Headers.TryAddWithoutValidation("Cookie", $"SESSDATA={sess}; bili_jct={jct}");
                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var jo = JObject.Parse(raw);
                var code = jo.Value<int?>("code") ?? -1;
                if (code != 0)
                    return (false, jo.Value<string>("message") ?? "读取表情失败", new List<LiveEmoticonPack>());

                var packs = new List<LiveEmoticonPack>();
                foreach (var packToken in jo.SelectToken("data.data") as JArray ?? new JArray())
                {
                    var pack = new LiveEmoticonPack
                    {
                        Id = packToken.Value<string>("pkg_id") ?? "",
                        Name = packToken.Value<string>("pkg_name") ?? "表情",
                        Type = packToken.Value<int?>("pkg_type") ?? 0,
                    };
                    foreach (var itemToken in packToken["emoticons"] as JArray ?? new JArray())
                    {
                        var unique = itemToken.Value<string>("emoticon_unique") ?? "";
                        var url = itemToken.Value<string>("url") ?? "";
                        if (string.IsNullOrWhiteSpace(unique) || string.IsNullOrWhiteSpace(url)) continue;
                        if (url.StartsWith("//", StringComparison.Ordinal)) url = "https:" + url;
                        pack.Items.Add(new LiveEmoticon
                        {
                            Unique = unique,
                            Name = itemToken.Value<string>("emoji")
                                   ?? itemToken.Value<string>("descript") ?? "",
                            Url = url.Replace("http://", "https://"),
                            Width = itemToken.Value<int?>("width") ?? 0,
                            Height = itemToken.Value<int?>("height") ?? 0,
                            Bulge = itemToken.Value<int?>("bulge_display") ?? 0,
                            Perm = itemToken.Value<int?>("perm") ?? 0,
                        });
                    }
                    if (pack.Items.Count > 0) packs.Add(pack);
                }
                return (true, "", packs);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                logger.Warning(ex, "[弹幕] 读取表情包失败 room={Room}", roomId);
                return (false, ex.Message, new List<LiveEmoticonPack>());
            }
        }

        /// <summary>发送表情弹幕。B站表情必须走 dm_type=1，不能当普通文字发。</summary>
        public async Task<DanmakuSendResult> SendEmoticonAsync(
            int roomId, string unique, CancellationToken cancellationToken = default)
        {
            var (sess, jct) = ReadCredentials();
            if (string.IsNullOrWhiteSpace(sess) || string.IsNullOrWhiteSpace(jct))
                return new DanmakuSendResult(false, -1, "请先在「用户」页扫码登录");

            var packsResult = await this.GetEmoticonsAsync(roomId, cancellationToken).ConfigureAwait(false);
            if (!packsResult.ok)
                return new DanmakuSendResult(false, -1, packsResult.error);

            LiveEmoticon? selected = null;
            foreach (var pack in packsResult.packs)
            {
                selected = pack.Items.FirstOrDefault(x =>
                    string.Equals(x.Unique, unique, StringComparison.OrdinalIgnoreCase));
                if (selected != null) break;
            }
            if (selected == null)
                return new DanmakuSendResult(false, -1, "这个表情不在当前直播间表情包中");
            if (selected.Perm != 1)
                return new DanmakuSendResult(false, -1, "这个表情当前不可发送");

            try
            {
                var options = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    bulge_display = selected.Bulge,
                    emoticon_unique = selected.Unique,
                    height = selected.Height > 0 ? selected.Height : 40,
                    width = selected.Width > 0 ? selected.Width : 40,
                    in_player_area = 1,
                    url = selected.Url,
                });
                var body = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["bubble"] = "0",
                    ["msg"] = selected.Unique,
                    ["dm_type"] = "1",
                    ["emoticonOptions"] = options,
                    ["color"] = "16777215",
                    ["mode"] = "1",
                    ["fontsize"] = "25",
                    ["roomid"] = roomId.ToString(CultureInfo.InvariantCulture),
                    ["rnd"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                    ["csrf"] = jct,
                    ["csrf_token"] = jct,
                });
                using var request = new HttpRequestMessage(
                    HttpMethod.Post, "https://api.live.bilibili.com/msg/send") { Content = body };
                request.Headers.Referrer = new Uri("https://live.bilibili.com/" + roomId);
                request.Headers.TryAddWithoutValidation("Origin", "https://live.bilibili.com");
                request.Headers.TryAddWithoutValidation("Cookie", $"SESSDATA={sess}; bili_jct={jct}");
                using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                var raw = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var jo = JObject.Parse(raw);
                var code = jo.Value<int?>("code") ?? -1;
                var message = jo.Value<string>("message") ?? "";
                if (code == 0)
                    return new DanmakuSendResult(true, 0, "");
                return new DanmakuSendResult(false, code, message);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[弹幕] 发送表情失败 room={Room}", roomId);
                return new DanmakuSendResult(false, -1, ex.Message);
            }
        }

        internal static (string sess, string jct) ReadCredentials()
        {
            var cookie = UserSessionStore.Load()?.Cookie ?? "";
            string sess = "";
            string jct = "";

            foreach (var part in cookie.Split(';'))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0) continue;
                var name = part.Substring(0, idx).Trim();
                var value = part.Substring(idx + 1).Trim();
                if (name.Equals("SESSDATA", StringComparison.OrdinalIgnoreCase))
                    sess = value;
                else if (name.Equals("bili_jct", StringComparison.OrdinalIgnoreCase))
                    jct = value;
            }

            return (sess, jct);
        }
    }

    internal sealed class LiveEmoticonPack
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public int Type { get; set; }
        public List<LiveEmoticon> Items { get; set; } = new List<LiveEmoticon>();
    }

    internal sealed class LiveEmoticon
    {
        public Uri? Preview => LiveImage(Url);
        internal static Uri? LiveImage(string? url)
        {
            if (url?.StartsWith("//") == true) url = "https:" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Host.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase) && !uri.Host.EndsWith(".biliimg.com", StringComparison.OrdinalIgnoreCase)) return null;
            return new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
        }
        public string Unique { get; set; } = "";
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public int Width { get; set; }
        public int Height { get; set; }
        public int Bulge { get; set; }
        public int Perm { get; set; }
    }

    internal sealed class DanmakuSendResult
    {
        public DanmakuSendResult(bool ok, int code, string message)
        {
            this.Ok = ok;
            this.Code = code;
            this.Message = message;
        }

        public bool Ok { get; }
        public int Code { get; }
        public string Message { get; }
    }
}
