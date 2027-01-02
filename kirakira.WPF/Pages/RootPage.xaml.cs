using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using kirakira;
using kirakira.Core;
using kirakira.Core.Config;
using kirakira.DependencyInjection;
using kirakira.WPF.Controls;
using kirakira.WPF.Models;
using kirakira.WPF.Services;
using Microsoft.Extensions.DependencyInjection;
using ModernWpf;
using ModernWpf.Controls;
using ModernWpf.Media.Animation;
using Serilog;
using Path = System.IO.Path;

#nullable enable
namespace kirakira.WPF.Pages
{
    /// <summary>
    /// Interaction logic for RootPage.xaml
    /// </summary>
    public partial class RootPage : UserControl
    {
        private static readonly ILogger logger = Log.ForContext<RootPage>();

        internal static string? CommandArgumentRecorderPath = null;
        internal static bool CommandArgumentFirstRun = false;
        internal static bool CommandArgumentAskPath = false;
        internal static bool CommandArgumentHide = false;

        private readonly Dictionary<string, Type> PageMap = new Dictionary<string, Type>();
        private readonly Dictionary<string, object> pageCache = new Dictionary<string, object>();
        private static readonly Dictionary<string, string> ToolPageTitles = new Dictionary<string, string>
        {
            ["ToolboxAutoFixPage"] = "录播修复",
            ["ToolboxDanmakuMergerPage"] = "弹幕合并",
            ["ToolboxDanmakuConvertPage"] = "弹幕转换",
            ["ToolboxSongsPage"] = "歌舞切片",
            ["ToolboxCompressPage"] = "视频压制",
            ["ToolboxRemuxPage"] = "转封装",
        };
        private readonly System.Collections.Generic.HashSet<Guid> subscribedRooms = new System.Collections.Generic.HashSet<Guid>();
        private readonly WorkDirectoryLoader workDirectoryLoader = new WorkDirectoryLoader();
        private readonly DispatcherTimer statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        private DispatcherTimer? localUploadTimer;
        private string localUploadWork = "";

        internal static IServiceProvider? ServiceProvider { get; private set; }
        internal static RootPage? Current { get; private set; }        private ServiceProvider serviceProvider = null!;
        internal RootModel Model { get; private set; }

        internal static Action? SwitchToSettingsPage { get; private set; }

        public RootPage()
        {
            void AddType(Type t) => this.PageMap.Add(t.Name, t);
            AddType(typeof(VideoFeedPage));
            AddType(typeof(RoomListPage));
            AddType(typeof(PlaybackPage));
            AddType(typeof(SchedulePage));
            AddType(typeof(DynamicsPage));
            AddType(typeof(SettingsPage));
            AddType(typeof(LogPage));
            AddType(typeof(AboutPage));
            AddType(typeof(AnnouncementPage));
            AddType(typeof(ToolboxAutoFixPage));
            AddType(typeof(ToolboxDanmakuMergerPage));
            AddType(typeof(ToolboxDanmakuConvertPage));
            AddType(typeof(ToolboxCompressPage));
            AddType(typeof(ToolboxSongsPage));
            AddType(typeof(ToolboxRemuxPage));
            AddType(typeof(ToolboxHomePage));
            // SkinPage is disabled for 2.0.
            AddType(typeof(UserPage));

            Current = this;

            this.Model = new RootModel();
            this.DataContext = this.Model;

            this.InitializeComponent();

            CompressSession.Instance.TaskCompleted += (s, e) =>
            {
                if(SongCut.Performance(e.InputPath,e.SubtitlePath)) return;
                UploadHistoryStore.Record(e.InputPath,r=>{
                    if(File.Exists(e.OutputFile))r.OutputFolder=Path.GetDirectoryName(Path.GetFullPath(e.OutputFile))??"";
                    r.Compression=string.IsNullOrEmpty(e.SubtitlePath)?
                    (r.Compression.Contains("弹幕版")?"纯净版、弹幕版已压制":"纯净版已压制"):
                    (r.Compression.Contains("纯净版")?"纯净版、弹幕版已压制":"弹幕版已压制");
                });
                var work = RecordingModeSettings.RecordingDirectory ?? this.localUploadWork;
                if (!string.IsNullOrWhiteSpace(work))
                    _ = Task.Run(async () => {
                        if (!BiliUploadSettings.AutoUploadEnabled)
                            await FinishRecordingAsync(e.InputPath).ConfigureAwait(false);
                        else await this.AutoUploadLocalAsync(work, TimeSpan.Zero).ConfigureAwait(false);
                    });
            };
            CompressSession.Instance.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(CompressSession.IsBusy) && !CompressSession.Instance.IsBusy
                    && !string.IsNullOrWhiteSpace(this.localUploadWork))
                {
                    _ = Task.Run(() => this.AutoUploadLocalAsync(this.localUploadWork, TimeSpan.FromMinutes(1)));
                }
            };

            var mw = Application.Current.MainWindow as NewMainWindow;
            if (mw is not null)
                mw.NativeBeforeWindowClose += this.RootPage_NativeBeforeWindowClose;

            Loaded += this.RootPage_Loaded;
            var themeClock=new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromSeconds(30) };
            themeClock.Tick+=(_,__)=>CheckThemePeriod();
            Loaded+=(_,__)=>{CheckThemePeriod();themeClock.Start();};
            Unloaded+=(_,__)=>{themeClock.Stop();ExitPlayerScreen();};
            Loaded += (s, e) =>
            {
                this.StartStatusTimer();
                this.AnimateShellIn();
                this.ApplyAppearance();
                this.ScheduleUiSnapshot();
            };
            Unloaded += (s, e) => this.statusTimer.Stop();
            kirakira.WPF.Services.AppearanceManager.Changed += (s, e) => this.ApplyAppearance();

            this.UpdateUserIcon();

            try
            {
                var appearance = kirakira.WPF.Services.AppearanceManager.Current;
                if (!string.IsNullOrWhiteSpace(appearance.BackgroundImagePath) &&
                    File.Exists(appearance.BackgroundImagePath))
                    _ = BackgroundImageService.GetAsync(appearance.BackgroundImagePath);
            }
            catch { }

            SwitchToSettingsPage = () => this.NavigateToPage("SettingsPage");
        }

        private bool? lastDarkPeriod;
        internal static bool DarkPeriod(int hour)=>hour<7 || hour>=19;
        internal void CheckThemePeriod()
        {
            if(!AppearanceManager.Current.ScheduledDarkMode){lastDarkPeriod=null;return;}
            var night=DarkPeriod(DateTime.Now.Hour);
            if(lastDarkPeriod==night)return;
            lastDarkPeriod=night;
            if(night!=AppearanceManager.Current.DarkMode)AppearanceManager.SetDarkMode(night);
        }

        private static void CloseMainWindowWithoutConfirm()
        {
            if (Application.Current?.MainWindow is NewMainWindow window)
                window.CloseWithoutConfirmAction();
        }

        private void RootPage_NativeBeforeWindowClose(object sender, EventArgs e)
        {
            if (MainFrame.Content is VideoFeedPage feed) feed.ExitVideo();
            this.statusTimer.Stop();
            localUploadTimer?.Stop();
            PlaybackPage.ForgetPreviews();
            this.Model.Dispose();
            Maintenance.Finish();
            SingleInstance.Cleanup();
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void RootPage_Loaded(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            try
            {
                if (Application.Current.MainWindow is NewMainWindow mainWindow)
                {
                    // 首次配置/选择工作目录期间置顶，避免被 Visual Studio 等窗口挡住。
                    mainWindow.Topmost = true;
                    mainWindow.Activate();
                }
            }
            catch (Exception) { }

            if(Window.GetWindow(this) is NewMainWindow splash && splash.Opening.IsVisible)
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            if (CommandArgumentFirstRun)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(1000);
                    _ = this.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() =>
                    {
                        MessageBox.Show(Window.GetWindow(this), @"kirakira 安装成功 
之后再运行请使用桌面或开始菜单里的快捷方式。
如需卸载 可在系统设置里操作。

kirakira Installed!
Please use the shortcut on the desktop or
in the start menu to launch.
You can uninstall me in system settings.", "安装成功 Installed", MessageBoxButton.OK, MessageBoxImage.Information);
                    }));
                });
            }

            var pathInfo = this.workDirectoryLoader.Read();
            // 工作目录尚未配置 且 没有从命令行传入路径 => 首次使用
            var firstUse = string.IsNullOrWhiteSpace(pathInfo.Path)
                           && string.IsNullOrWhiteSpace(CommandArgumentRecorderPath);
            var first_time = true;
            var from_argument = false;
            var error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.None;
            string path;

            while (true)
            {
                try
                {
                    if (first_time)
                    {
                        try
                        {
                            first_time = false;

                            if (!string.IsNullOrWhiteSpace(CommandArgumentRecorderPath))
                            {
                                logger.Debug("Using path from command argument");
                                path = Path.GetFullPath(CommandArgumentRecorderPath);
                                from_argument = true;
                            }
                            else if (!CommandArgumentAskPath && firstUse)
                            {
                                path = RecordingModeSettings.ViewingDirectory;
                                Directory.CreateDirectory(path);
                                pathInfo.SkipAsking = true;
                            }
                            else if (!CommandArgumentAskPath)
                            {
                                logger.Debug("Using path from path.json file");
                                path = pathInfo.Path;
                                if (!Directory.Exists(path))
                                {
                                    error=WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.PathDoesNotExist;
                                    continue;
                                }
                                var previous = WorkDirectoryLoader.RoomCount(path)<=0 ? this.workDirectoryLoader.PreviousProfile(path) : null;
                                if (previous!=null && previous!=pathInfo.DeclinedProfile)
                                {
                                    (Window.GetWindow(this) as NewMainWindow)?.Opening.End();
                                    var result=MessageBox.Show(Window.GetWindow(this),
                                        $"当前配置没有可用的直播间列表。在以下目录找到了 {WorkDirectoryLoader.RoomCount(previous)} 个直播间。\n\n{previous}\n\n要切回这份配置吗？不会合并或删除任何房间。",
                                        "找回直播间",MessageBoxButton.YesNo,MessageBoxImage.Question);
                                    if(result==MessageBoxResult.Yes){path=previous;pathInfo.DeclinedProfile=null;}
                                    else pathInfo.DeclinedProfile=previous;
                                }
                            }
                            else
                            {
                                continue;
                            }
                        }
                        catch (Exception ex)
                        {
                            logger.Warning(ex, "无法打开初始工作目录");
                            error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.UnknownError;
                            continue;
                        }
                    }
                    else
                    {
                        var lastdir = pathInfo.Path;

                        (Window.GetWindow(this) as NewMainWindow)?.Opening.End();
                        var dialog = new WorkDirectorySelectorDialog
                        {
                            Error = error,
                            Path = lastdir,
                            SkipAsking = pathInfo.SkipAsking,
                            Owner = Application.Current.MainWindow
                        };
                        var dialogResult = await dialog.ShowAndDisableMinimizeToTrayAsync();
                        switch (dialogResult)
                        {
                            case ContentDialogResult.Primary:
                                logger.Debug("Confirm path selected");
                                break;
                            case ContentDialogResult.Secondary:
                                logger.Debug("Toolbox mode selected");
                                if (Application.Current.MainWindow is NewMainWindow toolboxWindow)
                                    toolboxWindow.Topmost = false;
                                return;
                            case ContentDialogResult.None:
                            default:
                                logger.Debug("Exit selected");
                                CloseMainWindowWithoutConfirm();
                                return;
                        }

                        pathInfo.SkipAsking = dialog.SkipAsking;

                        try
                        { path = Path.GetFullPath(dialog.Path); }
                        catch (Exception)
                        {
                            error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.PathNotSupported;
                            continue;
                        }
                    }

                    var configFilePath = Path.Combine(path, "config.json");

                    if (!Directory.Exists(path))
                    {
                        error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.PathDoesNotExist;
                        continue;
                    }
                    else if (!Directory.EnumerateFiles(path).Any(x => Path.GetFileName(x) != "desktop.ini") || path == RecordingModeSettings.ViewingDirectory)
                    {
                    }
                    else if (!File.Exists(configFilePath) && !File.Exists(Path.Combine(path,"config.backup.json")))
                    {
                        error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.PathContainsFiles;
                        continue;
                    }

                    var config = WorkDirectoryLoader.LoadProfile(path, count =>
                    {
                        (Window.GetWindow(this) as NewMainWindow)?.Opening.End();
                        return MessageBox.Show(Window.GetWindow(this),
                            $"当前配置缺失或无法读取。发现一份备份，包含 {count} 个直播间。\n\n{path}\n\n是否从这份备份恢复？",
                            "恢复直播间配置",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
                    });
                    if (config is null)
                    {
                        error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.FailedToLoadConfig;
                        continue;
                    }
                    RecordingModeSettings.Initialize(config, path);

                    if (!SingleInstance.CheckMutex(path))
                    {
                        CloseMainWindowWithoutConfirm();
                        return;
                    }

                    if (!from_argument)
                    {
                        pathInfo.Path=path;
                        this.workDirectoryLoader.Write(pathInfo);
                    }
                    this.serviceProvider = this.BuildServiceProvider(config, logger);
                    ServiceProvider = this.serviceProvider;
                    var recorder = this.serviceProvider.GetRequiredService<IRecorder>();

                    this.Model.Recorder = recorder;
                    Maintenance.Begin(path);
                    // A cleared app profile can leave the old installation's tutorial flag behind.
                    bool onboarding = firstUse || AnnouncementState.ShouldShowTutorial() ||
                        (!from_argument && !RecordingModeSettings.HasSavedMode &&
                         string.Equals(path, RecordingModeSettings.ViewingDirectory, StringComparison.OrdinalIgnoreCase));
                    if (onboarding)
                    {
                        var host=Application.Current.MainWindow;
                        (host as NewMainWindow)?.Opening.End();
                        host.Topmost=false;
                        host.Show();
                        host.WindowState=WindowState.Normal;
                                if (UserSessionStore.Load() == null)
                                {
                                    var login = new Window
                                    {
                                        Owner = Application.Current.MainWindow,
                                        Title = "登录 kirakira",
                                        Width = 460, Height = 570,
                                        ResizeMode = ResizeMode.NoResize,
                                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                                        Background = (Brush)this.FindResource("MacCardBrush"),
                                        Content = new UserPage(true)
                                    };
                                    if(login.ShowDialog()!=true || UserSessionStore.Load()==null){CloseMainWindowWithoutConfirm();return;}
                                }

                        var guide=new kirakira.WPF.Controls.TutorialDialog(true){Owner=host};
                        guide.ShowDialog();
                        if(host.Dispatcher.HasShutdownStarted || !host.IsVisible)return;
                        // Updating an existing profile must never reset its recording preference.
                        if(!RecordingModeSettings.HasSavedMode)
                        {
                            while(true)
                            {
                                var mode=new kirakira.WPF.Controls.FirstModeDialog {Owner=host};
                                if(mode.ShowDialog()!=true){CloseMainWindowWithoutConfirm();return;}
                                try
                                {
                                    RecordingModeSettings.SetMode(recorder,mode.Folder!=null,mode.Folder);
                                    break;
                                }
                                catch(Exception ex){MessageBox.Show(host,"无法保存选择，请重试。\n"+ex.Message,"选择使用模式");}
                            }
                        }
                        AnnouncementState.MarkTutorialShown();
                    }
                    RecordingModeSettings.ApplyTo(recorder);
                    if (!CommandArgumentHide && RecordingModeSettings.AutoRecordEnabled && MaterialSettings.Enabled &&
                        !MaterialSettings.Separate(MaterialSettings.ArchiveRoot, RecordingModeSettings.RecordingDirectory))
                        MaterialSettings.Choose(RecordingModeSettings.RecordingDirectory);
                    ((System.Collections.Specialized.INotifyCollectionChanged)recorder.Rooms).CollectionChanged += (s, e) =>
                    {
                        if (e.NewItems == null) return;
                        foreach (IRoom added in e.NewItems)
                            added.RoomConfig.AutoRecord = RecordingModeSettings.Monitor(added.RoomConfig.RoomId);
                    };
                    this.DockHome.IsEnabled = true;
                    this.DockPlayback.IsEnabled = true;
                    this.DockSettings.IsEnabled = true;
                    if (Application.Current.MainWindow is NewMainWindow mainWindow)
                    {
                        mainWindow.Topmost = false;
                        mainWindow.HideToTray = false;
                    }
                    NetworkChangeDetector.Enable();

                    recorder.StreamStarted += (sender, room) =>
                    {
                        if (!recorder.Config.Global.WpfNotifyStreamStart)
                            return;

                        _ = StreamStartedNotification.ShowAsync(room);
                    };

                    // 录制文件写入结束 → 自动转封装
                    recorder.RecordFileClosed += this.Recorder_RecordFileClosed;

                    // 裁剪结束 → 转封装为 MP4（用 HashSet 去重订阅）
                    void SubscribeClip(IRoom r)
                    {
                        lock (this.subscribedRooms)
                        {
                            if (this.subscribedRooms.Add(r.ObjectId))
                            {
                                r.ClipEnded += this.Room_ClipEnded;
                                r.PropertyChanged += this.Room_PropertyChanged;
                                logger.Debug("[{RoomId}] 已订阅 ClipEnded", r.RoomConfig.RoomId);
                            }
                        }
                    }

                    recorder.StreamStarted += (s, r) => SubscribeClip(r);
                    foreach (var r in recorder.Rooms)
                        SubscribeClip(r);

                    var resume=UpdateResume.Take(GitHubReleaseService.NormalizeTag(kirakiraVersion.FullSemVer));
                    _ = Task.Run(async () =>
                    {
                        await Task.Yield();
                        _ = this.Dispatcher.BeginInvoke(DispatcherPriority.Normal, method: new Action(async () =>
                        {
                            this.NavigateToPage("RoomListPage");
                            if (Window.GetWindow(this) is NewMainWindow owner)
                            {
                                if (!owner.Opening.Finished.IsCompleted)
                                    owner.Opening.Ready = () => MainFrame.Content is RoomListPage;
                                await owner.Opening.Finished;
                                if (!owner.IsVisible && !CommandArgumentHide) return;
                            }
                            if(onboarding && !CommandArgumentHide && UserSessionStore.Load() is UserSession session)
                                new kirakira.WPF.Controls.FollowImport(recorder,session){Owner=Application.Current.MainWindow}.ShowDialog();
                            if (!onboarding && !CommandArgumentHide)
                            {
                                await this.ShowUpdateNoticeOnceAsync();
                            }

                            if (CommandArgumentHide)
                                Application.Current.MainWindow.WindowState = WindowState.Minimized;
                            RestoreWorkspace(resume);
                            if(!CommandArgumentHide && Maintenance.LastExit.Length>0 &&
                                System.Windows.MessageBox.Show(Maintenance.LastExit+"\n现在打开任务中心？","上次运行",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                                NavigateToPage("ToolboxHomePage");
                            await AboutPage.CheckAtStartup(recorder);
                        }));
                    });

                    this.UpdateUserIcon();

                    // 启动后恢复上次未完成的压制任务，并补合并最近断流分段。
                    if (Environment.GetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS")=="1") break;
                    await Dispatcher.InvokeAsync(()=>CompressSession.Instance.RestorePending(resume));
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(8000).ConfigureAwait(false);
                        await this.RecoverExistingSegmentsAsync().ConfigureAwait(false);
                    });
                    break;
                }
                catch (Exception ex)
                {
                    error = WorkDirectorySelectorDialog.WorkDirectorySelectorDialogError.UnknownError;
                    logger.Warning(ex, "选择工作目录时发生了未知错误");
                    continue;
                }
            }
        }

        /// <summary>新版本第一次启动时弹一次更新提示（每个版本只弹一次，记录在 AnnouncementState.json）。</summary>
        private async Task ShowUpdateNoticeOnceAsync()
        {
            try
            {
                if (!AnnouncementState.ShouldShowCurrentVersion()) return;

                await Task.Delay(300);

                var dialog = new UpdateNoticeDialog
                {
                    Owner = Application.Current.MainWindow,
                };
                await dialog.ShowAndDisableMinimizeToTrayAsync();

                // 弹完才记；中途关掉程序不会误记为已弹
                AnnouncementState.MarkCurrentVersionShown();
                logger.Information("[公告] 已展示 {Version} 更新提示", AnnouncementContent.Version);
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "[公告] 弹出更新提示失败");
            }
        }

        private ServiceProvider BuildServiceProvider(Core.Config.V3.ConfigV3 config, ILogger logger) => new ServiceCollection()
            .AddSingleton(logger)
            .AddRecorderConfig(config)
            .AddFlv()
            .AddRecorder()
            .BuildServiceProvider();

        // ============================================================
        // Dock 导航 / 窗口行为
        // ============================================================

        private void DockIcon_Activated(object? sender, EventArgs e)
        {
            if (sender == this.DockUser)
            {
                this.OpenAccount(UserPage.ViewMode.Profile);
                return;
            }
            if (sender == this.DockPlayback && this.MainFrame.Content is PlaybackPage live)
            {
                live.ShowMonitor();
                return;
            }
            if (sender is DockIcon { Tag: string tag })
                this.NavigateToPage(tag);
        }

        internal void SaveWorkspace(UpdateResume state)
        {
            var tag=MainFrame.Content?.GetType().Name;
            if(tag=="AboutPage" || tag=="SettingsPage")
                tag=history.FirstOrDefault(x=>x!="AboutPage" && x!="SettingsPage")??tag;
            state.Page=tag;
            if(pageCache.TryGetValue(nameof(ToolboxAutoFixPage),out var page) && page is ToolboxAutoFixPage fix)
                fix.SaveWorkspace(state);
        }

        private void RestoreWorkspace(UpdateResume? state)
        {
            if(state==null)return;
            try{
                if(state.Sources?.Length>0){
                    if(!pageCache.TryGetValue(nameof(ToolboxAutoFixPage),out var page)){
                        page=new ToolboxAutoFixPage();
                        pageCache[nameof(ToolboxAutoFixPage)]=page;
                    }
                    ((ToolboxAutoFixPage)page).RestoreWorkspace(state);
                }
                if(!string.IsNullOrEmpty(state.Page) && PageMap.ContainsKey(state.Page) && state.Page!="PlaybackPage")
                    NavigateToPage(state.Page);
            }catch(Exception ex){logger.Warning(ex,"[更新] 恢复页面失败");}
        }

        internal void OpenTasksByKey(){
            if(MainFrame.Content is PlaybackPage || expandedPlayer!=null || !IsEnabled ||
                System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase)return;
            NavigateToPage("ToolboxHomePage");
        }
        internal void NavigateToPage(string tag)
        {
            if (!this.PageMap.TryGetValue(tag, out var pageType))
            {
                logger.Debug("[导航] 未知页面 {Tag}", tag);
                return;
            }

            if (this.MainFrame.Content?.GetType() == pageType)
            {
                if (this.MainFrame.Content is VideoFeedPage feed) feed.BackToTop();
                this.UpdateDockActive(tag);
                return;
            }

            try
            {
                ExitPlayerScreen();
                if (this.MainFrame.Content is PlaybackPage oldPlayback)
                    oldPlayback.SetPlayerVisible(false);

                if (!this.pageCache.TryGetValue(tag, out var page))
                {
                    page = Activator.CreateInstance(pageType);
                    if (page != null && tag != "PlaybackPage")
                        this.pageCache[tag] = page;
                }
                if (page == null) return;

                // 使用 Frame 自带导航承载缓存页面，不做手动 Content 交换。
                if (ScrollOf(MainFrame.Content) is ScrollViewer oldScroll) savedScroll[oldScroll]=oldScroll.VerticalOffset;
                var previous = this.MainFrame.Content?.GetType().Name;
                if (!this.returning && previous != null && this.PageMap.ContainsKey(previous))
                {
                    this.history.Push(previous);
                    this.BackButton.IsEnabled = true;
                }
                this.MainFrame.Navigate(page);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[导航] 打开页面 {Tag} 失败", tag);
            }
        }

        readonly System.Collections.Generic.Dictionary<ScrollViewer,double> savedScroll=new();
        static ScrollViewer? ScrollOf(object page)=>page switch {
            RoomListPage rooms=>rooms.HomeScroll, ToolboxHomePage tools=>tools.ToolsScroll,
            SettingsPage settings=>settings.GeneralScroll, _=>null
        };

        private void ShowPage(object page)
        {
            this.UpdateDockActive(page.GetType().Name);
            this.ApplyContentSheetLayout(page);
            if(ScrollOf(page) is ScrollViewer scroll && savedScroll.TryGetValue(scroll,out var offset))
                Dispatcher.InvokeAsync(()=>{if(MainFrame.Content==page)scroll.ScrollToVerticalOffset(offset);},System.Windows.Threading.DispatcherPriority.Loaded);
        }

        /// <summary>
        /// 显示对话框时隐藏原生视频表面。
        /// </summary>
        internal void SetDialogOverlayMode(bool dialogOpen)
        {
            ShowVideoSurface(!dialogOpen);
            if (this.MainFrame.Content is UserPage account)
                account.SpaceHost.Visibility = dialogOpen ? Visibility.Hidden : Visibility.Visible;
        }

        private string? pendingVideo;
        private bool openedFromOtherPage;
        internal void OpenVideo(string bvid)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(bvid, "^BV[a-zA-Z0-9]{10}$")) return;
            pendingVideo = bvid;
            openedFromOtherPage = true;
            NavigateToPage("VideoFeedPage");
        }

        internal void OpenPlayback(IRoom room)
        {
            logger.Debug("[导航] 打开实时播放，直播间 {RoomId}", room.RoomConfig.RoomId);
            PlaybackPage.RequestRoom(room);
            this.NavigateToPage("PlaybackPage");
        }

        private void UpdateDockActive(string? tag = null)
        {
            tag ??= this.MainFrame.Content?.GetType().Name;

            this.LiveTab.IsChecked = tag == "RoomListPage";
            this.UploadsTab.IsChecked = tag == "VideoFeedPage";
            this.DockHome.IsActive = tag == "VideoFeedPage" || tag == "RoomListPage";
            this.DockPlayback.IsActive = tag == "PlaybackPage";
            this.DockSchedule.IsActive = tag == "SchedulePage";
            this.DockToolbox.IsActive = tag == "ToolboxHomePage" || (tag?.StartsWith("Toolbox", StringComparison.Ordinal) ?? false);
            this.DockUser.IsActive = tag == "UserPage";
            this.DockSettings.IsActive = tag == "SettingsPage";
            this.DockDynamics.IsActive = tag == "DynamicsPage";
            this.SectionTitle.Text = new[] { this.DockHome, this.DockPlayback, this.DockSchedule,
                this.DockDynamics, this.DockToolbox, this.DockUser, this.DockSettings }
                .FirstOrDefault(item => item.IsActive)?.Label ?? string.Empty;

            this.ChannelTabs.Visibility = this.DockHome.IsActive ? Visibility.Visible : Visibility.Collapsed;
            DynamicTabs.Visibility = tag == "DynamicsPage" ? Visibility.Visible : Visibility.Collapsed;
            if (tag == "VideoFeedPage") UpdateFeedTabs();
            this.SectionTitle.Visibility = this.DockHome.IsActive || tag == "DynamicsPage" || tag == "UserPage" ? Visibility.Collapsed : Visibility.Visible;
            if (tag == "UserPage" && this.MainFrame.Content is UserPage user)
                this.SectionTitle.Text = user.SectionTitle;
            if (tag != null && ToolPageTitles.TryGetValue(tag, out var toolTitle))
            {
                this.ToolPageHeader.Visibility = Visibility.Visible;
                this.ToolPageTitleText.Text = toolTitle;
            }
            else
            {
                this.ToolPageHeader.Visibility = Visibility.Collapsed;
            }
        }

        private void ToolPageBack_Click(object sender, RoutedEventArgs e)
        {
            if (history.Count > 0 && history.Peek() == "ToolboxHomePage") GoBack(sender, e);
            else NavigateToPage("ToolboxHomePage");
        }

        private void Channel_Click(object sender, RoutedEventArgs e)
        {
            if (sender == this.LiveTab)
            {
                this.NavigateToPage("RoomListPage");
                return;
            }
            if (MainFrame.Content is VideoFeedPage feed) feed.RefreshChannel();
            else NavigateToPage("VideoFeedPage");
        }

        internal void OpenLocalRooms()
        {
            NavigateToPage("RoomListPage");
        }

        internal void UpdateFeedTabs()
        {
            if (MainFrame.Content is not VideoFeedPage feed) return;
            SelectSearchScope("uploads");
            UploadsTab.IsChecked = true;
            BackButton.IsEnabled = history.Count > 0;
            AdaptHeader();
        }

        internal void OpenAccount(UserPage.ViewMode mode)
        {
            if (!this.pageCache.TryGetValue("UserPage", out var page))
                this.pageCache["UserPage"] = page = new UserPage();
            ((UserPage)page).SelectMode(mode);
            this.NavigateToPage("UserPage");
        }

        private void UploadEntry_Click(object sender, RoutedEventArgs e) => this.OpenAccount(UserPage.ViewMode.Upload);
        private void Messages_Click(object sender, RoutedEventArgs e) => this.OpenAccount(UserPage.ViewMode.Messages);

        private readonly Dictionary<string, string> searchTerms = new();
        private string searchScope = "";

        private void SelectSearchScope(string scope)
        {
            if (scope == "library" || scope == searchScope) return;
            searchTerms[searchScope] = RoomSearch.Text;
            searchScope = scope;
            UpdateSearchPrompt(scope);
            RoomSearch.Text = searchTerms.TryGetValue(scope, out var term) ? term : "";
        }

        private void UpdateSearchPrompt(string scope)
        {
            bool live=scope=="live";
            RoomSearch.Tag=RoomSearchBox.Width<135 ? "搜索" :
                RoomSearchBox.Width<240 ? (live?"搜索主播":"筛选投稿") :
                (live?"搜索主播、直播标题或房间号":"筛选已加载的主播投稿");
        }

        private void SearchKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && MainFrame.Content is RoomListPage &&
                Uri.TryCreate(RoomSearch.Text.Trim(),UriKind.Absolute,out var address) &&
                (address.Scheme=="https" || address.Scheme=="http") && address.Host=="live.bilibili.com" &&
                int.TryParse(address.AbsolutePath.Trim('/'),out int roomId) && roomId>0)
            {
                RoomSearch.Clear();
                PlaybackPage.RequestRoomId(roomId);
                NavigateToPage("PlaybackPage");
                e.Handled=true;
                return;
            }
            if (e.Key != Key.Escape || RoomSearch.Text.Length == 0) return;
            RoomSearch.Clear();
            e.Handled = true;
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            this.RoomSearch.Clear();
            this.RoomSearch.Focus();
        }

        private void RoomSearch_Changed(object sender, TextChangedEventArgs e)
        {
            this.ClearSearch.Visibility = this.RoomSearch.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (this.MainFrame?.Content is VideoFeedPage feed) feed.Filter(this.RoomSearch.Text);
            if (this.MainFrame?.Content is RoomListPage home)
                home.FilterRooms(this.RoomSearch.Text);
        }

        private void MainFrame_Navigated(object sender, System.Windows.Navigation.NavigationEventArgs e)
        {
            try
            {
                if (sender is ModernWpf.Controls.Frame frame)
                {
                    while (frame.BackStackDepth > 0)
                        frame.RemoveBackEntry();
                }
            }
            catch (Exception)
            {
            }

            this.UpdateDockActive();
            this.ApplyContentSheetLayout(e.Content);
            this.AdaptHeader();
            if (pendingVideo == null) openedFromOtherPage = false;
            if (e.Content is VideoFeedPage feed)
            {
                feed.Filter(this.RoomSearch.Text);
                if (pendingVideo != null)
                {
                    var id = pendingVideo;
                    pendingVideo = null;
                    Dispatcher.InvokeAsync(() => { if (MainFrame.Content == feed) feed.PlayId(id); }, System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            if (e.Content is RoomListPage home)
            {
                SelectSearchScope("live");
                home.FilterRooms(RoomSearch.Text);
            }
        }

        private void ApplyContentSheetLayout(object? content)
        {
            // 所有页面统一使用完全透明的内容层，避免切页时 ContentSheet 背景变化产生闪屏。
            // Dock 是 RootPage 的固定子元素，不随页面重建。
            this.MaximizeWindowButton.Visibility = Visibility.Visible;
            this.DockColumn.Width = new GridLength(64);
            this.Dock.Width = 64;
            this.ContentSheet.Margin = new Thickness(0);
            this.ContentSheet.CornerRadius = new CornerRadius(0);
            this.ContentSheet.Background = System.Windows.Media.Brushes.Transparent;
        }

        private void AnimatePageIn()
        {
            try
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                this.MainFrame.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });

                if (this.MainFrame.RenderTransform is not TranslateTransform translate)
                {
                    translate = new TranslateTransform();
                    this.MainFrame.RenderTransform = translate;
                }
                translate.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            }
            catch (Exception ex) { logger.Debug(ex, "[导航] 页面转场失败"); }
        }

        private void AnimateShellIn()
        {
            try
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                this.RootGrid.Opacity = 0;
                this.RootGrid.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
            }
            catch (Exception) { }
        }

        /// <summary>开发期视觉检查：设置 KIRAKIRA_UI_SNAPSHOT 环境变量后自动保存一张窗口渲染图。</summary>
        private void ScheduleUiSnapshot()
        {
            var path = Environment.GetEnvironmentVariable("KIRAKIRA_UI_SNAPSHOT");
            if (string.IsNullOrWhiteSpace(path)) return;

            var skin = Environment.GetEnvironmentVariable("KIRAKIRA_UI_SKIN");
            if (!string.IsNullOrWhiteSpace(skin))
            {
                try { AppearanceManager.SetThemeColor(skin); }
                catch (Exception ex) { logger.Debug(ex, "[快照] 设置皮肤失败"); }
            }

            if (Environment.GetEnvironmentVariable("KIRAKIRA_UI_DARK") == "1")
            {
                try { MacTheme.ToggleLightDark(); }
                catch (Exception ex) { logger.Debug(ex, "[快照] 切换深色失败"); }
            }

            var page = Environment.GetEnvironmentVariable("KIRAKIRA_UI_PAGE");
            var openRoom = Environment.GetEnvironmentVariable("KIRAKIRA_UI_OPEN_ROOM");
            if (!string.IsNullOrWhiteSpace(page) || !string.IsNullOrWhiteSpace(openRoom))
            {
                var navTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                navTimer.Tick += (s, e) =>
                {
                    navTimer.Stop();

                    if (int.TryParse(openRoom, out var roomId))
                    {
                        var room = this.Model.Recorder?.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == roomId || r.ShortId == roomId);
                        if (room != null)
                        {
                            this.OpenPlayback(room);
                            return;
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(page))
                        this.NavigateToPage(page);
                };
                navTimer.Start();
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(13) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                try
                {
                    this.SaveRootSnapshot(path);
                    this.SaveWindowSnapshot(path);
                    this.MaybeCaptureHomeMenu(path);
                }
                catch (Exception ex) { logger.Warning(ex, "[快照] 保存失败"); }
            };
            timer.Start();
        }

        private void MaybeCaptureHomeMenu(string basePath)
        {
            if (Environment.GetEnvironmentVariable("KIRAKIRA_UI_MENU") != "1") return;
            if (this.MainFrame.Content is not RoomListPage roomListPage) return;
            if (roomListPage.Content is not FrameworkElement homeRoot) return;
            if (homeRoot.ContextMenu is not ContextMenu menu) return;

            menu.PlacementTarget = homeRoot;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Center;
            menu.IsOpen = true;

            this.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                try
                {
                    var menuPath = Path.Combine(
                        Path.GetDirectoryName(basePath) ?? string.Empty,
                        Path.GetFileNameWithoutExtension(basePath) + ".menu.png");
                    this.SaveElementSnapshot(menu, menuPath);
                    menu.IsOpen = false;
                }
                catch (Exception ex) { logger.Debug(ex, "[快照] 渲染右键菜单失败"); }
            }));
        }

        private void SaveRootSnapshot(string path)
        {
            this.RootGrid.UpdateLayout();
            var width = (int)Math.Max(1, this.RootGrid.ActualWidth);
            var height = (int)Math.Max(1, this.RootGrid.ActualHeight);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(this.RootGrid)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                }, null, new Rect(0, 0, width, height));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            this.SaveBitmap(bitmap, path);

            logger.Information("[快照] 已保存 {Path}，RootGrid.Opacity={Opacity}，Size={Width}x{Height}",
                path, this.RootGrid.Opacity, width, height);
        }

        private void SaveWindowSnapshot(string basePath)
        {
            var window = Application.Current?.MainWindow;
            if (window == null) return;

            var root = VisualTreeHelper.GetChild(window, 0) as FrameworkElement;
            if (root == null) return;

            var path = Path.Combine(
                Path.GetDirectoryName(basePath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(basePath) + ".window.png");

            this.SaveElementSnapshot(root, path);
        }

        private void SaveElementSnapshot(FrameworkElement element, string path)
        {
            element.UpdateLayout();
            var width = (int)Math.Max(1, element.ActualWidth);
            var height = (int)Math.Max(1, element.ActualHeight);

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(element)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                }, null, new Rect(0, 0, width, height));
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            this.SaveBitmap(bitmap, path);
            logger.Information("[快照] 已保存菜单 {Path}，Size={Width}x{Height}", path, width, height);
        }

        private void SaveBitmap(BitmapSource bitmap, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(path);
            encoder.Save(stream);
        }

        internal void SetWindowMaximized(bool maximized)
        {
            this.MaximizeWindowButton.ContentTemplate = (DataTemplate)this.FindResource(maximized ? "ClientRestore" : "ClientMaximize");
            this.MaximizeWindowButton.ToolTip = maximized ? "还原" : "最大化";
        }

        internal bool IsCaption(Point point)
        {
            if (point.Y < 0 || point.Y >= this.TitleBar.ActualHeight) return false;
            var hit = this.InputHitTest(point) as DependencyObject;
            return hit == this.TitleBar || (hit != null && this.TitleBar.IsAncestorOf(hit));
        }

        private void ShellSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (this.ChannelTabs == null) return;
            this.AdaptHeader();
            var scale = Math.Min(1, Math.Max(0.3, (this.ActualHeight - 96) / 548));
            this.PrimaryNav.LayoutTransform = new ScaleTransform(scale, scale);
            this.SecondaryNav.LayoutTransform = new ScaleTransform(scale, scale);
        }

        private void DynamicTabClick(object sender,RoutedEventArgs e)
        {
            if (MainFrame.Content is DynamicsPage page) page.FilterKind(((RadioButton)sender).Tag as string ?? "");
        }
        private void AdaptHeader()
        {
            if (CinemaTop?.Visibility == Visibility.Visible) { WindowControls.Margin = new Thickness(0,0,10,0); return; }
            var width = this.ActualWidth;
            this.Brand.Visibility = width < 650 && expandedPlayer == null ? Visibility.Collapsed : Visibility.Visible;
            this.DynamicTabs.Margin = this.ChannelTabs.Margin = new Thickness(width < 650 && expandedPlayer == null ? 66 : 200, 0, 0, 0);
            this.WindowControls.Margin = new Thickness(0, 0, width < 650 ? 0 : 28, 0);
            this.RoomSearchBox.Width = Math.Max(90, Math.Min(300, width - 690));
            UpdateSearchPrompt(searchScope);
            this.RoomSearchBox.Visibility = width >= 790 && (MainFrame.Content is RoomListPage || MainFrame.Content is VideoFeedPage)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private readonly System.Collections.Generic.Stack<string> history = new();
        private bool returning;
        internal void ShowVideoSurface(bool visible)
        {
            (MainFrame.Content as VideoFeedPage)?.ShowSurface(visible);
            (MainFrame.Content as PlaybackPage)?.SetPlayerVisible(visible);
        }
        private void CinemaDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource != CinemaTop) return;
            if (e.ClickCount == 2) MaximizeWindowButton_Click(sender,e);
            else Window.GetWindow(this)?.DragMove();
        }
        private void CinemaHome(object sender,RoutedEventArgs e)
        {
            if (MainFrame.Content is PlaybackPage live) { live.ShowMonitor(); NavigateToPage("RoomListPage"); return; }
            LeaveVideo();
        }
        private void CinemaCommand(object sender,RoutedEventArgs e)
        {
            var action = (string)((Button)sender).Tag;
            if (action == "pin")
            {
                var w = Window.GetWindow(this);
                w.Topmost = !w.Topmost;
                ((Button)sender).SetResourceReference(ForegroundProperty,w.Topmost ? "MacAccentBrush" : "MacTextPrimaryBrush");
            }
            else if (MainFrame.Content is PlaybackPage live) live.LiveCommand(action,(Button)sender);
            else (MainFrame.Content as VideoFeedPage)?.Command(action,(Button)sender);
        }
        // Expand only the current frame. Keep the logo, dock and window state.
        private Action<bool>? expandedPlayer;
        internal void TogglePlayerScreen(Action<bool> layout)
        {
            if (expandedPlayer != null) { ExitPlayerScreen(); return; }
            expandedPlayer = layout;
            try
            {
                layout(true);
                CinemaTop.Visibility = Visibility.Collapsed;
                ShellTop.Height = new GridLength(75);
                BackButton.IsEnabled = true;
                AdaptHeader();
                // VLC and the popup have separate keyboard input roots.
                InputManager.Current.PreProcessInput += PlayerEscape;
            }
            catch { ExitPlayerScreen(); throw; }
        }

        private void PlayerEscape(object sender, PreProcessInputEventArgs e)
        {
            if (e.StagingItem.Input is KeyEventArgs key && key.RoutedEvent == Keyboard.PreviewKeyDownEvent &&
                key.Key == Key.Escape && !key.IsRepeat)
            {
                key.Handled = true;
                ExitPlayerScreen();
            }
        }

        internal void ExitPlayerScreen()
        {
            var layout = expandedPlayer;
            if (layout == null) return;
            expandedPlayer = null;
            InputManager.Current.PreProcessInput -= PlayerEscape;
            layout(false);
            CinemaTop.Visibility = Visibility.Visible;
            ShellTop.Height = new GridLength(49);
            AdaptHeader();
        }

        internal void VideoOpened(bool opened)
        {
            if (opened && expandedPlayer != null) return;
            if (!opened) ExitPlayerScreen();
            BackButton.IsEnabled = opened || history.Count > 0;
            CinemaWide.Visibility = MainFrame.Content is PlaybackPage ? Visibility.Collapsed : Visibility.Visible;
            CinemaTop.Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
            ShellTop.Height = new GridLength(opened ? 49 : 75);
            AdaptHeader();
        }
        internal void CreatorOpened()
        {
            VideoOpened(false);
            BackButton.IsEnabled = true;
        }
        internal void LeaveVideo()
        {
            if (openedFromOtherPage) GoBack(this,new RoutedEventArgs());
            else if (MainFrame.Content is VideoFeedPage feed) feed.ExitVideo();
        }

        private void GoBack(object sender, RoutedEventArgs e)
        {
            if (expandedPlayer != null) { ExitPlayerScreen(); return; }
            if (MainFrame.Content is DynamicsPage dynamics && dynamics.ReturnFromDetail()) return;
            if (MainFrame.Content is VideoFeedPage author && author.ReturnFromCreator()) return;
            if (MainFrame.Content is VideoFeedPage feed && feed.ExitVideo())
            {
                if (!openedFromOtherPage) return;
                openedFromOtherPage = false;
            }
            if (this.history.Count == 0) return;
            var previous = this.history.Pop();
            this.returning = true;
            try
            {
                this.NavigateToPage(previous);
            }
            finally
            {
                this.returning = false;
                this.BackButton.IsEnabled = this.history.Count > 0;
            }
        }

        private static void ToggleWindowMaximize(Window window) =>
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void CloseWindowButton_Click(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();

        private void MinimizeWindowButton_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is { } window)
                window.WindowState = WindowState.Minimized;
        }

        private void PlaybackFolderAction_Click(object sender, RoutedEventArgs e)
        {
            (this.MainFrame.Content as PlaybackPage)?.OpenRecordingFolder();
        }

        private void PlaybackCaptureAction_Click(object sender, RoutedEventArgs e)
        {
            (this.MainFrame.Content as PlaybackPage)?.CaptureCurrentFrame();
        }

        private void PlaybackClipAction_Click(object sender, RoutedEventArgs e)
        {
            (this.MainFrame.Content as PlaybackPage)?.ToggleCurrentClip();
        }

        private void MaximizeWindowButton_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is { } window)
                ToggleWindowMaximize(window);
        }

        private void DockMenuHome_Click(object sender, RoutedEventArgs e) => this.NavigateToPage("RoomListPage");

        private void DockMenuSkin_Click(object sender, RoutedEventArgs e) => this.NavigateToPage("SettingsPage");

        private void DockMenuSettings_Click(object sender, RoutedEventArgs e) => this.NavigateToPage("SettingsPage");

        private void DockMenuTheme_Click(object sender, RoutedEventArgs e) => this.ToggleTheme();

        private void DockMenuQuit_Click(object sender, RoutedEventArgs e) =>
            (Application.Current.MainWindow as NewMainWindow)?.Close();

        private void RefreshStatus(object? sender,EventArgs e){
            var period=TimeSpan.FromSeconds(LocalInference.BackgroundHidden?6:2);
            if(statusTimer.Interval!=period)statusTimer.Interval=period;
            UpdateStatusPill();
        }
        private void StartStatusTimer()
        {
            if (this.statusTimer.IsEnabled) return;
            this.statusTimer.Tick -= RefreshStatus;
            this.statusTimer.Tick += RefreshStatus;
            this.statusTimer.Start();
            this.UpdateStatusPill();
        }

        private void UpdateStatusPill()
        {
            try
            {
                var recorder = this.Model.Recorder;
                if (recorder == null)
                {
                    LocalInference.Recording=false;
                    this.DockPlayback.Badge = string.Empty;
                    return;
                }

                foreach(var active in recorder.Rooms.Where(x=>x.Recording)) SongCut.Watch(active);
                var recording = recorder.Rooms.Count(r => r.Recording);
                LocalInference.Recording=recording>0;
                if(MainFrame.Content is RoomListPage home && !LocalInference.BackgroundHidden){
                    var jobs=CompressSession.Instance;
                    var queue=BiliUploadQueue.Instance;
                    var status=jobs.IsBusy?(jobs.IsPaused?"暂停 ":"")+jobs.CountText:jobs.Deferred?"等候时段":"空闲";
                    var label=$"直播 {recorder.Rooms.Count(r=>r.Streaming)}    ·    录制 {recording}    ·    压制 {status}    ·    待投稿 {queue.PendingCount}"+(queue.IsRunning?"   上传中":"")+"     ›";
                    if(!Equals(home.HomeSummary.Content,label))home.HomeSummary.Content=label;
                    home.HomeSummary.Visibility=Visibility.Visible;
                }
                if(!scratchChecked&&!LocalInference.Recording){
                    scratchChecked=true;
                    _=System.Threading.Tasks.Task.Run(Maintenance.Sweep);
                }
                ProcessingHours.Wake();
                this.DockPlayback.Badge = recording > 0 ? recording.ToString() : string.Empty;
            }
            catch (Exception ex) { logger.Debug(ex, "[状态] 刷新 Dock 角标失败"); }
        }

        internal void ToggleTheme()
        {
            MacTheme.ToggleLightDark();
            this.ApplyAppearance();
        }

        // ============================================================
        // 用户登录状态
        // ============================================================
        internal void UpdateUserIcon()
        {
            try
            {
                var session = kirakira.WPF.Services.UserSessionStore.Load();
                this.DockUser.ToolTip = session?.Username ?? "我的";
                if (this.MainFrame?.Content is UserPage user) this.SectionTitle.Text = user.SectionTitle;
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "UpdateUserIcon 出错");
            }
        }

        // ============================================================
        // 录制结束 → 自动转封装为 MP4
        // ============================================================
        private void Recorder_RecordFileClosed(object? sender, kirakira.Core.Event.AggregatedRoomEventArgs<kirakira.Core.Event.RecordFileClosedEventArgs> e)
        {
            var flvPath = e?.Event?.FullPath;
            if (string.IsNullOrWhiteSpace(flvPath)) return;
            if (!flvPath!.EndsWith(".flv", StringComparison.OrdinalIgnoreCase)) return;

            var room = e?.Room;
            var openTime = e?.Event?.FileOpenTime ?? DateTimeOffset.Now;
            var closeTime = e?.Event?.FileCloseTime ?? DateTimeOffset.Now;
            // 用录制结束时的标题作为兜底；上传时房间可能已经换了新标题，
            // 直接用 room.Title 会和录播文件名对不上。
            var liveTitle = e?.Event?.Title ?? room?.Title ?? string.Empty;

            // 录播结束流水线（严格串行）：转封装 → 弹幕 → 压制 → 自动上传。
            // 压制不能再与转封装并行，否则会抢先占用源文件导致转封装失败。
            RecordingSegmentMerger.Enqueue(flvPath, openTime.LocalDateTime, closeTime.LocalDateTime,
                e?.Event?.Duration ?? 0,
                room != null ? "room-" + room.RoomConfig.RoomId + "|" + Path.GetDirectoryName(flvPath) : flvPath,
                room != null ? () => room.Streaming || room.Recording : null,
                async path =>
                {
                    await this.ProcessRecordingFileAsync(path, room, openTime, liveTitle).ConfigureAwait(false);
                });
        }

        private async Task ProcessRecordingFileAsync(string flvPath, IRoom? room, DateTimeOffset openTime, string liveTitle)
        {
            // 在压制前保存双播/团播标签，后续上传不依赖当前日程缓存。
            RecordingGroupTagService.EnsureTag(flvPath, room?.Name, liveTitle, openTime,
                new DateTimeOffset(File.GetLastWriteTime(flvPath)));
            await RecordingRepair.Prepare(flvPath,WantAss()).ConfigureAwait(false);
            var options=VideoCompressSettings.Current;
            if(options.AutoPerformances)
            {
                var mp4=Path.ChangeExtension(flvPath,".mp4");
                try
                {
                    if(File.Exists(mp4) && (!File.Exists(flvPath) || CompressRecoveryService.IsFullVideo(flvPath,mp4)))
                        await SongCut.FinishRecording(mp4).ConfigureAwait(false);
                    else logger.Warning("转封装未就绪，无法补扫歌舞片段 {File}",flvPath);
                }
                catch(Exception ex){logger.Warning(ex,"歌舞补扫异常，继续处理整场录播");}
            }
            await MediaAudit.RecordQuality(Path.ChangeExtension(flvPath,".mp4"),System.Threading.CancellationToken.None).ConfigureAwait(false);
            this.CompressAfterRecordingAsync(flvPath, room, openTime, liveTitle);

        }

        private async Task AutoUploadLocalAsync(string work, TimeSpan minAge)
        {
            if (CompressSession.Instance.WaitingForUpdate || !BiliUploadSettings.AutoUploadEnabled) return;
            var entries = UploadPendingService.Find(work, TimeSpan.MaxValue, minAge);
            if (entries.Count > 0)
                logger.Information("[上传] 本地扫描发现 {Count} 个未上传录播", entries.Count);
            foreach (var entry in entries)
            {
                IRoom? room = null;
                await this.Dispatcher.InvokeAsync(() =>
                {
                    var recorder = this.Model.Recorder;
                    room = recorder?.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == entry.RoomId);
                });
                if (room?.Recording==true || room?.Streaming==true) continue;
                var streamerFolder = Path.GetDirectoryName(Path.GetDirectoryName(entry.BasePath) ?? "")
                                     ?? "";
                var streamerFolderName = Path.GetFileName(streamerFolder);
                var fallbackStreamerName = streamerFolderName;
                var dash = streamerFolderName.IndexOf('-');
                if (dash > 0) fallbackStreamerName = streamerFolderName.Substring(dash + 1);

                // 还在等待/压制中的录播不要提前拉进上传队列，
                // 否则自动上传会一直卡在“等待压制完成”。
                if (IsCompressionInProgress(entry.BasePath)
                    || !HasExpectedCompressedOutputs(entry.BasePath))
                {
                    logger.Debug("[上传] 压制尚未全部完成，暂不上传 {Path}", entry.BasePath);
                    continue;
                }

                var open = entry.StartTime;
                var uploadKey = Path.GetFullPath(entry.BasePath).ToLowerInvariant();
                BiliUploadQueue.Instance.Enqueue(uploadKey, open, () =>
                    this.AutoUploadAfterRecordingAsync(entry.BasePath, room, open, entry.Title,
                        fallbackRoomId: entry.RoomId,
                        fallbackStreamerName: fallbackStreamerName));
            }
        }

        private static bool HasExpectedCompressedOutputs(string basePath)
        {
            try
            {
                var dir = Path.GetDirectoryName(basePath) ?? "";
                var baseName = Path.GetFileNameWithoutExtension(basePath);
                if (!Directory.Exists(dir) || string.IsNullOrWhiteSpace(baseName)) return false;

                bool HasVariant(string suffix) => CompressRecoveryService.HasVariant(basePath, dir, baseName, suffix);
                if (!File.Exists(basePath))
                    return BiliUploadOrchestrator.CompleteWithoutOriginal(dir,baseName);
                var clean = HasVariant("【纯净版】");
                var expectsDanmaku = File.Exists(Path.ChangeExtension(basePath, ".ass"));
                return clean && (!expectsDanmaku || HasVariant("【弹幕版】"));
            }
            catch
            {
                return false;
            }
        }

        private static bool IsCompressionInProgress(string basePath)
        {
            var key = Path.Combine(Path.GetDirectoryName(basePath) ?? "",
                Path.GetFileNameWithoutExtension(basePath)).ToLowerInvariant();
            try
            {
                return CompressSession.Instance.Items.Any(x =>
                    Path.Combine(Path.GetDirectoryName(x.FilePath) ?? "",
                        Path.GetFileNameWithoutExtension(x.FilePath)).ToLowerInvariant() == key
                    && x.AwaitingOutput);
            }
            catch
            {
                return false;
            }
        }

        private void StartLocalUploadWatcher()
        {
            // The timer must be created on the window dispatcher, not the startup worker.
            Dispatcher.VerifyAccess();
            if (localUploadTimer != null) return;
            localUploadTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            localUploadTimer.Tick += async (s, e) =>
            {
                localUploadTimer.Stop();
                try
                {
                    await Task.Run(() => RecoverExistingSegmentsAsync(startup: false));
                    if(!Dispatcher.HasShutdownStarted&&!CompressSession.Instance.WaitingForUpdate)
                        await Task.Run(UploadHistoryStore.PollRecent);
                }
                finally
                {
                    if (!Dispatcher.HasShutdownStarted) localUploadTimer.Start();
                }
            };
            localUploadTimer.Start();
        }

        private readonly System.Threading.SemaphoreSlim recoveryGate=new(1,1);
        internal async Task<string> RecoverNow(){
            if(!RecordingModeSettings.AutoRecordEnabled)return "请先开启录制模式。";
            if(CompressSession.Instance.WaitingForUpdate)return "正在更新，请稍后再试。";
            var directory=Model.Recorder?.Config.Global.WorkDirectory;
            if(!Directory.Exists(directory))return "录制目录不可用，请检查设置。";
            await Task.Run(()=>RecoverExistingSegmentsAsync(false,true));
            return "已检查录播缺失步骤，请在任务中心查看进度和待核实记录。";
        }
        private async Task RecoverExistingSegmentsAsync(bool startup = true,bool manual=false)
        {
            await recoveryGate.WaitAsync().ConfigureAwait(false);
            try{await RecoverCore(startup,manual).ConfigureAwait(false);}
            finally{recoveryGate.Release();}
        }
        private async Task RecoverCore(bool startup,bool manual)
        {
            try
            {
                var recorder = await Dispatcher.InvokeAsync(() => Model.Recorder);
                if (recorder == null) return;
                var work = recorder.Config.Global.WorkDirectory;
                localUploadWork = work;
                if (!Directory.Exists(work) || CompressSession.Instance.WaitingForUpdate) return;
                if (startup)
                    logger.Information("[录播] 启动补扫 录制={Record} 自动压制={Compress} 目录={Folder}",
                        RecordingModeSettings.AutoRecordEnabled, VideoCompressSettings.Current.AutoCompressEnabled, work);

                if (startup && RecordingModeSettings.AutoRecordEnabled)
                {
                    try
                    {
                        var tagged = RecordingGroupTagService.ScanUntagged(work, TimeSpan.FromDays(30));
                        if (tagged > 0)
                            logger.Information("[标签] 已为 {Count} 个本地录播补上双播/团播标签", tagged);
                        SongCut.ScanSaved(work);
                    }
                    catch (Exception ex) { logger.Warning(ex, "[录播] 补标签或歌舞扫描失败，继续恢复录播"); }

                }

                if (RecordingModeSettings.AutoRecordEnabled)
                {
                    try { await MergeRecentAsync(recorder,work,startup||manual?TimeSpan.MaxValue:TimeSpan.FromDays(2)).ConfigureAwait(false); }
                    catch(Exception ex){logger.Warning(ex,"[合并] 补合并失败，继续恢复录播");}
                    await RepairRecentAsync(work, recorder).ConfigureAwait(false);
                }
                await FinishPendingAsync(work).ConfigureAwait(false);
                await AutoUploadLocalAsync(work, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[录播] 扫描本地录播失败");
                if(manual)throw;
            }
            finally
            {
                if (startup && !Dispatcher.HasShutdownStarted)
                    await Dispatcher.InvokeAsync(StartLocalUploadWatcher);
            }
        }

        private async Task MergeRecentAsync(IRecorder recorder, string work,TimeSpan age)
        {
            var active = await Dispatcher.InvokeAsync(() => recorder.Rooms
                .Where(r => r.Recording || r.Streaming).Select(r => r.RoomConfig.RoomId.ToString()).ToArray());
            var results = await RecordingSegmentMerger.MergeExistingRecentAsync(work, age,
                    dir => CompressSession.Instance.WaitingForUpdate||!RecordingModeSettings.AutoRecordEnabled||
                        recorder.Config.Global.WorkDirectory!=work||active.Contains(Path.GetFileName(dir).Split('-')[0]))
                .ConfigureAwait(false);
            foreach (var result in results)
            {
                var streamerName = Path.GetFileName(Path.GetDirectoryName(result.TitleFolder) ?? "");
                if (!long.TryParse(streamerName.Split('-')[0], out var roomId)) continue;
                var room = await Dispatcher.InvokeAsync(() =>
                    recorder.Rooms.FirstOrDefault(r => r.RoomConfig.RoomId == roomId));
                if (room == null || room.Recording || room.Streaming) continue;
                await ProcessRecordingFileAsync(result.MergedPath, room,
                    new DateTimeOffset(result.Open), Path.GetFileName(result.TitleFolder)).ConfigureAwait(false);
            }
        }

        private static bool WantAss() => DanmakuConvertSettings.Current.AutoConvertEnabled ||
            MaterialSettings.Enabled || VideoCompressSettings.Current.AutoPerformances || VideoCompressSettings.Current.AutoCompressEnabled;

        private async Task RepairRecentAsync(string work, IRecorder recorder)
        {
            Task<string[]> ActiveRooms() => Dispatcher.InvokeAsync(() => recorder.Rooms
                .Where(r => r.Recording || r.Streaming).Select(r => r.RoomConfig.RoomId.ToString()).ToArray()).Task;
            var active = await ActiveRooms().ConfigureAwait(false);
            var ready = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Directory.GetDirectories(work))
            {
                if (CompressSession.Instance.WaitingForUpdate || !RecordingModeSettings.AutoRecordEnabled ||
                    recorder.Config.Global.WorkDirectory != work) return;
                if (!RecordingArchive.Room(dir, out var id) || active.Contains(id.ToString())) continue;
                try
                {
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    ready.UnionWith(await RecordingRepair.Scan(dir, WantAss()).ConfigureAwait(false));
                }
                catch (Exception ex) { logger.Warning(ex, "[录播] 补扫房间失败 {Room}", id); }
            }
            active = await ActiveRooms().ConfigureAwait(false);
            if (!RecordingModeSettings.AutoRecordEnabled || recorder.Config.Global.WorkDirectory != work ||
                CompressSession.Instance.WaitingForUpdate) return;
            CompressSession.Instance.RestoreFromDisk(work,
                p => active.Any(id => p.Contains(Path.DirectorySeparatorChar + id + "-")), ready);
        }

        private void CompressAfterRecordingAsync(string flvPath, IRoom? room, DateTimeOffset openTime, string liveTitle)
        {
            try
            {
                // MP4、ASS 与歌舞任务已在上游准备。
                var options = VideoCompressSettings.Current;
                var assPath = Path.ChangeExtension(flvPath, "ass");

                // 2) 自动压制（纯净版 + 弹幕版），统一走 CompressSession。
                // 压制用的 ffmpeg 不支持 FLV 里的 HEVC，但转封装后的 mp4 是标准 HEVC，
                // 所以优先压转封装出来的 mp4，没有 mp4 时再退回压源 flv。
                if (options.AutoCompressEnabled)
                {
                    var compressInput = flvPath;
                    var mp4Path = Path.ChangeExtension(flvPath, ".mp4");
                    if (CompressRecoveryService.IsFullVideo(flvPath, mp4Path))
                        compressInput = mp4Path;

                    var session = CompressSession.Instance;
                    session.AddForAutoCompress(compressInput, null);                 // 纯净版
                    if (File.Exists(assPath))
                        session.AddForAutoCompress(compressInput, assPath);         // 弹幕版
                    session.Start(options);
                }

                // 3) 压制完成后自动上传（串行队列，逐个执行）
                // 自动压制时不在录播刚结束时就把上传任务拉起来：
                // 等压制完成后的本地扫描再入队，避免上传栏长时间显示“等待压制完成”。
                if (!options.AutoCompressEnabled && BiliUploadSettings.AutoUploadEnabled && room != null)
                {
                    if(!HasExpectedCompressedOutputs(flvPath)){
                        UploadHistoryStore.Waiting(flvPath,"等待手动压制 · 未开启自动压制，不会上传原片");
                        return;
                    }
                    var uploadKey = Path.GetFullPath(flvPath).ToLowerInvariant();
                    BiliUploadQueue.Instance.Enqueue(uploadKey, openTime,
                        () => this.AutoUploadAfterRecordingAsync(flvPath, room, openTime, liveTitle));
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[压制] 自动压制出错 {Flv}", flvPath);
            }
        }

        bool scratchChecked;
        private async Task AutoUploadAfterRecordingAsync(string flvPath, IRoom? room,
            DateTimeOffset openTime, string eventTitle,
            long fallbackRoomId = 0, string fallbackStreamerName = "")
        {
            if (!BiliUploadSettings.AutoUploadEnabled) return;
            var streamerName = (room?.Name ?? fallbackStreamerName ?? "").Trim();
            var roomId = room?.RoomConfig.RoomId ?? fallbackRoomId;
            var ui = BiliUploadSession.Instance;
            try
            {
                if(UploadHistoryStore.Protected(flvPath))return;
                // 进入队列时产物已经完整；不再等待压制。
                ui.Start(Path.GetFileName(flvPath));
                ui.ReportStage("准备上传");
                logger.Information("[上传] 开始自动上传 {Flv}", flvPath);

                var session = UserSessionStore.Load();
                if (session == null)
                {
                    UploadHistoryStore.Waiting(flvPath,"等待登录 · 请登录 B 站后再试");
                    ui.Fail("未登录，已跳过自动上传");
                    logger.Warning("[上传] 未登录，跳过自动上传 {Flv}", flvPath);
                    return;
                }

                // 标题优先用「录播所在标题文件夹」的名字（和手动上传、文件名一致）；
                // 取不到再用录制结束时记录的标题，避免用到房间当前的最新标题。
                var titleFolder = Path.GetDirectoryName(flvPath) ?? string.Empty;
                var folderTitle = Path.GetFileName(titleFolder);
                var baseTitle = !string.IsNullOrWhiteSpace(folderTitle) ? folderTitle : eventTitle;
                var uploadTitle = BiliUploadSettings.FormatVideoTitle(
                    baseTitle, streamerName, (int)roomId, openTime);

                if (!BiliUploadSettings.AllowMissingIntro && !BiliUploadOrchestrator.HasFangzhuang(flvPath))
                {
                    UploadHistoryStore.Waiting(flvPath,"等待防撞视频 · 补齐或在设置中允许无防撞投稿");
                    ui.Skip("等待防撞视频，可在设置中允许无防撞投稿");
                    logger.Information("[上传] 当前直播间没有防撞文件，跳过自动上传 {Flv}", flvPath);
                    return;
                }

                UploadOverrides? overrides = null;
                var metadata = UploadMetadataService.Resolve(room, baseTitle,
                    Path.GetDirectoryName(titleFolder) ?? titleFolder, openTime, titleFolder);
                if (metadata != null &&
                    !string.IsNullOrWhiteSpace(metadata.BracketLabel))
                {
                    var title = $"【{streamerName}】{openTime:yyyy年MM月dd日}{uploadTitle}";
                    title = title.Replace($"【{streamerName}】", $"【{metadata.BracketLabel}】");
                    overrides = new UploadOverrides { Title = title };
                    if (!string.IsNullOrWhiteSpace(metadata.Description)) overrides.Desc = metadata.Description;
                    if (!string.IsNullOrWhiteSpace(metadata.Tags)) overrides.Tags = metadata.Tags;
                }

                var info = new RecordingInfo
                {
                    FlvPath = flvPath,
                    RoomId = (int)roomId,
                    StreamerName = streamerName,
                    LiveTitle = (uploadTitle ?? string.Empty).Trim(),
                    Date = openTime,
                };

                var stage = new Progress<string>(s => ui.ReportStage(s));
                var filePct = new Progress<double>(p => ui.ReportFilePercent(p));

                var sender=new BiliUploadOrchestrator { AutomaticCover=true };
                sender.RetryUpload=()=>{
                    if(!BiliUploadSettings.AutoUploadEnabled){MessageBox.Show("自动上传已关闭，请在设置中开启后重试");return;}
                    BiliUploadQueue.Instance.Enqueue(Path.GetFullPath(flvPath),openTime,async ()=>{
                        if(!UploadHistoryStore.Contains(roomId,titleFolder,Path.GetFileNameWithoutExtension(flvPath)))
                            await AutoUploadAfterRecordingAsync(flvPath,room,openTime,eventTitle,fallbackRoomId,fallbackStreamerName);
                    });
                };
                var bvid = await sender
                    .UploadAsync(info, session.Cookie, stage, System.Threading.CancellationToken.None, overrides, filePct)
                    .ConfigureAwait(false);

                ui.Complete(bvid);
                UploadHistoryStore.Mark(roomId, titleFolder,
                    Path.GetFileNameWithoutExtension(flvPath));
                await FinishRecordingAsync(flvPath).ConfigureAwait(false);
                logger.Information("[上传] 自动投稿成功 {Bvid}", bvid);
            }
            catch (VideoTooLargeException ex)
            {
                ui.Skip(ex.Message);
                logger.Warning("[上传] 超过 16GB，跳过 {Flv}：{Msg}", flvPath, ex.Message);
            }
            catch (BiliCaptchaRequiredException)
            {
                ui.Fail("投稿需要验证码，请到「用户中心 → B站上传」手动处理");
                logger.Warning("[上传] 自动投稿需要验证码，请到「用户中心 → B站上传」手动处理 {Flv}", flvPath);
            }
            catch (Exception ex)
            {
                ui.Fail(ex.Message);
                logger.Warning(ex, "[上传] 自动上传失败 {Flv}", flvPath);
            }
        }

        internal Task FinishRecordingAsync(string path)
        {
            var work = RecordingModeSettings.RecordingDirectory;
            if (string.IsNullOrWhiteSpace(work)) return Task.CompletedTask;
            return RecordingArchive.Finish(work!, path, id => Dispatcher.HasShutdownStarted ||
                Dispatcher.Invoke(() => (!RecordingModeSettings.AutoRecordEnabled && !UploadHistoryStore.Protected(path)) ||
                    RecordingModeSettings.RecordingDirectory != work || Model.Recorder == null ||
                    Model.Recorder.Rooms.Any(r=>r.RoomConfig.RoomId==id && (r.Recording || r.Streaming) &&
                        (!r.Recording || RecordingArchive.ProtectActiveSession(path,r.CurrentRecordFilePath))) ||
                    IsCompressionInProgress(path)));
        }

        // After a restart or a cancelled folder picker, retry only completed recordings.
        private async Task FinishPendingAsync(string work)
        {
            if (MaterialSettings.Enabled && !MaterialSettings.Separate(MaterialSettings.ArchiveRoot,work)) return;
            foreach (var room in Directory.GetDirectories(work))
            {
                if (!RecordingArchive.Room(room,out var id)) continue;
                foreach (var dir in Directory.GetDirectories(room))
                {
                    if (!RecordingArchive.Session(dir)) continue;
                    var files = Directory.GetFiles(dir);
                    foreach (var output in files.Where(p=>Path.GetFileNameWithoutExtension(p).EndsWith("【纯净版】",StringComparison.Ordinal)))
                    {
                        var key = Path.GetFileNameWithoutExtension(output);
                        key = key.Substring(0,key.Length-"【纯净版】".Length);
                        if (!UploadHistoryStore.Contains(id,dir,key) && !UploadHistoryStore.RecoverMark(id,dir,key) &&
                            (BiliUploadSettings.AutoUploadEnabled || !RecordingModeSettings.AutoRecordEnabled)) continue;
                        var input = Path.Combine(dir,key+".mp4");
                        await FinishRecordingAsync(File.Exists(input)?input:Path.ChangeExtension(input,".flv")).ConfigureAwait(false);
                    }
                }
            }
        }

        private void Room_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (sender is not IRoom room) return;
            if (!string.Equals(e.PropertyName, nameof(IRoom.Streaming), StringComparison.Ordinal) ||
                room.Streaming)
                return;
            // 真正下播后再合并/转封装/弹幕/压制/上传。
            _ = Task.Run(async () =>
            {
                await Task.Delay(20000).ConfigureAwait(false);
                if(room.Streaming || room.Recording) return;
                RecordingSegmentMerger.FlushRoom(room.RoomConfig.RoomId);
            });
        }

        private void Room_ClipEnded(object? sender, kirakira.Core.Event.ClipEventArgs e)
        {
            var flvPath = e?.ClipFilePath;
            if (string.IsNullOrWhiteSpace(flvPath)) return;

            logger.Information("[Clip] 裁剪已结束，开始转封装为 MP4: {Path}", flvPath);
            _ = Task.Run(() => RecordingRepair.Prepare(flvPath!,false));
        }

        private async void ApplyAppearance()
        {
            try
            {
                var s = kirakira.WPF.Services.AppearanceManager.Current;

                MacTheme.Apply();

                this.ModeGlyph.Icon = MacTheme.IsDark ? 13 : 14;
                this.ModeArt.ContentTemplate = (DataTemplate)this.FindResource(MacTheme.IsDark ? "ClientSun" : "ClientMoon");
                this.ThemeSwitch.ToolTip = MacTheme.IsDark ? "切换到浅色模式" : "切换到深色模式";
                var hasBackground = !string.IsNullOrWhiteSpace(s.BackgroundImagePath) && File.Exists(s.BackgroundImagePath);
                this.WindowBaseLayer.Background = hasBackground
                    ? System.Windows.Media.Brushes.Transparent
                    : (System.Windows.Media.Brush)this.FindResource("MacWindowBaseBrush");
                this.DarkOverlay.Visibility = MacTheme.IsDark && hasBackground
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                this.AppearanceBackgroundImage.Effect = new System.Windows.Media.Effects.BlurEffect
                {
                    Radius = s.UseAcrylic ? 16 : 0,
                    KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                    RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance,
                };
                if (hasBackground)
                {
                    Application.Current.Resources["MacContentBrush"] = System.Windows.Media.Brushes.Transparent;
                    var image = await BackgroundImageService.GetAsync(s.BackgroundImagePath);
                    if (image != null) this.AppearanceBackgroundImage.Source = image;
                }
                else
                {
                    this.AppearanceBackgroundImage.Source = null;
                }

                this.Background = System.Windows.Media.Brushes.Transparent;
                if (Window.GetWindow(this) is Window hostWindow)
                    hostWindow.Background = System.Windows.Media.Brushes.Transparent;

                MacTheme.ApplyWindowMaterial();
                this.UpdateStatusPill();
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "[外观] 应用外观失败");
            }
        }


    }
}
