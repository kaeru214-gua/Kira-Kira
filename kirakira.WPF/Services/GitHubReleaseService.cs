using System;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    public sealed class GitHubReleaseInfo
    {
        public string TagName { get; set; } = "";
        public string Name { get; set; } = "";
        public string Body { get; set; } = "";
        public string HtmlUrl { get; set; } = "";
        public string Digest { get; set; } = "";
        public long DownloadSize { get; set; }
        public string DownloadUrl { get; set; } = "";
    }

    public static class GitHubReleaseService
    {
        // 只接受正式仓库的安装包
        public const string Owner = "kaeru214-gua";
        public const string Repo = "Kira-Kira";

        private static readonly ILogger logger = Log.ForContext(typeof(GitHubReleaseService));
        private static readonly HttpClient client;

        static GitHubReleaseService()
        {
            client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kirakira/" + kirakiraVersion.FullSemVer);
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        }

        /// <summary>获取最新 Release（含版本号、发布说明 body、下载链接）。</summary>
        public static async Task<GitHubReleaseInfo?> GetLatestAsync()
        {
            try
            {
                var url = $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";
                var json = await client.GetStringAsync(url).ConfigureAwait(false);
                var jo = JObject.Parse(json);

                var info = new GitHubReleaseInfo
                {
                    TagName = jo["tag_name"]?.ToString() ?? "",
                    Name = jo["name"]?.ToString() ?? "",
                    Body = jo["body"]?.ToString() ?? "",
                    HtmlUrl = jo["html_url"]?.ToString() ?? "",
                };

                if (jo["assets"] is JArray assets)
                {
                    foreach (var a in assets)
                    {
                        var name = a["name"]?.ToString() ?? "";
                        if (name == "kirakira-Setup-"+NormalizeTag(info.TagName)+".exe")
                        {
                            info.Digest = a["digest"]?.ToString() ?? "";
                            if (long.TryParse(a["size"]?.ToString(), out var bytes) && bytes > 0)
                                info.DownloadSize = bytes;
                            info.DownloadUrl = a["browser_download_url"]?.ToString() ?? "";
                            break;
                        }
                    }
                }
                if(!ValidDigest(info.Digest) || string.IsNullOrWhiteSpace(info.DownloadUrl))
                    throw new InvalidOperationException("发布附件或 SHA-256 信息不完整");
                return info;
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[更新] 主接口不可用，尝试公开发布清单");
                try
                {
                    var root = $"https://github.com/{Owner}/{Repo}/releases";
                    var manifest = JObject.Parse(await client.GetStringAsync(root+"/latest/download/update.json").ConfigureAwait(false));
                    var version = manifest["version"]?.ToString() ?? "";
                    if(!ValidDigest(manifest["digest"]?.ToString()??"") || !System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"))return null;
                    return new GitHubReleaseInfo {
                        TagName="v"+version, HtmlUrl=root+"/tag/v"+version,
                        Body=manifest["notes"]?.ToString() ?? "",
                        DownloadUrl=root+"/download/v"+version+"/kirakira-Setup-"+version+".exe",
                        Digest=manifest["digest"]?.ToString() ?? ""
                    };
                }
                catch(Exception fail){logger.Warning(fail,"[更新] 清单不可用");}
                return null;
            }
        }

        internal static bool ValidDigest(string digest) =>
            System.Text.RegularExpressions.Regex.IsMatch(digest,@"\Asha256:[a-fA-F0-9]{64}\z");

        public static string NormalizeTag(string? tag) => (tag ?? "").TrimStart('v', 'V').Trim();

        /// <summary>三段式版本比较：latest > current 返回 true。</summary>
        public static bool IsNewer(string? latest, string current)
        {
            if (string.IsNullOrWhiteSpace(latest)) return false;
            var a = NormalizeTag(latest).Split('.');
            var b = (current ?? "").Split('.');
            for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
            {
                var x = i < a.Length && int.TryParse(a[i], out var v1) ? v1 : 0;
                var y = i < b.Length && int.TryParse(b[i], out var v2) ? v2 : 0;
                if (x != y) return x > y;
            }
            return false;
        }
    }
}
