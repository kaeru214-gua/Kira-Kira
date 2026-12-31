namespace kirakira
{
    /// <summary>
    /// 版本号常量。修改版本号时请同时修改 Directory.Build.props 中的 &lt;Version&gt;。
    /// 不依赖 git 或任何自动版本生成工具。
    /// </summary>
    public static class kirakiraVersion
    {
        // Keep all stores on the same profile across an in-place upgrade.
        public static readonly string ProfileName = SelectProfile(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData));

        internal static string SelectProfile(string root)
        {
            bool Has(string folder, string name) => System.IO.File.Exists(System.IO.Path.Combine(root, folder, name));
            foreach (var name in new[] { "rooms.json", "config.json", "schedule_skips.json", "recording_mode.json", "cookies.json", "icon-theme.txt" })
            {
                if (Has("kirakira", name)) return "kirakira";
                if (Has("Gekota", name)) return "Gekota";
            }
            return System.IO.Directory.Exists(System.IO.Path.Combine(root,"Gekota")) &&
                   !System.IO.Directory.Exists(System.IO.Path.Combine(root,"kirakira")) ? "Gekota" : "kirakira";
        }
        public const string FullSemVer = "2.0.11";
        public const string InformationalVersion = "2.0.11";
        public const string CommitDate = "2026-01-01";
        public const string Sha = "unknown";
        public const string ShortSha = "unknown";
    }
}
