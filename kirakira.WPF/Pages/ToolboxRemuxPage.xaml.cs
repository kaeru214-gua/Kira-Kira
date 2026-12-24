using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CliWrap;
using CliWrap.Buffered;
using Microsoft.WindowsAPICodePack.Dialogs;
using Serilog;
using WPFLocalizeExtension.Extensions;

namespace kirakira.WPF.Pages
{
    /// <summary>
    /// Interaction logic for ToolboxRemuxPage.xaml
    /// </summary>
    public partial class ToolboxRemuxPage
    {
        private static readonly ILogger logger = Log.ForContext<ToolboxRemuxPage>();
        private static readonly string DesktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        private static readonly string FFmpegWorkingDirectory;
        private static readonly string FFmpegPath;

        static ToolboxRemuxPage()
        {
            FFmpegWorkingDirectory = Path.Combine(Path.GetDirectoryName(typeof(ToolboxRemuxPage).Assembly.Location), "lib");
            FFmpegPath = Path.Combine(FFmpegWorkingDirectory, "miniffmpeg");
        }

        public ToolboxRemuxPage()
        {
            this.InitializeComponent();
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void RemuxButton_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            try
            {
                ChooseFile.IsEnabled = false;
                RemuxStatus.Text = "";
                await this.RunAsync();
            }
            catch (Exception ex)
            {
                RemuxStatus.Text = "转封装失败，" + ex.Message;
                logger.Warning(ex, "转封装时发生未知错误");
            }
            finally
            {
                ChooseFile.IsEnabled = true;
                RemuxBusy.Visibility = Visibility.Collapsed;
            }
        }

        private async Task RunAsync()
        {
            string source, target;

            {

                var d = new CommonOpenFileDialog()
                {
                    Title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Remux_OpenFileTitle"),
                    AllowNonFileSystemItems = false,
                    DefaultDirectory = DesktopPath,
                    DefaultExtension = "flv",
                    EnsureFileExists = true,
                    EnsurePathExists = true,
                    EnsureValidNames = true,
                    Multiselect = false,
                };

                d.Filters.Add(new CommonFileDialogFilter("FLV", "*.flv"));

                if (d.ShowDialog() != CommonFileDialogResult.Ok)
                    return;

                source = d.FileName;
            }

            {
                var d = new CommonSaveFileDialog()
                {
                    Title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Remux_SaveFileTitle"),
                    AlwaysAppendDefaultExtension = true,
                    DefaultDirectory = DesktopPath,
                    DefaultExtension = "mp4",
                    EnsurePathExists = true,
                    EnsureValidNames = true,
                    InitialDirectory = Path.GetDirectoryName(source),
                    DefaultFileName = Path.GetFileNameWithoutExtension(source),
                };

                d.Filters.Add(new CommonFileDialogFilter("MP4", "*.mp4"));

                if (d.ShowDialog() != CommonFileDialogResult.Ok)
                    return;

                target = d.FileName;
            }

            logger.Debug("Remux starting, {Source}, {Target}", source, target);

            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                RemuxStatus.Text = "请选择与源文件不同的输出位置";
                return;
            }
            RemuxStatus.Text = "正在转封装  " + Path.GetFileName(source);
            RemuxBusy.Visibility = Visibility.Visible;
            var result = await Cli.Wrap(FFmpegPath)
                .WithValidation(CommandResultValidation.None)
                .WithWorkingDirectory(FFmpegWorkingDirectory)
                .WithArguments(new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", source, "-c", "copy", target })
                .ExecuteBufferedAsync();

            RemuxStatus.Text = result.ExitCode == 0 ? "已保存到  " + target : "转封装失败，请检查源文件和剩余磁盘空间";
            if (result.ExitCode != 0)
                logger.Warning("转封装失败，退出码 {Code}。stderr: {Stderr}", result.ExitCode, (result.StandardError ?? string.Empty).Trim());

            logger.Debug("Remux completed {@Result}", result);
        }
    }
}
