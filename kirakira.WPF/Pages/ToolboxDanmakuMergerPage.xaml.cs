using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using kirakira.ToolBox;
using kirakira.ToolBox.Tool.DanmakuMerger;
using kirakira.ToolBox.Tool.DanmakuStartTime;
using kirakira.WPF.Controls;
using kirakira.WPF.Models;
using Microsoft.WindowsAPICodePack.Dialogs;
using Serilog;
using WPFLocalizeExtension.Extensions;

#nullable enable
namespace kirakira.WPF.Pages
{
    /// <summary>
    /// Interaction logic for ToolboxDanmakuMergerPage.xaml
    /// </summary>
    public partial class ToolboxDanmakuMergerPage
    {
        private static readonly ILogger logger = Log.ForContext<ToolboxDanmakuMergerPage>();
        private static readonly string DesktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);

        private readonly ObservableCollection<DanmakuFileWithOffset> Files = new();

        public ToolboxDanmakuMergerPage()
        {
            this.InitializeComponent();
            this.Files.CollectionChanged += (_, __) => RunTool.IsEnabled = this.Files.Count >= 2;

            var cvs = (CollectionViewSource)this.FindResource("cvs");
            cvs.Source = this.Files;
        }

        private CancellationTokenSource? automatic;
        private string? pending;
        private void ChooseAuto(object sender,RoutedEventArgs e)
        {
            var picker=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Filter="弹幕文件|*.xml"};
            if(picker.ShowDialog()==true)AutoMerge(picker.FileNames);
        }
        private void AbortAuto(object sender,RoutedEventArgs e)
        {
            automatic?.Cancel();pending=null;
            if(automatic==null){Result.Text="已清空选择";Abort.Visibility=Visibility.Collapsed;}
        }
        private void DropAuto(object sender,DragEventArgs e)
        {
            e.Handled=true;
            if(e.Data.GetData(DataFormats.FileDrop) is string[] files)AutoMerge(files);
        }
        private async void AutoMerge(string[] files)
        {
            if(automatic!=null)return;
            var paths=files.Where(p=>File.Exists(p) && p.EndsWith(".xml",StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if(pending!=null && !paths.Contains(pending,StringComparer.OrdinalIgnoreCase))paths.Insert(0,pending);
            Progress.Value=0;
            if(paths.Count<2){
                pending=paths.FirstOrDefault();
                Result.Text=pending==null?"请选择 XML 文件":"已加入 "+Path.GetFileName(pending)+"，请继续添加";
                Abort.Visibility=pending==null?Visibility.Collapsed:Visibility.Visible;
                return;
            }
            pending=null;
            using var job=new CancellationTokenSource();
            automatic=job;
            Quick.IsEnabled=false;Advanced.IsEnabled=false;Abort.Visibility=Visibility.Visible;
            try{
                string folder=Path.GetDirectoryName(paths[0])!;
                string name=Path.GetFileNameWithoutExtension(paths[0])+"-弹幕合并";
                string output=Path.Combine(folder,name+".xml");
                for(int i=2;File.Exists(output);i++)output=Path.Combine(folder,name+"-"+i+".xml");
                var request=new DanmakuMergerRequest{Inputs=paths.ToArray(),Output=output,AlignOverlaps=true,TimestampOnly=true};
                Result.Text=$"正在读取 {paths.Count} 个弹幕文件…";
                var response=await Task.Run(()=>new DanmakuMergerHandler().Handle(request,job.Token,async fraction=>{
                    await Dispatcher.InvokeAsync(()=>{
                        Progress.Value=Math.Min(99,fraction*100);
                        Result.Text=(fraction<.5?"读取时间戳":"排序、去重并写入")+$"   {Progress.Value:0}%";
                    });
                }));
                if(response.Status==ResponseStatus.Cancelled){Result.Text="已取消";return;}
                if(response.Status!=ResponseStatus.OK)throw new IOException(response.ErrorMessage);
                Progress.Value=100;
                Result.Text=$"已合并 {paths.Count} 个文件，去除 {request.Removed} 条重复弹幕。保存至 "+output;
            }catch(OperationCanceledException){Result.Text="已取消";}
            catch(Exception ex){Result.Text="合并失败   "+ex.Message;}
            finally{automatic=null;Abort.Visibility=Visibility.Collapsed;Quick.IsEnabled=true;Advanced.IsEnabled=true;}
        }
        private void RemoveFile_Click(object sender, RoutedEventArgs e)
        {
            var b = (Button)sender;
            var f = (DanmakuFileWithOffset)b.DataContext;
            this.Files.Remove(f);

            this.CalculateOffsets();
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void DragDrop(object sender, DragEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            e.Handled=true;
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                    await this.AddFilesAsync(files.Where(x => x.EndsWith(".xml", StringComparison.InvariantCultureIgnoreCase)).ToArray());
                }
            }
            catch (Exception)
            { }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void AddFile_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            var d = new CommonOpenFileDialog
            {
                Title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Merge_OpenFileDialogTitle"),
                AllowNonFileSystemItems = false,
                EnsureFileExists = true,
                EnsurePathExists = true,
                EnsureValidNames = true,
                DefaultDirectory = DesktopPath,
                DefaultExtension = "xml",
                Multiselect = true,
            };

            d.Filters.Add(new CommonFileDialogFilter(LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Merge_XmlDanmakuFiles"), "*.xml"));

            if (d.ShowDialog() != CommonFileDialogResult.Ok)
                return;

            await this.AddFilesAsync(d.FileNames.ToArray());
        }

        private async Task AddFilesAsync(string[] paths)
        {
            // filter duplicate file paths
            var req = new DanmakuStartTimeRequest { Inputs = paths.Where(x => !this.Files.Any(f => f.Path == x)).ToArray() };
            var handler = new DanmakuStartTimeHandler();
            var resp = await handler.Handle(req, default, default).ConfigureAwait(true);

            if (resp.Status != ResponseStatus.OK || resp.Data is null)
                return;

            var toBeAdded = resp.Data.StartTimes.Select(x => new DanmakuFileWithOffset(x.Path) { StartTime = x.StartTime });
            foreach (var file in toBeAdded)
                this.Files.Add(file);

            _ = this.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)this.CalculateOffsets);
        }

        private void CalculateOffsets()
        {
            if (this.Files.Count == 0)
                return;

            var minTime = this.Files.Min(x => x.StartTime);

            foreach (var item in this.Files)
            {
                item.Offset = (int)(item.StartTime - minTime).TotalSeconds;
            }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void Merge_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            AutoFixProgressDialog? progressDialog = null;

            try
            {
                var inputPaths = this.Files.Distinct().OrderBy(x=>x.StartTime).ToArray();

                if (inputPaths.Length < 2)
                {
                    MessageBox.Show(LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Merge_Error_AtLeastTwo"),
                        LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Merge_Title"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                logger.Debug("合并弹幕文件 {Paths}", inputPaths);

                progressDialog = new AutoFixProgressDialog()
                {
                    CancelButtonVisibility = Visibility.Visible,
                    CancellationTokenSource = new CancellationTokenSource(),
                    Owner = Application.Current.MainWindow
                };
                var token = progressDialog.CancellationTokenSource.Token;
                var showTask = progressDialog.ShowAndDisableMinimizeToTrayAsync();

                string? outputPath;
                {
                    var fileDialog = new CommonSaveFileDialog()
                    {
                        Title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_AutoFix_SelectOutputDialog_Title"),
                        AlwaysAppendDefaultExtension = true,
                        AddToMostRecentlyUsedList = false,
                        DefaultExtension = "xml",
                        EnsurePathExists = true,
                        EnsureValidNames = true,
                        NavigateToShortcut = true,
                        OverwritePrompt = true,
                        InitialDirectory = Path.GetDirectoryName(inputPaths[0].Path),
                    };

                    fileDialog.Filters.Add(new CommonFileDialogFilter(LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_Merge_XmlDanmakuFiles"), "*.xml"));

                    if (fileDialog.ShowDialog() == CommonFileDialogResult.Ok)
                        outputPath = fileDialog.FileName;
                    else
                        return;
                }

                var req = new DanmakuMergerRequest
                {
                    Inputs = inputPaths.Select(x => x.Path).ToArray(),
                    AlignOverlaps = AlignOverlap.IsChecked == true,
                    Offsets = inputPaths.All(x => x.Offset == (int)(x.StartTime - inputPaths.Min(t=>t.StartTime)).TotalSeconds) ? null : inputPaths.Select(x => x.Offset).ToArray(),
                    Output = outputPath,
                };

                if(VideoClock.IsChecked==true)
                    req.VideoOffsets=await Task.Run(()=>Services.OverlapJoin.VideoOffsets(req.Inputs,token));
                var handler = new DanmakuMergerHandler();

                var resp = await Task.Run(() => handler.Handle(req, token, async p =>
                {
                    await this.Dispatcher.InvokeAsync(() =>
                    {
                        progressDialog.Progress = (int)(p * 98d);
                    });
                })).ConfigureAwait(true);

                logger.Debug("弹幕合并结果 {@Response}", resp);

                if (resp.Status is not ResponseStatus.Cancelled and not ResponseStatus.OK)
                {
                    logger.Warning(resp.Exception, "弹幕合并时发生错误 (@Status)", resp.Status);
                    await Task.Run(() => ShowErrorMessageBox(resp)).ConfigureAwait(true);
                }
                else if(resp.Status == ResponseStatus.OK)
                {
                    this.Files.Clear();
                }

                progressDialog.Hide();
                await showTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message);
                logger.Error(ex, "弹幕合并时发生未处理的错误");
            }
            finally
            {
                try
                {
                    _ = this.Dispatcher.BeginInvoke((Action)(() => progressDialog?.Hide()));
                    progressDialog?.CancellationTokenSource?.Cancel();
                }
                catch (Exception) { }
            }
        }

        private static void ShowErrorMessageBox<T>(CommandResponse<T> resp) where T : IResponseData
        {
            var title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_AutoFix_Error_Title");
            var type = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:Toolbox_AutoFix_Error_Type_" + resp.Status.ToString());
            MessageBox.Show($"{type}\n{resp.ErrorMessage}", title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
