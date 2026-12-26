namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.2";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "边分析边看片段，按画面设置压制";
        public const string Intro = "启动后先显示房间卡片，切换到推荐可按时间查看新投稿。";
        public static readonly string[] Items = {
            "歌舞切片改用 16∶9 预览。扫描继续时，已发现的片段可以先播放。",
            "歌词支持别名和日语罗马音检索。待确认的表演也可匹配歌词，投稿前请复核。",
            "竖屏电台默认 1080×1920、60 帧。普通直播按 5000 kbps 向上取整，弹幕版默认翻倍。",
            "优化弹幕渲染和提前断流恢复，精华摘要分段显示，缩小离线环境包。"
        };
        public const string Footer = "可在设置的声明页面重看使用教程。";
    }
}
