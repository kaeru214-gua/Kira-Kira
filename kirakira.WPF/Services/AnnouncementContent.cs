namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.6";
        public const string Headline = "多段录播拼接与弹幕合并";
        public const string Intro = "多段录播和弹幕现在可以分别合并，歌舞切片也能记住你选的导出目录。";
        public static readonly string[] Items = new[] {
            "录播修复新增多段拼接。拖入视频即可在 16:9 预览区查看，支持 1 至 5 倍速播放。全片比对音画，重叠处优先保留质量较高的片段，并同步处理音频。",
            "修复导出时可继续使用其他页面。导出优先执行，结束后恢复原来的压制队列。",
            "弹幕修复支持一次加入多个文件，按时间戳重新排序，合并并去除断流重连产生的重复弹幕。",
            "歌舞切片增加批量分析和待确认列表。原画已有歌词时保留原字幕，普通歌词沿用蓝白渐变。",
            "切片导出到本地时可自选文件夹。勾选「下次仍导出至此文件夹」即可记住位置，未勾选时下次重新选择。",
            "视频压制的整批进度列表可单独滚动，进度和操作按钮保持可见。",
            "启用按时间切换深浅色后，每天 07:00 切到浅色，19:00 切到深色。更新双色默认图标和搜索框主题装饰。",
        };
        public const string Footer = "";
    }
}
