namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.7";
        public const string Headline = "视频播放、主播主页与任务进度";
        public const string Intro = "播放时可直接进入主播主页，剪辑与合并任务也能查看实时进度。";
        public static readonly string[] Items = new[] {
            "优化了部分 UI 的主题表现。常规设置可预览四款应用图标，播放进度条、点赞、收藏和转发按钮适配当前主题。",
            "播放控制条悬浮在画面上，移动鼠标即可显示。平台未返回有效在看人数时自动隐藏该信息。",
            "点击投稿者头像或名字即可浏览投稿与本周动态，支持分页加载和返回原视频。",
            "调整「我的」资料栏、动态卡片、日志、工具箱与退出确认框，统一深浅色下的配色。",
            "直播剪辑和歌舞切片新增导出、上传进度，录播合并新增导出进度。",
            "使用教程新增章节导航，补充播放器、主播主页和任务进度说明。",
        };
        public const string Footer = "";
    }
}
