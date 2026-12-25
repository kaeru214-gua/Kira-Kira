namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.0";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "直播、录制与歌舞切片";

        /// <summary>列表前的一句说明。</summary>
        public const string Intro = "原 Gekota 更名为 kirakira，继续使用已有的本地房间和日程。";

        /// <summary>更新条目（每项自动加项目符号）。</summary>
        public static readonly string[] Items =
        {
            "首页只展示本地房间主播的投稿，支持按主播筛选历史作品。",
            "监控室最多同时播放九路，支持拖动换位、单路静音和断流重试。",
            "日程跳过记录在重启后继续生效，团播按实际开播房间匹配。",
            "直播剪辑支持多段导出、取消和失败重试，工具箱可查看压制进度。",
            "直播间和工具箱可查看歌舞片段，识别结果存疑时可手动复核。",
            "切片优先压制，完成后继续录播。自动公开投稿可单独开启。",
            "通用歌词字幕加入音高星光与逐字扫光，动态页聚焦本周内容。",
            "适配系统 emoji 字体。外观自定义入口暂时关闭，已保存的设置保留。",
        };

        /// <summary>入口提示。</summary>
        public const string Footer = "感谢你的使用与反馈。";
    }
}
