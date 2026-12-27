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
        public const string Headline = "自动压制队列控制与醒目留言显示优化";
        public const string Intro = "自动压制支持单独停止或取消任务，直播间醒目留言（SC）也能显示更多内容。";
        public static readonly string[] Items = new[] {
            "选中一条任务后，点击「停止」可保留任务，重新开始时从头压制。点击「取消」可将该任务移出队列，其他任务继续。",
            "「全部停止」保留整个队列，「全部取消」移出所有未完成任务。源视频、字幕和已完成的文件都会保留。",
            "整批进度中的任务列表可独立滚动，压制信息、进度条和操作按钮保持固定。",
            "录播投稿自动复用同目录的 cover 图片，直播间封面另存为 room cover。",
            "切片封面直接使用视频画面，不额外叠加歌名。同场多张切片封面按顺序编号。",
            "SC 卡片宽度随播放器大小调整，长留言自动换行，正文不再截断。",
            "新留言从底部向上堆叠。超过三条时，仍在展示期内的留言会继续保留。",
            "留言超出可视区域时，可以向上滚动查看。每条 SC 仍按平台指定的时长独立到期，颜色分档保持不变。"
        };
        public const string Footer = "";
    }
}
