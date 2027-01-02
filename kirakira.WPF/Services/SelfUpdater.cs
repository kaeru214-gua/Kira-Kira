using System.Linq;
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>完整自更新：下载 Setup.exe → 独立进程等待退出并安装 → 自动重启。</summary>
    public static class SelfUpdater
    {
        private static readonly ILogger logger = Log.ForContext(typeof(SelfUpdater));

        internal static string Failure {get;private set;}="";
        public enum UpdateStage { Connecting, Downloading, Retrying, Verifying, Waiting, Installing }

        public readonly struct UpdateProgress
        {
            public UpdateStage Stage { get; }
            public long Received { get; }
            public long Total { get; }
            public int Retry { get; }

            internal UpdateProgress(UpdateStage stage, long received = 0, long total = 0, int retry = 0)
            {
                Stage = stage;
                Received = received;
                Total = total;
                Retry = retry;
            }
        }

        internal static async Task Fetch(string url,string path,string digest,IProgress<UpdateProgress> progress,long expectedSize)
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(2)};
            client.DefaultRequestHeaders.UserAgent.ParseAdd("kirakira/"+kirakiraVersion.FullSemVer);
            await FetchCore(client,url,path,digest,progress,expectedSize).ConfigureAwait(false);
        }

        internal static async Task FetchCore(HttpClient client,string url,string path,string digest,IProgress<UpdateProgress> progress,long expectedSize=0)
        {
            if(!GitHubReleaseService.ValidDigest(digest))throw new InvalidDataException("缺少安装包校验信息");
            var part=path+Guid.NewGuid().ToString("N")+".partial";
            const long max=2147483648L;
            try{
                using var timer=new System.Threading.CancellationTokenSource(TimeSpan.FromHours(1));
                var throttle=Stopwatch.StartNew();
                progress.Report(new UpdateProgress(UpdateStage.Connecting));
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
                        // The release asset also supplies a size when a proxy omits Content-Length.
                        if(length==0 && expectedSize>0)length=expectedSize;
                        if(length>max)throw new InvalidDataException("安装包超过大小限制");
                        progress.Report(new UpdateProgress(UpdateStage.Downloading,offset,length));
                        bool firstChunk=true;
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
                                if(firstChunk || throttle.ElapsedMilliseconds>=150 || offset==length){
                                    progress.Report(new UpdateProgress(UpdateStage.Downloading,offset,length));
                                    firstChunk=false;
                                    throttle.Restart();
                                }
                            }
                        }
                        if(length>0 && offset!=length)throw new IOException("安装包下载不完整");
                        break;
                    }catch(Exception ex) when(attempt<3 && !timer.IsCancellationRequested &&
                        (ex is IOException || ex is HttpRequestException || ex is OperationCanceledException || ex is ObjectDisposedException)){
                        logger.Warning(ex,"[更新] 连接中断，准备第 {Retry} 次重试",attempt+1);
                        progress.Report(new UpdateProgress(UpdateStage.Retrying,
                            File.Exists(part)?new FileInfo(part).Length:0,expectedSize,attempt+1));
                        await Task.Delay(1000<<attempt,timer.Token).ConfigureAwait(false);
                    }
                }
                progress.Report(new UpdateProgress(UpdateStage.Verifying));
                using(var hash=System.Security.Cryptography.SHA256.Create())
                using(var input=File.OpenRead(part)){
                    if(!string.Equals("sha256:"+BitConverter.ToString(hash.ComputeHash(input)).Replace("-",""),digest,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("安装包校验失败，已停止安装");
                }
                File.Move(part,path);
            }finally{if(File.Exists(part))File.Delete(part);}
        }
        public static async Task<bool> DownloadAndApplyAsync(GitHubReleaseInfo info,IProgress<UpdateProgress> progress,Func<bool> busy)
        {
            try
            {
                Failure="";
                var version=GitHubReleaseService.NormalizeTag(info.TagName);
                if(!Version.TryParse(version,out _)||info.DownloadUrl!="https://github.com/kaeru214-gua/Kira-Kira/releases/download/"+info.TagName+"/kirakira-Setup-"+version+".exe")throw new InvalidDataException("安装包地址与发布版本不符");
                foreach(var disk in new[]{Path.GetTempPath(),AppContext.BaseDirectory}.Select(x=>new DriveInfo(Path.GetPathRoot(x)))){
                    if(disk.DriveType==DriveType.Fixed && disk.AvailableFreeSpace<Math.Max(0L,info.DownloadSize)+128L*1024*1024){
                        Failure="更新空间不足，请释放 "+disk.Name+" 的空间后重试。";return false;
                    }
                }
                var tempRoot=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"kirakiraUpdate",Guid.NewGuid().ToString("N"))).FullName;
                var setupPath=Path.Combine(tempRoot,"kirakira-Setup.exe");
                await Fetch(info.DownloadUrl,setupPath,info.Digest,progress,info.DownloadSize);
                var issues=await Task.Run(()=>UpdateBackup.CheckWork(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName)));
                if(issues.Length>0&&MessageBox.Show(Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsActive)??Application.Current.MainWindow,
                    "以下文件无法读取或版本不兼容，可能影响恢复工程或判断重复投稿。\n"+issues+"\n原文件会保留，建议先备份。是否仍要安装？",
                    "更新前检查",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes){
                    File.Delete(setupPath);Failure="已暂停更新，请先备份并检查草稿或投稿记录。";return false;
                }
                var session=CompressSession.Instance;
                if(busy() || session.IsPaused){File.Delete(setupPath);Failure="录制、导出、上传或暂停的压制任务尚未结束，请稍后更新";return false;}
                if(VideoCompressService.IsRunning)
                    progress.Report(new UpdateProgress(UpdateStage.Waiting));
                await session.FinishCurrentForUpdate();
                if(busy() || VideoCompressService.IsRunning){
                    session.ReleaseUpdate();
                    File.Delete(setupPath);Failure="有任务正在进行，安装已推迟";return false;
                }
                progress.Report(new UpdateProgress(UpdateStage.Installing));
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                var appDir = AppContext.BaseDirectory.TrimEnd('\\');
                var recorder = Pages.RootPage.Current?.Model.Recorder;
                UpdateBackup.Prepare(tempRoot,appDir,recorder);
                if(busy()){session.ReleaseUpdate();Failure="备份期间有新任务，已推迟更新";return false;}
                UpdateResume.Save(tempRoot,version);
                const string resource = "KiraKira.UpdateHost.exe";
                var helper = Path.Combine(tempRoot, resource);
                using (var source = typeof(SelfUpdater).Assembly.GetManifestResourceStream(resource)
                    ?? throw new InvalidDataException("未找到更新组件，请使用安装包更新"))
                using (var output = File.Open(helper, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    source.CopyTo(output);

                using (var current = Process.GetCurrentProcess())
                {
                    string args = string.Format(CultureInfo.InvariantCulture, "\"{0}\" {1} {2} {3}",
                        appDir, current.Id, current.StartTime.ToUniversalTime().Ticks, info.Digest);
                    using var updater = Process.Start(new ProcessStartInfo(helper, args)
                    {
                        WorkingDirectory = tempRoot,
                        UseShellExecute = false
                    }) ?? throw new IOException("无法启动更新组件");
                }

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
    }
}
