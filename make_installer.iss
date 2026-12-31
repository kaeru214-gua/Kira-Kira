; ============================================================
;  kirakira 安装包脚本 (Inno Setup 6)
;  发布新版本时：改 MyAppVersion，并同步改
;    kirakira.Flv\kirakiraVersion.cs
;    Directory.Build.props
;    kirakira.WPF\Properties\AssemblyInfo.cs
;    kirakira.WPF\Services\AnnouncementContent.cs（公告页和启动弹窗的文案/版本）
; ============================================================

#ifndef AppSource
#define AppSource "kirakira.WPF\bin\Release"
#endif
#define MyAppName "kirakira"
#define MyAppVersion "2.0.11"
#define MyAppPublisher "kirakira Contributors"
#define MyAppExeName "kirakira.WPF.exe"

#if FileExists(AppSource + "\.exclude-from-release")
  #error "This build is excluded from distribution"
#endif

#if !FileExists(AppSource + "\Assets\NodeRuntime\node.exe") || !FileExists(AppSource + "\Assets\NodeRuntime\LICENSE.txt")
  #error "Missing bundled Node.js runtime or license"
#endif

[Setup]
AppId={{7E1C0E57-8B4A-4E5F-9D6C-1A2B3C4D5E6F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\kirakira
DefaultGroupName=kirakira
DisableProgramGroupPage=yes
OutputDir=dist
OutputBaseFilename=kirakira-Setup-{#MyAppVersion}
Compression=lzma2/fast
SolidCompression=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=kirakira.WPF\setup_icon.ico
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}
VersionInfoProductName={#MyAppName}
VersionInfoCompany=
VersionInfoCopyright=Copyright © 2026 kirakira Contributors
VersionInfoDescription=你的哔哩哔哩录播切片小助手

[Languages]
Name: "chinesesimp"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式(&D)"; GroupDescription: "附加任务："

[Files]
#if !FileExists(AppSource + "\lib\record-runtime.zip")
#error "Run python pack_runtime.py before packaging"
#endif
Source: "kirakira.WPF\Assets\SongStyles\Default.ass"; DestDir: "{app}\Assets\SongStyles"; Flags: ignoreversion
Source: "{#AppSource}\lib\record-runtime.zip"; DestDir: "{app}\lib"; Flags: ignoreversion nocompression
; 排除：WebView2 浏览器缓存（含 B 站登录态）、日志、pdb、本机的个人配置与背景图
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "\lib\record-runtime.zip,\lib\perform\demucs.pt,\lib\Story\story.gguf,\lib\whisper\ggml-large*.bin,\lib\whisper\ggml-small*.bin,*SurfacePower*,*SurfaceMeter*,night-*.csv,*.npz,*.partial,*.pyc,\Assets\SongStyles\*,\libvlc\win-x86\*,VoiceTest.exe*,CacheTest.exe*,VocalQa.exe*,Grow.exe*,SongTest.exe*,FinalScan.exe*,*.previous-*,*.next-*,*.backup.*,*.partial.*,*.WebView2\*,logs\*,*.pdb,*.log,history-*.json,LivePreferences.json,PlaybackEffects.json,PlaybackEffects.json.tmp,VideoPreferences.json,Thumbs.db,desktop.ini,path.json,path.backup.json,AppearanceSettings.json,BiliUploadSettings.json,DanmakuConvertSettings.json,VideoCompressSettings.json,AnnouncementState.json,user_session.json,default_background.jpg"

[InstallDelete]
Type: files; Name: "{autoprograms}\Gekota.lnk"
Type: files; Name: "{autodesktop}\Gekota.lnk"
Type: files; Name: "{app}\Gekota.WPF.exe"
Type: files; Name: "{app}\Gekota.WPF.exe.config"
Type: files; Name: "{app}\Gekota.Core.dll"
Type: files; Name: "{app}\Gekota.Flv.dll"
Type: files; Name: "{app}\Gekota.ToolBox.dll"

[Icons]
Name: "{autoprograms}\kirakira"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\kirakira"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "运行 kirakira(&R)"; Flags: nowait postinstall skipifsilent