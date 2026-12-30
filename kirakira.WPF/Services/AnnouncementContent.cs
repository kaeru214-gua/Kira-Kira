using System.Collections.Generic;

namespace kirakira.WPF.Services
{
    public static class AnnouncementContent
    {
        public const string Version = "2.0.9";
        public const string Headline = "时间轴选段与素材库";
        public const string Intro = "先选时间，再从左侧拖入素材。用「工具箱 → 时间轴剪辑」打开本地视频即可试用。";
        public const string Footer = "更多操作请查看使用教程。";
        public static string[] Items => ForUpgrade(AnnouncementState.PreviousVersion);

        internal static string[] ForUpgrade(string previous)
        {
            var items = new List<string> {
                "修复时间轴起点难选的问题。把 0～30 秒的起点拖到第 60 秒，就会选中 60～90 秒。剩余时长不够时选到片尾。也可直接输入秒数或分秒，按回车确认。",
                "左侧素材库可导入图片、GIF 和字幕。拖到预览或点 ＋ 添加，拖动定位，滚轮缩放贴纸。点「画面图层」中对应的 × 单独移除，原文件不受影响。",
                "统一时间轴、歌舞切片和封面编辑的布局与配色。歌舞切片宽窗并排预览和编辑，窄窗自动调整。",
                "录播自动封面优先使用录像目录里的 cover 或 covr 图片。手动选图优先，找不到可用图片再生成。",
            };
            // 没有上次公告记录时也保留简短回顾，避免重装后漏看清理规则。
            var value = (previous ?? "").Trim().TrimStart('v','V').Split('-', '+')[0];
            if (System.Version.TryParse(value, out var version)) {
                if (version.Major == 2 && version.Build < 0 && version.Minor >= 6)
                    version = new System.Version(2, 0, version.Minor);
            } else version = new System.Version(0, 0);
            if (version < new System.Version(2, 0, 7))
                items.Add("2.0.7 回顾 · 新增四款主题切换、窗口内全屏、动态回复与原图保存。工具箱可查看任务，直播间列表可备份和导入。");
            if (version < new System.Version(2, 0, 8)) {
                items.Add("2.0.8 回顾 · 未开播也能剪本地视频，支持字幕模板、自动封面和播放增强。压制按 30 秒分段恢复，上传可用同一账号和原文件续传。监控室默认静音，配置丢失后可重新初始化。");
                items.Add("录播留存提醒 · 需要留下录像和弹幕，请先在「设置 → 保留素材」选择独立目录，按主播和场次保存 MP4 和 ASS。保留素材与自动上传都关闭时，自动压制清理后不会留下录像或成片。");
            }
            return items.ToArray();
        }
    }
}
