using System;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class AboutPage
    {
        private GitHubReleaseInfo? _latest;

        public AboutPage()
        {
            this.InitializeComponent();
            this.CopyrightTextBlock.Text = $" © {DateTime.Now.Year} kirakira";
        }

        private static bool downloading;
        private static int checkedAtStartup;
        internal static async Task CheckAtStartup(kirakira.Core.IRecorder recorder)
        {
            if(System.Threading.Interlocked.Exchange(ref checkedAtStartup,1)!=0)return;
            try
            {
                var info=await GitHubReleaseService.GetLatestAsync();
                var host=Application.Current?.MainWindow;
                if(host==null || info==null || downloading ||
                   !GitHubReleaseService.IsNewer(info.TagName,kirakiraVersion.FullSemVer))return;
                bool BusyNow()=>VideoCompressService.IsRunning || recorder.Rooms.Any(r=>r.Recording);
                void Notify()
                {
                    if(!host.IsVisible || host.WindowState==WindowState.Minimized || !host.IsActive)
                    {
                        host.Activated+=OnActive;
                        return;
                    }
                    _=Prompt();
                }
                void OnActive(object s,EventArgs e)
                {
                    host.Activated-=OnActive;
                    host.Dispatcher.BeginInvoke(new Action(Notify));
                }
                async Task Prompt()
                {
                    if(downloading)return;
                    downloading=true;
                    try
                    {
                        var question=$"检测到新版本 {info.TagName}，当前版本为 {kirakiraVersion.FullSemVer}。\n\n确认后将下载安装并重启。请先完成上传等任务。\n\n现在更新吗？";
                        if(MessageBox.Show(host,question,"Kira Kira 更新",MessageBoxButton.OKCancel,MessageBoxImage.Information)!=MessageBoxResult.OK)return;
                        if(BusyNow()){MessageBox.Show(host,"录制或压制正在进行，请完成后到「关于」检查更新。");return;}
                        var title=host.Title;
                        try
                        {
                            var progress=new Progress<int>(p=>{if(downloading)host.Title=$"Kira Kira · 下载更新 {p}%";});
                            if(!await SelfUpdater.DownloadAndApplyAsync(info,progress,BusyNow))
                                MessageBox.Show(host,SelfUpdater.Failure);
                        }
                        finally{if(host.IsLoaded)host.Title=title;}
                    }
                    catch(Exception ex){Serilog.Log.Warning(ex,"启动更新失败");}
                    finally{downloading=false;}
                }
                Notify();
            }
            catch(Exception ex){Serilog.Log.Debug(ex,"跳过本次启动检查");}
        }
        private bool Busy()=> VideoCompressService.IsRunning || (DataContext as kirakira.Core.IRecorder)?.Rooms.Any(x=>x.Recording)==true;
        private async void CheckUpdate_Click(object sender,RoutedEventArgs e)
        {
            if(downloading)return;
            downloading=true;
            try{await CheckCore(sender,e);}finally{downloading=false;}
        }
        private async Task CheckCore(object sender, RoutedEventArgs e)
        {
            this.UpdateStatusText.Text = "正在检查更新...";
            var info = await GitHubReleaseService.GetLatestAsync();
            if (info == null)
            {
                this.UpdateStatusText.Text = "检查失败（网络或仓库不可用）";
                return;
            }
            this._latest = info;

            if (!GitHubReleaseService.IsNewer(info.TagName, kirakiraVersion.FullSemVer))
            {
                this.UpdateStatusText.Text = "已是最新版本（" + kirakiraVersion.FullSemVer + "）";
                return;
            }

            var body = string.IsNullOrWhiteSpace(info.Body) ? "" : info.Body;
            var r = MessageBox.Show(
                "发现新版本 " + info.TagName + "\n\n" + body + "\n\n是否立即下载并更新？",
                "检查更新", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (r != MessageBoxResult.Yes)
            {
                this.UpdateStatusText.Text = "发现新版本 " + info.TagName + "，点击查看更新内容";
                return;
            }

            if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            {
                this.UpdateStatusText.Text = "没有可下载的安装包，请手动到 Releases 更新";
                return;
            }

            this.UpdateStatusText.Text = "正在下载更新，请稍候...";
            if(Busy()){UpdateStatusText.Text="请等待录制和压制结束后再更新";return;}
            var ok = await SelfUpdater.DownloadAndApplyAsync(info,new Progress<int>(p=>UpdateStatusText.Text="下载安装包 "+p+"%"),Busy);
            if (!ok)
                this.UpdateStatusText.Text = SelfUpdater.Failure;
            // 成功时 SelfUpdater 已调用 Application.Shutdown，程序会直接退出
        }

        private void UpdateStatusText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (this._latest == null || string.IsNullOrWhiteSpace(this._latest.HtmlUrl)) return;
            try { Process.Start(new ProcessStartInfo(this._latest.HtmlUrl) { UseShellExecute = true }); }
            catch { }
        }
    }
}
