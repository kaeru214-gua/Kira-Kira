namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.5";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "直播间醒目留言显示优化";
        public const string Intro = "直播间的醒目留言（SC）现在能显示更多内容。";
        public static readonly string[] Items = new[] {
            "SC 卡片宽度随播放器大小调整，长留言自动换行，正文不再截断。",
            "新留言从底部向上堆叠。超过三条时，仍在展示期内的留言会继续保留。",
            "留言超出可视区域时，可以向上滚动查看。每条 SC 仍按平台指定的时长独立到期，颜色分档保持不变。"
        };
        public const string Footer = "";
    }
}
