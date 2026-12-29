namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.8";
        public const string Headline = "断点续压、断点续传与全屏播放";
        public const string Intro = "任务中断后保留已完成的进度，继续时减少重复等待。";
        public static readonly string[] Items = new[] {
            "贝拉、嘉然、乃琳的「我的」图标沿用普通版头像大小，帽子按原稿佩戴，领结居中。设置和日夜切换图标同步更新。",
            "压制每 30 秒保存一个完整分段。意外退出后可恢复任务，手动取消后重新添加相同源文件和字幕、沿用原参数即可续压。未完成的分段会重新压制，最后合并无需重新编码。",
            "上传中断后再试会接着传，已确认的分片和已传完的分 P 可复用。请使用同一账号和原文件。B 站拒绝旧会话时会重新上传该文件。",
            "修复窗口全屏时底部控件可能被截断的问题，鼠标移到底部可唤出进度条、音量和全屏按钮，调整了画面边缘显示。",
            "更新下载使用独立进度窗，安装前等待主程序退出。优化窗口拖动、日程表卡片高度，以及直播弹幕栏中的醒目留言显示。",
        };
        public const string Footer = "";
    }
}
