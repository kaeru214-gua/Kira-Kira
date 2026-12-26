namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.3";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "歌词复核与断流拼接";
        public const string Intro = "歌舞切片可直接预览字幕，断流录播和弹幕可按同一时间轴拼接。";
        public static readonly string[] Items = {
            "歌舞切片支持卡片浏览，点开片段可预览特效字幕。字幕动效会跟随检测到的音高变化。",
            "歌词匹配增加频段过滤和重复副歌校时。根据人声和时间轴补入的歌词需要复听，复核前暂停自动投稿。",
            "视频修复支持两段拼接。默认对比前一段的末尾和后一段的开头，各取最多 30 秒，无法确认重叠时保留原画面。",
            "弹幕合并支持毫秒级校时、重叠去重和乱序重排。勾选「跟随同名视频」可按拼接后的视频时间轴对齐。",
            "开启保留素材后，MP4 和 ASS 留在原录播目录。待上传场次从早到晚排列，每场先纯净版再弹幕版。",
            "自动更新支持下载中断后重试和续传，发布信息不完整时尝试备用清单，安装前校验文件。"
        };
        public const string Footer = "可在设置的声明页面重看使用教程。";
    }
}
