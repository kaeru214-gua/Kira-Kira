namespace kirakira.WPF.Services
{
    /// <summary>
    /// 版本更新公告内容。公告页和启动弹窗共用这一份，发版时只改这里。
    /// 「Version」必须和 kirakiraVersion.FullSemVer 保持一致，否则启动弹窗不会弹。
    /// </summary>
    public static class AnnouncementContent
    {
        /// <summary>本次更新对应的版本号。</summary>
        public const string Version = "2.0.4";

        /// <summary>更新主题（卡片标题后半段）。</summary>
        public const string Headline = "多段录播拼接与音频修复";
        public const string Intro = "断流后产生的多段录播，现在可以一次拼接并同步修复音频。";
        public static readonly string[] Items = {
            "录播修复支持一次选择或拖入两段及以上视频。可追加、移除片段，或用上移、下移调整顺序，最后另存为一个 MP4 文件。",
            "改善静止画面下的重叠识别。画面难以判断时，结合音频波形复核，并将裁切点对齐到视频帧，减少接缝处的声音偏移。",
            "修正音频时间戳不连续导致的音画错位。各段统一为 48 kHz 双声道，接缝加入短暂淡入淡出，减少爆音。",
            "音频中断或整段缺少音轨时，缺失部分用静音补齐，保留后续声音的位置。已丢失的原声无法恢复。"
        };
        public const string Footer = "自动去重最多比对每处接缝前后各 30 秒。无法确认重叠时保留原片段。处理长录播前，请在输出盘预留临时文件空间。";
    }
}
