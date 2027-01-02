# 2.0.18 发布与可选模型

功能入口与测试范围见 [分项检查](checks/2.0.18.md)。公开版编译后在 Windows 桌面执行 `./checks/mix.ps1`，使用合成画面检查四套主题的深浅色、布局、混剪和切点。

在项目根目录用 PowerShell 7 执行 `./checks/build.ps1 -Runtime <record-runtime.zip 路径>`。脚本复用 `artifacts/public` 并在编译后执行离线检查。不要将本机版或临时测试程序放入该目录。已有独立输出时，可单独执行 `./checks/regression.ps1 -Output <公开版输出目录>`。执行 ./checks/release.ps1，核对版本和公开文件后用 ISCC 的 /DAppSource 指定该目录打包。

使用 Windows x64 Release 输出和 make_installer.iss。基础包保留 ggml-base.bin。增强转写、精细复听、智能摘要和人声分离可在设置的模型管理页下载，校验值在 Services/ModelDepot.cs（kirakira.WPF 下）。先运行 python pack_runtime.py 构建离线环境包（使用 Python 3.10 和 runtime-lock.json，若压缩工具版本变化请核对并更新 ModelDepot.cs 内的压缩包 SHA-256）。人声分离使用录制模式自动解压的 Python 3.10、PyTorch、torchaudio。声纹库不分发。

打包后执行 ./checks/release.ps1 -AfterPackage -CreateManifest 生成并核对本地清单，再执行 ./checks/release.ps1 -AfterPackage 复查。公开前还需核对远端两个附件的大小和 SHA-256。

发布稳定版请使用 v主.次.补丁 标签，附件命名为 kirakira-Setup-主.次.补丁.exe。GitHub API 限流时客户端会请求最新正式版的 update.json，因此每版需同时附上该文件。在项目根目录用 PowerShell 7 生成清单，修改版本与简介后运行以下命令。

~~~powershell
$v = "2.0.18"
$hash = (Get-FileHash "dist/kirakira-Setup-$v.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
@{version=$v;digest="sha256:$hash";notes="录播保护、混剪与歌舞复核"} | ConvertTo-Json | Set-Content dist/update.json -Encoding utf8NoBOM
~~~

先上传到草稿并比对 GitHub 的附件 digest，确认后公开。请勿将用户目录、登录配置、声纹库或录播打入安装包。
