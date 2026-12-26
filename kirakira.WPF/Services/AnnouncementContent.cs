namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.1";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "时间轴剪辑与多语言识别";
        public const string Intro = "从直播或本地录播中找到想保留的片段，选择导出或投稿。";
        public static readonly string[] Items = {
            "缩放时间轴，试听精华片段，按需截取弹幕。",
            "新增多语言转写、声纹辅助署名和画面歌词检测。",
            "录制模式自动准备独立环境。打开「设置 → 模型管理」下载或删除模型。",
            "修复首次教程和更新地址，下载后自动校验文件。"
        };
        public const string Footer = "可在设置的声明页面重看使用教程。";
    }
}
