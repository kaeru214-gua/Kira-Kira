# Kira Kira 2.0

[Windows x64 download](../../releases/latest) · [中文](README.md)

Windows client for Bilibili livestreams, nine-room monitoring, recording, video editing and publishing. Automatic song and dance detection and lyric matching are experimental. Check your clips before enabling automatic uploads. Online recognition may transmit fingerprints or short samples to the configured provider. See the Chinese build guide for required runtime assets.

## Using 2.0.7

- **Playback** Move the pointer over the video to reveal controls. Open the uploader’s profile from the avatar or name to browse more videos and this week’s posts.
- **Progress** Check export and upload progress for live and performance clips, and export progress for merged recordings.

- The live quality button shows the stream actually playing. If a requested quality is unavailable, the player falls back without changing recording settings. Quality, chat and Super Chat settings open above their respective controls.
- Open the clip editor in a saved room. Enable the editor’s chat option before the moment you want to capture. Replay-only mode collects new messages from that point onward. Local recordings use matching ASS or XML files. Exporting a selection with comments creates a subtitled MP4 and a separate ASS file. The export dialog can remember the destination folder.
- Use recording repair to align multiple files, review overlaps and export the repaired video and audio. Use the separate XML merge tool to sort and deduplicate comments by recording time.
- Review detected performers and titles before publishing clips. The default lyric template fades from blue to white.

## License

This project is a modified fork of [BililiveRecorder](https://github.com/BililiveRecorder/BililiveRecorder) and is licensed under the [GNU General Public License v3.0](https://www.gnu.org/licenses/gpl-3.0.txt).

- Original copyright: Copyright © 2018-2026 Genteure
- Modifications: Copyright © 2026 kirakira Contributors

Under GPL-3.0 you are free to use, modify and redistribute, but derivative works must also be released under GPL-3.0 and must retain the original copyright notice.

## References & Acknowledgements

This project would not exist without the following open-source projects and tools. Thanks to all their authors:

### Core references

- [BililiveRecorder](https://github.com/BililiveRecorder/BililiveRecorder) — the starting point of this project; recording core and FLV handling are based on it
- [bilibili-API-collect](https://github.com/SocialSisterYi/bilibili-API-collect) — documentation reference for live/upload APIs
- [biliup-rs](https://github.com/biliup/biliup-rs) — reference implementation for the upload API

### Video processing

- [DanmakuFactory](https://github.com/hihkm/DanmakuFactory) — danmaku conversion
- [ShanaEncoder](https://shana.pe.kr/) — provides the FFmpeg binary used for compression/remux
- [FFmpeg](https://ffmpeg.org/) — audio/video processing

### UI & runtime

- [ModernWpf](https://github.com/Kinnara/ModernWpf) — UI control library
- [LibVLCSharp](https://github.com/videolan/libvlcsharp) / [VLC](https://www.videolan.org/) — real-time playback
- [WebView2](https://learn.microsoft.com/microsoft-edge/webview2/) — web rendering
- [Hardcodet.NotifyIcon.Wpf](https://github.com/hardcodet/wpf-notifyicon) — tray icon
- [WPF Localize Extension](https://github.com/XAMLMarkupExtensions/WPFLocalizeExtension) — localization

### Other libraries

- [Newtonsoft.Json](https://www.newtonsoft.com/json) — JSON handling
- [Serilog](https://serilog.net/) — logging
- [QRCoder](https://github.com/codebude/QRCoder) — QR code generation
- [CliWrap](https://github.com/Tyrrrz/CliWrap) — command-line process wrapper
- [Microsoft.Toolkit.Uwp.Notifications](https://github.com/CommunityToolkit/WindowsCommunityToolkit) — system notifications

### Documentation

- [Adobe Flash Video File Format Specification 10.1.2.01.pdf](https://www.adobe.com/content/dam/acom/en/devnet/flv/video_file_format_spec_v10_1.pdf) — FLV format
- [coreyauger/flv-streamer-2-file](https://github.com/coreyauger/flv-streamer-2-file) — early development reference
- [zyzsdy/biliroku](https://github.com/zyzsdy/biliroku) — an early Bilibili live recording tool

### Emoji graphics

Twemoji 17.0.2 graphics by Twitter, Inc., the Twemoji project and contributors.
https://github.com/jdecked/twemoji/tree/v17.0.2
Unmodified 72x72 PNG graphics. Licensed under CC BY 4.0.
https://creativecommons.org/licenses/by/4.0/
