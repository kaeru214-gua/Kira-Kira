# 2.0.1 发布与可选模型

使用 Windows x64 Release 输出和 make_installer.iss。基础包保留 ggml-base.bin。增强转写、精细复听、智能摘要和人声分离可在关于页下载，校验值在 Pages/AboutPage.xaml.cs（kirakira.WPF 下）。人声分离需要 Python 3.10、PyTorch、torchaudio。声纹库不分发。

发布稳定版请使用 v主.次.补丁 标签，附件命名为 kirakira-Setup-主.次.补丁.exe。GitHub API 限流时客户端会请求最新正式版的 update.json，因此每版需同时附上该文件。在项目根目录用 PowerShell 7 生成清单，修改版本与简介后运行以下命令。

~~~powershell
$v = "2.0.1"
$hash = (Get-FileHash "dist/kirakira-Setup-$v.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
@{version=$v;digest="sha256:$hash";notes="时间轴剪辑与多语言识别"} | ConvertTo-Json | Set-Content dist/update.json -Encoding utf8NoBOM
~~~

先上传到草稿并比对 GitHub 的附件 digest，确认后公开。请勿将用户目录、登录配置、声纹库或录播打入安装包。
