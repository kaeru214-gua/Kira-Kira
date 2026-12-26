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

        internal static async Task Fetch(string url,string path,string digest,IProgress<int> progress)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(digest,"^sha256:[a-fA-F0-9]{64}$"))throw new InvalidDataException("缺少校验信息");
            var part=path+Guid.NewGuid().ToString("N")+".partial";
            try{
                using var client=new HttpClient();
                client.DefaultRequestHeaders.UserAgent.ParseAdd("kirakira/"+kirakiraVersion.FullSemVer);
                using var timer=new System.Threading.CancellationTokenSource(TimeSpan.FromHours(1));
                using var resp=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timer.Token).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                using var src=await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var hash=System.Security.Cryptography.SHA256.Create();
                long total=0,length=resp.Content.Headers.ContentLength.GetValueOrDefault();
                int last=-1,n;
                var b=new byte[81920];
                using(var output=File.Create(part)){
                    while((n=await src.ReadAsync(b,0,b.Length,timer.Token).ConfigureAwait(false))>0){
                        total+=n;
                        if(total>2147483648L)throw new InvalidDataException();
                        hash.TransformBlock(b,0,n,b,0);
                        output.Write(b,0,n);
                        var p=length>0?(int)(100*total/length):0;
                        if(last!=p)progress.Report(last=p);
                    }
                }
                hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                if(!string.Equals("sha256:"+BitConverter.ToString(hash.Hash).Replace("-",""),digest,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("校验失败");
                File.Move(part,path);
            }finally{if(File.Exists(part))File.Delete(part);}
        }
        public static async Task<bool> DownloadAndApplyAsync(GitHubReleaseInfo info,IProgress<int> progress,Func<bool> busy)
        {
            try
            {
                var version=GitHubReleaseService.NormalizeTag(info.TagName);
                if(!Version.TryParse(version,out _)||info.DownloadUrl!="https://github.com/kaeru214-gua/Kira-Kira/releases/download/"+info.TagName+"/kirakira-Setup-"+version+".exe")return false;
                var tempRoot=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"kirakiraUpdate",Guid.NewGuid().ToString("N"))).FullName;
                var setupPath=Path.Combine(tempRoot,"kirakira-Setup.exe");
                await Fetch(info.DownloadUrl,setupPath,info.Digest,progress);
                if(busy()){File.Delete(setupPath);return false;}
                // ② 写批处理：等程序退出 → 静默安装 → 重启
                var bat = Path.Combine(tempRoot, "update.bat");
                File.WriteAllText(bat, BuildBatch(), Encoding.ASCII);

                var appDir = AppContext.BaseDirectory.TrimEnd('\\');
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
start """" ""%~2\kirakira.WPF.exe""
exit /b 0
:failed
start """" notepad.exe ""%~dp0install.log""
exit /b 1
";
    }
}
