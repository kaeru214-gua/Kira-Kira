using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>完整自更新：下载 Setup.exe → 批处理静默安装 → 自动重启。</summary>
    public static class SelfUpdater
    {
        private static readonly ILogger logger = Log.ForContext(typeof(SelfUpdater));

        internal static string Failure {get;private set;}="";
        internal static async Task Fetch(string url,string path,string digest,IProgress<int> progress)
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)};
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kirakira/"+kirakiraVersion.FullSemVer);
            await FetchCore(client,url,path,digest,progress).ConfigureAwait(false);
        }

        internal static async Task FetchCore(HttpClient client,string url,string path,string digest,IProgress<int> progress)
        {
            if(!GitHubReleaseService.ValidDigest(digest))throw new InvalidDataException("缺少安装包校验信息");
            var part=path+Guid.NewGuid().ToString("N")+".partial";
            const long max=2147483648L;
            try{
                using var timer=new System.Threading.CancellationTokenSource(TimeSpan.FromHours(1));
                int last=-1;
                var buffer=new byte[81920];
                for(int attempt=0;;attempt++){
                    try{
                        long offset=File.Exists(part)?new FileInfo(part).Length:0;
                        using var req=new HttpRequestMessage(HttpMethod.Get,url);
                        if(offset>0)req.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(offset,null);
                        using var resp=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timer.Token).ConfigureAwait(false);
                        if((int)resp.StatusCode==416 && offset>0){
                            File.Delete(part);throw new IOException("续传位置无效");
                        }
                        resp.EnsureSuccessStatusCode();
                        bool resume=resp.StatusCode==System.Net.HttpStatusCode.PartialContent;
                        var range=resp.Content.Headers.ContentRange;
                        if(resume && (range?.From!=offset || range?.Length==null))
                            throw new InvalidDataException("服务器返回的续传范围不正确");
                        if(!resume)offset=0;
                        long length=(resume?range?.Length:resp.Content.Headers.ContentLength)??0;
                        if(length>max)throw new InvalidDataException("安装包超过大小限制");
                        using var src=await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        using var idle=System.Threading.CancellationTokenSource.CreateLinkedTokenSource(timer.Token);
                        using var watchdog=idle.Token.Register(()=>src.Dispose());
                        using(var output=new FileStream(part,resume?FileMode.Append:FileMode.Create,FileAccess.Write,FileShare.None)){
                            while(true){
                                idle.CancelAfter(TimeSpan.FromSeconds(60));
                                int n=await src.ReadAsync(buffer,0,buffer.Length,idle.Token).ConfigureAwait(false);
                                idle.Token.ThrowIfCancellationRequested();
                                if(n==0)break;
                                offset+=n;
                                if(offset>max)throw new InvalidDataException("安装包超过大小限制");
                                output.Write(buffer,0,n);
                                int percent=length>0?(int)Math.Min(99,100*offset/length):0;
                                if(percent!=last)progress.Report(last=percent);
                            }
                        }
                        if(length>0 && offset!=length)throw new IOException("安装包下载不完整");
                        break;
                    }catch(Exception ex) when(attempt<3 && !timer.IsCancellationRequested &&
                        (ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is ObjectDisposedException)){
                        logger.Warning(ex,"[更新] 连接中断，准备第 {Retry} 次重试",attempt+1);
                        await Task.Delay(1000<<attempt,timer.Token).ConfigureAwait(false);
                    }
                }
                using(var hash=System.Security.Cryptography.SHA256.Create())
                using(var input=File.OpenRead(part)){
                    if(!string.Equals("sha256:"+BitConverter.ToString(hash.ComputeHash(input)).Replace("-",""),digest,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("安装包校验失败，已停止安装");
                }
                File.Move(part,path);
                progress.Report(100);
            }finally{if(File.Exists(part))File.Delete(part);}
        }
        public static async Task<bool> DownloadAndApplyAsync(GitHubReleaseInfo info,IProgress<int> progress,Func<bool> busy)
        {
            try
            {
                Failure="";
                var version=GitHubReleaseService.NormalizeTag(info.TagName);
                if(!Version.TryParse(version,out _)||info.DownloadUrl!="https://github.com/kaeru214-gua/Kira-Kira/releases/download/"+info.TagName+"/kirakira-Setup-"+version+".exe")throw new InvalidDataException("安装包地址与发布版本不符");
                var tempRoot=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"kirakiraUpdate",Guid.NewGuid().ToString("N"))).FullName;
                var setupPath=Path.Combine(tempRoot,"kirakira-Setup.exe");
                await Fetch(info.DownloadUrl,setupPath,info.Digest,progress);
                var session=CompressSession.Instance;
                if(busy() || session.IsPaused){File.Delete(setupPath);Failure="录制、导出、上传或暂停的压制任务尚未结束，请稍后更新";return false;}
                progress.Report(-1);
                await session.FinishCurrentForUpdate();
                if(busy() || VideoCompressService.IsRunning){
                    session.ReleaseUpdate();
                    File.Delete(setupPath);Failure="有任务正在进行，安装已推迟";return false;
                }
                var appDir = AppContext.BaseDirectory.TrimEnd('\\');
                var recorder = Pages.RootPage.Current?.Model.Recorder;
                UpdateBackup.Prepare(tempRoot,appDir,recorder);
                if(busy()){session.ReleaseUpdate();Failure="备份期间有新任务，已推迟更新";return false;}
                UpdateResume.Save(tempRoot,version);
                // ② 写批处理：等程序退出 → 静默安装 → 重启
                var bat = Path.Combine(tempRoot, "update.bat");
                File.WriteAllText(bat, BuildBatch(), Encoding.ASCII);

                var psi = new ProcessStartInfo
                {
                    FileName = bat,
                    Arguments = "\"" + setupPath + "\" \"" + appDir + "\" "+Process.GetCurrentProcess().Id,
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                Process.Start(psi);

                Application.Current.Shutdown();
                return true;
            }
            catch (Exception ex)
            {
                CompressSession.Instance.ReleaseUpdate();
                Failure=ex is System.Security.Cryptography.CryptographicException?"Windows 未能保护更新前的备份，请重新登录系统再试":
                    ex is InvalidDataException?ex.Message:
                    ex is OperationCanceledException || ex is ObjectDisposedException?"下载超时，请检查网络后重试":
                    ex is HttpRequestException?"无法下载安装包，请检查网络或打开发布页手动下载":
                    ex is IOException?"安装包写入失败或下载中断，请检查磁盘空间和网络":"无法启动安装，请查看更新日志";
                logger.Warning(ex, "[更新] 下载/安装失败");
                return false;
            }
        }

        private static string BuildBatch()=>@"@echo off
setlocal DisableDelayedExpansion
for /L %%i in (1,1,60) do (
 tasklist /FI ""PID eq %3"" /NH | findstr /C:"" %3 "" >nul || goto install
 timeout /t 1 /nobreak >nul
)
exit /b 1
:install
""%~1"" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /DIR=""%~2"" /LOG=""%~dp0install.log""
if errorlevel 1 goto failed
del /q ""%~1""
if not exist ""%~2\kirakira.WPF.exe"" goto failed
del /q ""%~dp0previous\kirakira.WPF.exe"" ""%~dp0previous\kirakira.WPF.exe.config"" ""%~dp0previous\*.dll"" 2>nul
set ""KIRAKIRA_RETURN=%~dp0resume.json""
start """" ""%~2\kirakira.WPF.exe""
exit /b 0
:failed
del /q ""%~dp0resume.json""
if not exist ""%~dp0previous\kirakira.WPF.exe"" goto log
""%SystemRoot%\System32\robocopy.exe"" ""%~dp0previous"" ""%~2"" kirakira.WPF.exe kirakira.WPF.exe.config *.dll /IS /IT /R:2 /W:1 /NP >> ""%~dp0rollback.log""
if errorlevel 8 goto log
set ""KIRAKIRA_ROLLBACK=1""
start """" ""%~2\kirakira.WPF.exe""
exit /b 1
:log
start """" notepad.exe ""%~dp0install.log""
exit /b 1
";
    }
}
