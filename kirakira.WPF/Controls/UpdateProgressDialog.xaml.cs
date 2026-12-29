using System;
using System.Threading.Tasks;
using System.Windows;
using kirakira.WPF.Pages;
using kirakira.WPF.Services;
using static kirakira.WPF.Services.SelfUpdater;

namespace kirakira.WPF.Controls
{
    public partial class UpdateProgressDialog
    {
        private bool running;

        public UpdateProgressDialog()
        {
            InitializeComponent();
            Closing += (_, args) => args.Cancel = running && !Dispatcher.HasShutdownStarted;
        }

        private static string FileSize(long bytes) => bytes >= 1048576
            ? $"{bytes / 1048576d:0.0} MB" : $"{bytes / 1024d:0.#} KB";

        internal void RenderProgress(UpdateProgress state)
        {
            StageText.Text = state.Stage switch
            {
                UpdateStage.Downloading => "正在下载安装包",
                UpdateStage.Retrying => $"连接中断，正在重试（{state.Retry}/3）",
                UpdateStage.Verifying => "下载完成，正在校验安装包",
                UpdateStage.Waiting => "等待当前文件压制完成后安装",
                UpdateStage.Installing => "正在备份设置，准备安装",
                _ => "正在连接下载服务器"
            };
            bool known = state.Stage == UpdateStage.Downloading && state.Total > 0;
            Meter.IsIndeterminate = !known;
            Meter.Value = known ? Math.Min(100, state.Received * 100d / state.Total) : 0;
            Percent.Text = known ? $"{Math.Floor(Meter.Value)}%" : "";
            Details.Text = known ? $"{FileSize(state.Received)} / {FileSize(state.Total)}"
                : state.Received > 0 ? $"已下载 {FileSize(state.Received)}" : "";
            Details.Visibility = Details.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        internal async Task<bool> RunAsync(GitHubReleaseInfo info, Func<bool> busy)
        {
            Owner = Application.Current.MainWindow;
            VersionLabel.Text = info.TagName;
            RenderProgress(new UpdateProgress(UpdateStage.Connecting));
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Opened += (_, __) => opened.TrySetResult(true);
            running = true;
            RootPage.Current?.ShowVideoSurface(false);
            try
            {
                var dialog = this.ShowAndDisableMinimizeToTrayAsync();
                if (await Task.WhenAny(opened.Task, dialog) == dialog) { await dialog; return false; }
                var progress = new Progress<UpdateProgress>(p => { if (running) RenderProgress(p); });
                bool ok = await DownloadAndApplyAsync(info, progress, busy);
                running = false;
                if (ok) return true; // Shutdown is already in progress.
                StageText.Text = "未能完成更新";
                Meter.Visibility = Percent.Visibility = Hint.Visibility = Visibility.Collapsed;
                Details.Text = SelfUpdater.Failure;
                Details.Visibility = Visibility.Visible;
                CloseButtonText = "关闭";
                await dialog;
                return false;
            }
            finally
            {
                running = false;
                if (!Dispatcher.HasShutdownStarted) RootPage.Current?.ShowVideoSurface(true);
            }
        }
    }
}
