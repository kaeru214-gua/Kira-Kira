# Kira Kira 2.0

Kira Kira（原 Gekota）是面向 Windows 的哔哩哔哩直播观看、录制和剪辑工具。可以只看直播，也可以把录制、歌舞切片、字幕、压制和投稿串成一套工作流程。

[下载 Windows x64 安装包](../../releases/latest) · [版本记录](../../releases) · [English](README_EN.md)

## 第一次打开

1. 安装后扫码登录哔哩哔哩，阅读使用教程并滑到底部确认。
2. 在导入窗口选择关注的虚拟主播。默认全选，取消全选后可点击头像单独挑选。也可以跳过，稍后从首页手动添加房间。
3. 只看直播时保留观看模式。需要自动录制时，在设置中切换到录制模式，选择有足够空间的保存目录，检查日程表里要跳过的场次。
4. 在房间卡片打开直播，或进入监控室同时看多路画面。需要回看和剪辑时，从直播间的「更多」进入剪辑时间轴。

## 2.0.9 使用指南

1. 在「工具箱 → 时间轴剪辑 → 打开视频」选择本地视频，没开播也能剪。拖动左、右把手调整起点和终点。也可以把播放头移到目标位置，点「设为起点」或「设为终点」。
2. 起点移到原终点或更后面时，终点会跟着后移。例如把 0～30 秒的起点移到第 60 秒，就选中 60～90 秒。片尾不足 30 秒时只选到视频结束。时间框可输入秒数或 01:00，按回车确认。
3. 左侧「素材库」可导入图片、GIF 和 ASS / SRT 字幕。把素材拖到预览画面，或点 ＋ 添加。可重复使用同一素材。拖动画面中的图层定位，选中贴纸后滚动鼠标或调整滑杆缩放。
4. 素材库的 × 只移除素材条目，已添加的图层不变。在「画面图层」点对应行的 × 只移除这一层，素材库和原文件都保留。「仅选段」限定显示时间。字幕默认按原视频时间显示，点「从入点」改为从选段起点计时。导出时会合成到画面中。

录播自动封面优先使用录像目录里的 cover 或 covr 图片。手动选图优先，找不到可用图片再生成。

统一时间轴、歌舞切片和封面编辑的布局与配色。歌舞切片宽窗并排预览和编辑，窄窗自动调整。

### 录播与播放

- **视频播放**　移动鼠标显示悬浮控制条。点击投稿者头像或名字可查看其投稿与本周动态，点「更多投稿」继续浏览，点「返回播放」回到视频。
- **任务进度**　直播剪辑和歌舞切片可分别查看导出、上传进度。录播合并可查看导出进度。

- **直播画质**　点播放器左下角的画质按钮，选择杜比、4K、2K、原画、蓝光或超清。无法取得所选档位时自动向下匹配。按钮和菜单勾选显示实际播放档位，录制画质单独设置。弹幕与 SC 面板也从各自按钮上方展开。
- **录播归档**　在「设置 → 保留素材」选择独立目录。原画 MP4 和 ASS 弹幕按「主播 / 年月日 时分秒 标题」归档，可在时间轴剪辑中打开。未选目录或归档校验失败时保留源文件。
- **自动清理**　历史录播不再限 7 天。取消只对本次运行有效。自动压制完成后清理当场文件和空目录，开启自动上传时等投稿成功再清理。保留素材和自动上传都关闭时，清理后不会留下录像或成片。
- **在线剪辑**　打开已添加的直播间，在「更多 → 直播剪辑」中勾选「显示并压制弹幕」。正在录制时可读取已写入的 XML。仅使用回放缓存时，只收集勾选后收到的弹幕。切入时尚未滚完的弹幕会从当前位置继续。选择本地录播时，程序会读取同名 ASS 或 XML。请选中含有弹幕的时段，导出后可得到带弹幕的 MP4 和同名 ASS。只打开播放器弹幕开关不会改变导出结果。
- **导出到本地**　第一次导出时选择文件夹。勾选「下次仍导出至此文件夹」后沿用该位置，未勾选时下次重新选择。
- **多段录播修复**　在「工具箱 → 录播修复 → 多段录播修复」按时间顺序拖入文件，开启自动去重，等待全片音画比对完成。重叠部分优先保留质量较高的片段。可用 1 至 5 倍速核对衔接，再点「导出 MP4」。导出期间可使用其他页面，正在执行的自动压制会暂停，导出后继续。
- **弹幕合并**　将同场直播的多个 XML 拖入「工具箱 → 弹幕合并」。软件按录制时间对齐并去重，文件中需保留录制开始时间。
- **歌舞切片**　点「扫描留存录播」处理已有录播，在待确认列表核对表演者和曲名。画面已有歌词时可以保留原字幕。
- **外观**　常规设置支持每天 07:00 切至浅色、19:00 切至深色，手动切换保留到下个时段。

## 2.0 功能概览

- **直播和监控室**　最多同时观看九路，按开播数量自动布局。拖动画面换位，点击进入房间，每路独立静音。直播间提供截图、清晰度自动降档、弹幕密度和醒目留言设置。
- **推荐和动态**　从本地添加的主播中浏览历史投稿，支持随机刷新、播放量和时间排序。视频播放页支持弹幕、评论和楼中楼回复。
- **日程与录制**　查看周日程、订阅日历并设置跳过场次。在房间卡片查看监控状态、录制状态和实时速率。
- **剪辑与工具箱**　通过时间轴和缩略图选取片段。在工具箱查看压制队列和进度，处理弹幕字幕、录播和投稿。
- **自动歌舞切片（实验性）**　支持边录边切及本地录播分析，区分翻唱、翻跳和唱跳。直播侧栏和工具箱均可预览片段、复核字幕并确认投稿。切片优先压制，完成后继续录播。联网识曲支持网易云、Shazam、AcoustID 和 AudD。Windows 安装包内置网易云指纹计算需要的 Node.js。
- **歌词字幕**　翻唱片段可匹配原文歌词。普通歌词从蓝色过渡到白色，安装包只含通用 ASS 模板。
- **界面主题**　提供默认、贝拉、嘉然、乃琳四种外观，应用图标、开屏与播放器控件随主题切换。

## 使用提醒

自动切片、曲名、翻唱或翻跳分类以及歌词对齐均可能有误。建议先关闭自动投稿，核对片段、字幕和标题。开启自动投稿后可能直接向登录账号提交稿件。只录制和发布取得授权的内容。

联网识曲会向相应服务发送音频指纹或查询信息。启用 AudD 后可能发送短音频。部分识别功能需要自行配置第三方密钥或额外的本地分析环境。第三方服务可用性及配额由服务方决定。

## 从源码构建

安装 Visual Studio 2022 或更新版本的 .NET 桌面开发工作负载及 .NET Framework 4.7.2 开发包。大型运行时和模型随对应版本安装包发布。构建前从安装目录复制以下文件或目录到源码的 kirakira.WPF 同名相对位置，保留仓库中的 Python 脚本。

- `Assets/NodeRuntime/node.exe`
- `lib/perform/`
- `lib/whisper/ggml-*.bin`
- `lib/shana/ShanaEncoder.sha`

在开发者 PowerShell 中运行 `msbuild kirakira.sln /restore /p:Configuration=Release`。安装包使用 Inno Setup 6 和根目录下的 make_installer.iss 构建。安装包面向 64 位 Windows，过滤 32 位 VLC 组件。

如需从原始 Demucs 权重构建紧凑版，请先复制 Release 输出到单独的暂存目录。在安装了 PyTorch 的环境中运行 `python pack_demucs.py 原模型路径 暂存目录/lib/perform/demucs.pt`。脚本只转换可逐位还原的权重，回读校验通过后，再通过 Inno Setup 的 `/DAppSource=暂存目录` 打包。使用已发布的模型时可跳过转换。

## 开源许可

本项目基于 [BililiveRecorder（录播姬）](https://github.com/BililiveRecorder/BililiveRecorder) 修改而来，遵循 [GNU General Public License v3.0](https://www.gnu.org/licenses/gpl-3.0.txt) 开源。

- 原始版权：Copyright © 2018-2026 Genteure
- 修改部分版权：Copyright © 2026 kirakira Contributors

遵循 GPL-3.0：可自由使用、修改、分发，但衍生作品须同样以 GPL-3.0 协议开源，并保留原始版权声明。

## 参考与致谢

本项目的开发离不开下面这些开源项目和工具，感谢它们的作者：

### 核心参考

- [BililiveRecorder（录播姬）](https://github.com/BililiveRecorder/BililiveRecorder) —— 本项目的起点，录制核心与 FLV 处理参考于此
- [bilibili-API-collect](https://github.com/SocialSisterYi/bilibili-API-collect) —— 直播 / 投稿接口文档参考
- [biliup-rs](https://github.com/biliup/biliup-rs) —— 投稿接口的参考实现

### 视频处理

- [DanmakuFactory](https://github.com/hihkm/DanmakuFactory) —— 弹幕转换
- [ShanaEncoder](https://shana.pe.kr/) —— 提供 FFmpeg 二进制，用于压制 / 转封装
- [FFmpeg](https://ffmpeg.org/) —— 音视频处理

### 界面与运行时

- [ModernWpf](https://github.com/Kinnara/ModernWpf) —— UI 控件库
- [LibVLCSharp](https://github.com/videolan/libvlcsharp) / [VLC](https://www.videolan.org/) —— 实时播放
- [WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) —— 网页渲染
- [Hardcodet.NotifyIcon.Wpf](https://github.com/hardcodet/wpf-notifyicon) —— 托盘图标
- [WPF Localize Extension](https://github.com/XAMLMarkupExtensions/WPFLocalizeExtension) —— 多语言

### 其他库

- [Newtonsoft.Json](https://www.newtonsoft.com/json) —— JSON 处理
- [Serilog](https://serilog.net/) —— 日志
- [QRCoder](https://github.com/codebude/QRCoder) —— 二维码生成
- [CliWrap](https://github.com/Tyrrrz/CliWrap) —— 命令行进程封装
- [Microsoft.Toolkit.Uwp.Notifications](https://github.com/CommunityToolkit/WindowsCommunityToolkit) —— 系统通知

### 资料

- [Adobe Flash Video File Format Specification 10.1.2.01.pdf](https://www.adobe.com/content/dam/acom/en/devnet/flv/video_file_format_spec_v10_1.pdf) —— FLV 格式说明
- [coreyauger/flv-streamer-2-file](https://github.com/coreyauger/flv-streamer-2-file) —— 开发早期参考
- [zyzsdy/biliroku](https://github.com/zyzsdy/biliroku) —— 早期的 B 站直播录制工具
