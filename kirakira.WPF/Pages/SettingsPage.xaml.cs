using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using kirakira.Core;
using kirakira.Core.Config.V3;
using kirakira.Core.Scripting;
using kirakira.Core.Templating;
using kirakira.WPF.Services;
using Serilog;

#nullable enable
namespace kirakira.WPF.Pages
{
    /// <summary>
    /// Interaction logic for SettingsPage.xaml
    /// </summary>
    public partial class SettingsPage : INotifyPropertyChanged
    {
        private static readonly ILogger logger = Log.ForContext<SettingsPage>();

        private static readonly FileNameTemplateContext fileNameTestData = new()
        {
            Name = "3号直播间",
            RoomId = 23058,
            ShortId = 3,
            Uid = 11153765,
            Title = "mikufans音悦台",
            AreaParent = "电台",
            AreaChild = "唱见电台",
            Qn = 10000,
            Json = null,
        };

        private sealed class QualityOption
        {
            public string DisplayName { get; set; } = string.Empty;
            public int Qn { get; set; }

            /// <summary>写入 RecordingQuality 的值：先要 AVC，没有就退到 HEVC。</summary>
            public string Value { get; set; } = string.Empty;

            public override string ToString() => this.DisplayName;
        }

        // B 站不少直播间「原画」只给 HEVC（AVC 最高只到 400），
        // 所以每一档都同时接受两种编码，避免录不上。
        private static readonly QualityOption[] QualityOptions = new[]
        {
            new QualityOption { DisplayName = "720p 超清", Qn = 250, Value = "250,hevc250" },
            new QualityOption { DisplayName = "1080p 蓝光", Qn = 400, Value = "400,hevc400" },
            new QualityOption { DisplayName = "1080p 原画(高帧率)", Qn = 10000, Value = "10000,hevc10000" },
            new QualityOption { DisplayName = "2K", Qn = 15000, Value = "15000,hevc15000" },
            new QualityOption { DisplayName = "4K", Qn = 20000, Value = "20000,hevc20000" },
            new QualityOption { DisplayName = "杜比", Qn = 30000, Value = "30000,hevc30000" },
        };

        private readonly GlobalConfig? globalConfig;
        private readonly kirakira.Core.Api.ICookieTester? httpApiClient;
        private readonly UserScriptRunner? userScriptRunner;

        private DispatcherTimer? fileNameTemplateSaveTimer;

        private bool isCustomCookie;
        private bool isCustomFileNameTemplate;
        private bool suppressCookieCheckBoxEvent;
        private bool suppressFileNameCheckBoxEvent;
        private bool initializingQuality;
        private bool initializingAutomation;
        private bool initializingAutoRecord;
        private SkinPage? hostedSkinPage;

        public SettingsPage()
            : this(
                  RootPage.ServiceProvider?.GetService(typeof(GlobalConfig)) as GlobalConfig,
                  RootPage.ServiceProvider?.GetService(typeof(kirakira.Core.Api.ICookieTester)) as kirakira.Core.Api.ICookieTester,
                  RootPage.ServiceProvider?.GetService(typeof(UserScriptRunner)) as UserScriptRunner
                  )
        {
        }

        public SettingsPage(GlobalConfig? globalConfig, kirakira.Core.Api.ICookieTester? httpApiClient, UserScriptRunner? userScriptRunner)
        {
            this.globalConfig = globalConfig;
            this.httpApiClient = httpApiClient;
            this.userScriptRunner = userScriptRunner;

            this.InitializeComponent();
            var fx = PlaybackEffects.Current;
            FxHardware.IsOn = fx.Hardware;
            FxPicture.IsOn = fx.Picture;
            FxVoice.IsOn = fx.Voice;
            FxLocalSubtitles.IsOn = fx.LocalSubtitles;
            void StoreEffects(object sender, RoutedEventArgs args)
            {
                fx.Hardware = FxHardware.IsOn;
                fx.Picture = FxPicture.IsOn;
                fx.Voice = FxVoice.IsOn;
                fx.LocalSubtitles = FxLocalSubtitles.IsOn;
                try { fx.Save(); }
                catch (Exception ex) { MessageBox.Show("无法保存播放增强设置，" + ex.Message); }
            }
            FxHardware.Toggled += StoreEffects;
            FxPicture.Toggled += StoreEffects;
            FxVoice.Toggled += StoreEffects;
            FxLocalSubtitles.Toggled += StoreEffects;
            ThemeClockSwitch.IsOn=kirakira.WPF.Services.AppearanceManager.Current.ScheduledDarkMode;
            ThemeClockSwitch.Toggled+=(_,__)=>{
                kirakira.WPF.Services.AppearanceManager.Current.ScheduledDarkMode=ThemeClockSwitch.IsOn;
                kirakira.WPF.Services.AppearanceManager.Save();
                RootPage.Current?.CheckThemePeriod();
            };
            this.Loaded += this.SettingsPage_Loaded;
            this.PreviewKeyDown+=(_,e)=>{
                if(e.Key==System.Windows.Input.Key.F&&System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.Control){
                    SettingsSections.SelectedIndex=0;SettingsSearch.Focus();SettingsSearch.SelectAll();e.Handled=true;
                }else if(e.Key==System.Windows.Input.Key.Escape&&SettingsSearch.IsKeyboardFocusWithin&&SettingsSearch.Text.Length>0){
                    SettingsSearch.Clear();e.Handled=true;
                }
            };
            IconThemeChoice.SelectedIndex=kirakira.WPF.Controls.AnniversaryTheme.Index;
            IconThemeChoice.SelectionChanged+=(_,__)=>{
                try{kirakira.WPF.Controls.AnniversaryTheme.Select(IconThemeChoice.SelectedIndex);}
                catch(System.Exception error){
                    IconThemeChoice.SelectedIndex=kirakira.WPF.Controls.AnniversaryTheme.Index;
                    System.Windows.MessageBox.Show("无法保存主题："+error.Message);
                }
            };
            this.SettingsSections.SelectedIndex = 0;
        }

        private void SettingsSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (this.GeneralScroll == null || this.SettingsSectionHost == null) return;
            var index = this.SettingsSections.SelectedIndex;
            if(index==1){ this.SettingsSections.SelectedIndex=0;return; }
            if (index <= 0)
            {
                this.hostedSkinPage?.DetachHosting();
                this.hostedSkinPage = null;
                this.SettingsSectionHost.Visibility = Visibility.Collapsed;
                this.SettingsSectionHost.Content = null;
                this.SettingsSectionHost.Tag = null;
                this.GeneralScroll.Visibility = Visibility.Visible;
                return;
            }

            this.GeneralScroll.Visibility = Visibility.Collapsed;
            this.SettingsSectionHost.Visibility = Visibility.Visible;
            if(index==5)
            {
                this.hostedSkinPage?.DetachHosting();
                this.hostedSkinPage=null;
                this.SettingsSectionHost.Content=new ModelPanel();
                this.SettingsSectionHost.Tag="models";
            }
            else if (index == 2)
            {
                this.hostedSkinPage?.DetachHosting();
                this.hostedSkinPage = null;
                if (this.SettingsSectionHost.Tag as string != "announcement")
                {
                    var page = new AnnouncementPage();
                    var content = page.Content;
                    page.Content = null;
                    this.SettingsSectionHost.Content = content;
                    this.SettingsSectionHost.Tag = "announcement";
                }
            }
            else if (index == 3)
            {
                this.hostedSkinPage?.DetachHosting();
                this.hostedSkinPage = null;
                if (this.SettingsSectionHost.Tag as string != "log")
                {
                    var page = new LogPage();
                    var content = page.Content;
                    page.Content = null;
                    this.SettingsSectionHost.Content = content;
                    this.SettingsSectionHost.Tag = "log";
                }
            }
            else
            {
                this.hostedSkinPage?.DetachHosting();
                this.hostedSkinPage = null;
                if (this.SettingsSectionHost.Tag as string != "about")
                {
                    var page = new AboutPage();
                    var content = page.Content;
                    page.Content = null;
                    this.SettingsSectionHost.Content = content;
                    this.SettingsSectionHost.Tag = "about";
                }
            }
        }

        // ==================== INotifyPropertyChanged ====================
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        private void RefreshAccount()
        {
            var session = UserSessionStore.Load();
            this.AccountName.Text = session?.Username ?? "登录哔哩哔哩";
            this.AccountDetails.Text = session == null ? "登录后可查看个人空间、消息并投稿" : "UID  " + session.Uid;
            this.SwitchAccount.Content = session == null ? "立即登录" : "切换账号";
            this.LogOutAccount.Visibility = session == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SwitchAccount_Click(object sender, RoutedEventArgs e) =>
            RootPage.Current?.OpenAccount(UserSessionStore.Load() == null ? UserPage.ViewMode.Profile : UserPage.ViewMode.Switch);

        private void LogOutAccount_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("确定退出当前账号？", "退出登录", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            UserPage.Logout();
            this.RefreshAccount();
            this.InitializeCookieUI();
        }

        private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
        {
            if(this.SettingsSections.SelectedIndex<0)this.SettingsSections.SelectedIndex=0;
            this.RefreshAccount();
            this.InitializeQualityComboBox();
            this.InitializeFileNameTemplateUI();
            this.InitializeCookieUI();
            this.InitializeAutomationUI();
            this.InitializeModeUI();
        }

        // ==================== 录制结束后自动化 ====================
        private void InitializeAutomationUI()
        {
            this.initializingAutomation = true;
            try
            {
                this.AutoConvertCheckBox.IsChecked = DanmakuConvertSettings.Current.AutoConvertEnabled;
                this.AutoCompressCheckBox.IsChecked = VideoCompressSettings.Current.AutoCompressEnabled;
                Performances.IsChecked=VideoCompressSettings.Current.AutoPerformances;
                MatchMusic.IsChecked=VideoCompressSettings.Current.PerformancesOnline;
                SendMusic.IsEnabled=Performances.IsChecked==true;
                SendMusic.IsChecked=VideoCompressSettings.Current.PublishPerformances;
                this.AutoUploadCheckBox.IsChecked = BiliUploadSettings.AutoUploadEnabled;
                NoIntroCheck.IsChecked=BiliUploadSettings.AllowMissingIntro;
                UpdateAutomationHint();
                this.AutoUploadTitleTemplateBox.Text = BiliUploadSettings.VideoTitleTemplate;
                this.SaveMaterialToggle.IsOn = MaterialSettings.Enabled;
                PickMaterial.IsEnabled = MaterialSettings.Enabled;
                ArchiveByMonth.IsChecked=MaterialSettings.ByMonth;
                MaterialDirectory.Text = MaterialSettings.Enabled ? MaterialSettings.ArchiveRoot ?? "未选择目录，暂不清理原文件" : "不另存素材";
            }
            finally
            {
                this.initializingAutomation = false;
            }
        }

        private void InitializeModeUI()
        {
            var watching = RecordingModeSettings.PlaybackModeEnabled;
            this.PlaybackModeToggle.IsChecked = watching;
            this.RecordingModeToggle.IsChecked = !watching;
            this.ChangeRecordingDirectory.Visibility = watching ? Visibility.Collapsed : Visibility.Visible;
            this.ModeDescription.Text = watching ? "不开启自动录制。正在进行的录制会继续至结束。" :
                "主播开播后自动录制。工作目录  " + RecordingModeSettings.RecordingDirectory;
            this.ApplyModeVisibility();
        }

        private void Mode_Click(object sender, RoutedEventArgs e)
        {
            var recorder = this.GetRecorder();
            var recording = sender != this.PlaybackModeToggle;
            this.InitializeModeUI();
            if (recorder == null || (sender != this.ChangeRecordingDirectory &&
                recording == RecordingModeSettings.AutoRecordEnabled)) return;
            try
            {
                var folder = RecordingModeSettings.RecordingDirectory;
                if (recording)
                {
                    var previous = recorder.Config.Global.WorkDirectory;
                    using var picker = new System.Windows.Forms.FolderBrowserDialog
                    {
                        Description = "确认录制工作目录。确定后将开启自动录制，取消则保持当前模式。",
                        ShowNewFolderButton = true,
                        SelectedPath = folder ?? (previous == RecordingModeSettings.ViewingDirectory
                            ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) : previous ?? "")
                    };
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    folder = picker.SelectedPath;
                }
                RecordingModeSettings.SetMode(recorder, recording, folder);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法切换模式，请检查目录和写入权限。\n" + ex.Message, "工作目录",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { this.InitializeModeUI(); }
        }

        private IRecorder? GetRecorder() =>
            RootPage.ServiceProvider?.GetService(typeof(IRecorder)) as IRecorder;

        private void ApplyModeVisibility()
        {
            FilterSettings(null,null);
        }

        private IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in this.FindVisualChildren<T>(child))
                    yield return nested;
            }
        }


        private void AutoConvertCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (this.initializingAutomation) return;
            if (this.AutoConvertCheckBox.IsChecked is not bool b) return;
            DanmakuConvertSettings.Current.AutoConvertEnabled = b;
            DanmakuConvertSettings.Save();
        }

        private void ImportVirtual(object sender,RoutedEventArgs e)
        {
            var session=UserSessionStore.Load();
            var rec=GetRecorder();
            if(session==null || rec==null){MessageBox.Show("请先扫码登录");return;}
            new kirakira.WPF.Controls.FollowImport(rec,session){Owner=Window.GetWindow(this)}.ShowDialog();
        }
        private void OpenAcoust(object sender,RoutedEventArgs e)
        {
            try {System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://acoustid.org/new-application"){UseShellExecute=true});}
            catch(Exception ex){System.Windows.MessageBox.Show(ex.Message);}
        }

        void EditPipeline(object sender,RoutedEventArgs e){
            var w=new Window{Title="组合下播处理流程",Owner=Window.GetWindow(this),WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=Math.Min(490,SystemParameters.WorkArea.Width-36),Height=Math.Min(480,SystemParameters.WorkArea.Height-36)};
            w.SetResourceReference(BackgroundProperty,"MacCardBrush");w.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var p=new StackPanel{Margin=new Thickness(20)};
            w.Content=new ScrollViewer{Content=p,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            void Describe(string text)=>p.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10)});
            Describe("录制沿用工作模式与各直播间开关。修复和转封装按原设置执行。下播后按勾选步骤处理。");
            CheckBox Step(string label,bool? state){
                var box=new CheckBox{Content=label,IsChecked=state,Margin=new Thickness(0,6,0,6)};
                p.Children.Add(box);return box;
            }
            var songs=Step("识别歌舞，沿用当前识曲与发布设置",Performances.IsChecked);
            var encode=Step("压制整场录播",AutoCompressCheckBox.IsChecked);
            var submit=Step("向 B 站自动公开投稿录播",AutoUploadCheckBox.IsChecked);
            var archive=Step("另存录像与弹幕素材",SaveMaterialToggle.IsOn);
            var result=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,12)};
            p.Children.Add(result);
            void Preview(){
                result.Text="下播"+(songs.IsChecked==true?" → 识别歌舞":"")+(encode.IsChecked==true?" → 整场压制":"")+
                    (submit.IsChecked==true?" → 投稿成片并复核":"")+(archive.IsChecked==true?" → 处理完成后归档":"")+
                    (submit.IsChecked==true?"\n符合设置的历史成片也可能投稿。":"")+
                    (encode.IsChecked==true&&archive.IsChecked!=true?"\n注意，完成后将按清理设置移除当场原片。":"")+
                    (encode.IsChecked!=true?"\n不压制时不会直接上传或清理原片。":"");
            }
            foreach(var s in new[]{songs,encode,submit,archive})s.Click+=(_,__)=>Preview();
            Preview();
            var save=new Button{Content="核对并应用",HorizontalAlignment=HorizontalAlignment.Left};
            save.SetResourceReference(StyleProperty,"MacAccentButtonStyle");p.Children.Add(save);
            save.Click+=(_,__)=>{
                if(MessageBox.Show(w,result.Text+"\n确认使用这套设置吗？","下播流程",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                bool retain=archive.IsChecked==true;
                if(retain&&(!MaterialSettings.Enabled||!Directory.Exists(MaterialSettings.ArchiveRoot))){
                    if(!MaterialSettings.Choose(RecordingModeSettings.RecordingDirectory))return;
                }else if(!retain&&MaterialSettings.Enabled&&!MaterialSettings.Save(false,MaterialSettings.ArchiveRoot))return;
                if(submit.IsChecked!=true)AutoUploadCheckBox.IsChecked=false;
                Performances.IsChecked=songs.IsChecked;PerformanceOptions(sender,e);
                AutoCompressCheckBox.IsChecked=encode.IsChecked;
                AutoUploadCheckBox.IsChecked=submit.IsChecked;
                InitializeAutomationUI();w.Close();
            };
            w.ShowDialog();
        }

        private void PerformanceOptions(object sender,RoutedEventArgs e)
        {
            var o=VideoCompressSettings.Current;
            SendMusic.IsEnabled=Performances.IsChecked==true;
            if(!SendMusic.IsEnabled)SendMusic.IsChecked=false;
            o.AutoPerformances=Performances.IsChecked==true;
            o.PerformancesOnline=MatchMusic.IsChecked==true;
            o.PublishPerformances=SendMusic.IsChecked==true;
            VideoCompressSettings.Save();
        }

        private void AutoCompressCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (this.initializingAutomation) return;
            if (this.AutoCompressCheckBox.IsChecked is not bool b) return;
            VideoCompressSettings.Current.AutoCompressEnabled = b;
            UpdateAutomationHint();
            VideoCompressSettings.Save();
        }

        private void AutoUploadCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (this.initializingAutomation) return;
            if (this.AutoUploadCheckBox.IsChecked is not bool b) return;
            BiliUploadSettings.AutoUploadEnabled = b;
            UpdateAutomationHint();
        }
        private void NoIntro_Click(object sender,RoutedEventArgs e){
            if(initializingAutomation)return;
            if(NoIntroCheck.IsChecked==true && MessageBox.Show("开启后，符合条件但没有防撞视频的历史录播也会加入自动投稿。继续吗？",
                "确认自动投稿范围",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)
                NoIntroCheck.IsChecked=false;
            BiliUploadSettings.AllowMissingIntro=NoIntroCheck.IsChecked==true;
            UpdateAutomationHint();
        }
        void UpdateAutomationHint(){
            if(AutomationHint==null)return;
            AutomationHint.Text=AutoUploadCheckBox.IsChecked!=true?"关闭自动上传时，仍可在用户中心手动投稿。":
                (AutoCompressCheckBox.IsChecked==true?"等待压制完成。":"自动压制已关闭，只投稿已压好的成片，原片不会直接上传。")+
                (NoIntroCheck.IsChecked==true?"缺少防撞视频也会投稿。":"缺少防撞视频时保留文件，等待补齐。");
        }

        private void AutoUploadTitleTemplateBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (this.initializingAutomation) return;
            BiliUploadSettings.VideoTitleTemplate = this.AutoUploadTitleTemplateBox.Text;
        }

        private void SaveMaterialToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (this.initializingAutomation) return;
            if (!SaveMaterialToggle.IsOn) MaterialSettings.Save(false, MaterialSettings.ArchiveRoot);
            else if (!MaterialSettings.Choose(RecordingModeSettings.RecordingDirectory))
                MaterialSettings.Save(true, null);
            InitializeAutomationUI();
        }

        void ArchiveGrouping(object sender,RoutedEventArgs e){
            if(!MaterialSettings.Save(MaterialSettings.Enabled,MaterialSettings.ArchiveRoot,ArchiveByMonth.IsChecked==true))
                ArchiveByMonth.IsChecked=MaterialSettings.ByMonth;
        }

        private void PickMaterial_Click(object sender, RoutedEventArgs e)
        {
            MaterialSettings.Choose(RecordingModeSettings.RecordingDirectory);
            InitializeAutomationUI();
        }

        // ==================== 录制画质 ====================
        private void InitializeQualityComboBox()
        {
            if (this.QualityComboBox is null) return;

            this.initializingQuality = true;
            try
            {
                this.QualityComboBox.ItemsSource = QualityOptions;

                var session = kirakira.WPF.Services.UserSessionStore.Load();
                var loggedIn = session is not null;
                this.QualityComboBox.IsEnabled = loggedIn;

                if (!loggedIn)
                {
                    this.QualityComboBox.SelectedIndex = 0;
                    if (this.QualityHintText is not null)
                        this.QualityHintText.Text = "未登录：默认 720p 超清，无法修改。";
                    if (this.globalConfig is { } cfg) cfg.RecordingQuality = QualityOptions[0].Value;
                }
                else
                {
                    var current = this.globalConfig?.RecordingQuality;
                    var normalized = NormalizeQualityValue(current);

                    // 老配置里只写了纯数字（等同 AVC 限定），这里升级成 AVC+HEVC 双档
                    if (this.globalConfig is { } cfg && !string.Equals(normalized, current, StringComparison.Ordinal))
                    {
                        cfg.RecordingQuality = normalized;
                        logger.Information("录制画质已升级为 AVC/HEVC 双编码：{Value}", normalized);
                    }

                    this.QualityComboBox.SelectedIndex = QualityFromConfig(normalized);
                    if (this.QualityHintText is not null)
                        this.QualityHintText.Text = "已登录：可自由切换录制画质（自动兼容 AVC / HEVC）。";
                }

                this.QualityComboBox.SelectionChanged -= this.QualityComboBox_SelectionChanged;
                this.QualityComboBox.SelectionChanged += this.QualityComboBox_SelectionChanged;
            }
            finally
            {
                this.initializingQuality = false;
            }
        }

        private void QualityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (this.initializingQuality) return;
            if (this.QualityComboBox is null || !this.QualityComboBox.IsEnabled) return;
            if (this.globalConfig is not { } cfg) return;
            if (this.QualityComboBox.SelectedItem is not QualityOption opt) return;

            cfg.RecordingQuality = opt.Value;
            logger.Debug("录制画质已设置为 {Value}", opt.Value);
        }

        /// <summary>把只写了纯数字的老配置升级成「AVC + HEVC」双档；已经自己配过编码的不动。</summary>
        private static string NormalizeQualityValue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return QualityOptions[0].Value;

            var tokens = value!.Split(new[] { ',', '，', '、', ' ' }, StringSplitOptions.RemoveEmptyEntries);

            // 已经显式指定了 avcXXX / hevcXXX，或本来就是多档组合 —— 尊重用户设置
            foreach (var t in tokens)
            {
                if (t.StartsWith("avc", StringComparison.OrdinalIgnoreCase) ||
                    t.StartsWith("hevc", StringComparison.OrdinalIgnoreCase))
                    return value;
            }
            if (tokens.Length > 1) return value;

            var idx = QualityFromConfig(value);
            return idx >= 0 && idx < QualityOptions.Length ? QualityOptions[idx].Value : QualityOptions[0].Value;
        }

        private static int QualityFromConfig(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return 0;
            var first = value!.Split(',')[0].Trim();
            first = System.Text.RegularExpressions.Regex.Replace(first, @"^(avc|hevc)", "",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!int.TryParse(first, out var qn)) return 0;
            return qn switch { 400 => 1, 10000 => 2, 15000 => 3, 20000 => 4, 30000 => 5, _ => 0 };
        }

        // ==================== 文件名模板 默认 / 自定义 ====================
        public bool IsCustomFileNameTemplate
        {
            get => this.isCustomFileNameTemplate;
            set
            {
                if (this.isCustomFileNameTemplate == value) return;
                this.isCustomFileNameTemplate = value;
                this.OnPropertyChanged();
                this.OnPropertyChanged(nameof(this.IsDefaultFileNameTemplate));

                // 勾选"默认" → 恢复模板默认值
                if (!value && !this.suppressFileNameCheckBoxEvent && this.globalConfig is { } cfg)
                {
                    try
                    {
                        cfg.HasFileNameRecordTemplate = false;
                        var def = kirakira.Core.Config.V3.DefaultConfig.Instance.FileNameRecordTemplate;
                        if (this.FileNameTemplateTextBox is not null && this.FileNameTemplateTextBox.Text != def)
                            this.FileNameTemplateTextBox.Text = def;
                    }
                    catch { }
                }
            }
        }

        public bool IsDefaultFileNameTemplate
        {
            get => !this.isCustomFileNameTemplate;
            set => this.IsCustomFileNameTemplate = !value;
        }

        private void InitializeFileNameTemplateUI()
        {
            if (this.globalConfig is null) return;
            try
            {
                var currentTemplate = this.globalConfig.FileNameRecordTemplate;
                var defaultTemplate = kirakira.Core.Config.V3.DefaultConfig.Instance.FileNameRecordTemplate;

                // 只要值与默认一致 或 没有自定义，就算作"默认"
                var custom = this.globalConfig.HasFileNameRecordTemplate
                             && !string.IsNullOrWhiteSpace(currentTemplate)
                             && !string.Equals(currentTemplate, defaultTemplate, StringComparison.Ordinal);
                this.suppressFileNameCheckBoxEvent = true;
                try
                {
                    this.isCustomFileNameTemplate = custom;
                    this.OnPropertyChanged(nameof(this.IsCustomFileNameTemplate));
                    this.OnPropertyChanged(nameof(this.IsDefaultFileNameTemplate));
                }
                finally
                {
                    this.suppressFileNameCheckBoxEvent = false;
                }

                var value = this.globalConfig.FileNameRecordTemplate
                            ?? kirakira.Core.Config.V3.DefaultConfig.Instance.FileNameRecordTemplate;
                if (this.FileNameTemplateTextBox is not null && this.FileNameTemplateTextBox.Text != value)
                    this.FileNameTemplateTextBox.Text = value;
            }
            catch { }
        }

        private void FileNameTemplateTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            this.SaveFileNameTemplateInternal(tb.Text ?? string.Empty);
        }

        private void FileNameTemplateTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is not TextBox tb) return;
            this.fileNameTemplateSaveTimer ??= new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(800),
            };
            this.fileNameTemplateSaveTimer.Stop();
            this.fileNameTemplateSaveTimer.Tick -= this.FileNameTemplateSaveTimer_Tick;
            this.fileNameTemplateSaveTimer.Tick += this.FileNameTemplateSaveTimer_Tick;
            this.fileNameTemplateSaveTimer.Tag = tb.Text;
            this.fileNameTemplateSaveTimer.Start();
        }

        private void FileNameTemplateSaveTimer_Tick(object? sender, EventArgs e)
        {
            this.fileNameTemplateSaveTimer?.Stop();
            if (this.fileNameTemplateSaveTimer?.Tag is not string value) return;
            this.SaveFileNameTemplateInternal(value);
        }

        private void SaveFileNameTemplateInternal(string newValue)
        {
            if (this.globalConfig is not { } cfg) return;
            try
            {
                var prop = cfg.GetType().GetProperty("OptionalFileNameRecordTemplate");
                if (prop is null) return;
                SetOptionalValue(cfg, prop, newValue);

                // 与默认值对比：相同 → 视为默认；不同 → 视为自定义
                var def = kirakira.Core.Config.V3.DefaultConfig.Instance.FileNameRecordTemplate;
                var isDefault = string.Equals(newValue, def, StringComparison.Ordinal);

                this.suppressFileNameCheckBoxEvent = true;
                try
                {
                    this.isCustomFileNameTemplate = !isDefault;
                    this.OnPropertyChanged(nameof(this.IsCustomFileNameTemplate));
                    this.OnPropertyChanged(nameof(this.IsDefaultFileNameTemplate));
                }
                finally
                {
                    this.suppressFileNameCheckBoxEvent = false;
                }
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "保存文件名模板失败");
            }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void TestFileNameTemplate_Button_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            if (this.globalConfig is not { } config) return;
            try
            {
                var output = await Task.Run(() =>
                {
                    var generator = new FileNameGenerator(config, null);
                    return generator.CreateFilePath(fileNameTestData);
                });
                this.FileNameTestResultArea.Visibility = Visibility.Visible;
                this.FileNameTestResultArea.DataContext = output;
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "测试文件名模板失败");
            }
        }

        // ==================== Cookie 默认 / 自定义 ====================
        public bool IsCustomCookie
        {
            get => this.isCustomCookie;
            set
            {
                if (this.isCustomCookie == value) return;
                this.isCustomCookie = value;
                this.OnPropertyChanged();
                this.OnPropertyChanged(nameof(this.IsDefaultCookie));

                if (!value && !this.suppressCookieCheckBoxEvent)
                {
                    try
                    {
                        var session = kirakira.WPF.Services.UserSessionStore.Load();
                        var cookie = session?.Cookie ?? string.Empty;
                        this.SetConfigCookie(cookie);
                        if (this.CookieTextBox is not null && this.CookieTextBox.Text != cookie)
                            this.CookieTextBox.Text = cookie;
                    }
                    catch { }
                }

                this.RefreshCookieUI();
            }
        }

        public bool IsDefaultCookie
        {
            get => !this.isCustomCookie;
            set => this.IsCustomCookie = !value;
        }

        private void InitializeCookieUI()
        {
            if (this.globalConfig is null) return;
            try
            {
                var session = kirakira.WPF.Services.UserSessionStore.Load();
                var cookie = this.globalConfig.Cookie ?? string.Empty;

                bool custom;
                if (string.IsNullOrWhiteSpace(cookie))
                    custom = false;
                else if (session is not null && !string.IsNullOrWhiteSpace(session.Cookie)
                         && string.Equals(cookie, session.Cookie, StringComparison.Ordinal))
                    custom = false;
                else
                    custom = true;

                this.suppressCookieCheckBoxEvent = true;
                try
                {
                    this.isCustomCookie = custom;
                    this.OnPropertyChanged(nameof(this.IsCustomCookie));
                    this.OnPropertyChanged(nameof(this.IsDefaultCookie));
                }
                finally
                {
                    this.suppressCookieCheckBoxEvent = false;
                }

                if (this.CookieTextBox is not null && this.CookieTextBox.Text != cookie)
                    this.CookieTextBox.Text = cookie;

                this.RefreshCookieUI();
            }
            catch { }
        }

        private void RefreshCookieUI()
        {
            try
            {
                if (this.CookieStatusText is null || this.globalConfig is null) return;
                var session = kirakira.WPF.Services.UserSessionStore.Load();
                var cookie = this.globalConfig.Cookie ?? string.Empty;

                if (string.IsNullOrWhiteSpace(cookie))
                {
                    this.CookieStatusText.Text = "当前：Cookie 为空";
                    this.CookieStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MacDangerBrush");
                }
                else if (session is not null && !string.IsNullOrWhiteSpace(session.Cookie)
                         && string.Equals(cookie, session.Cookie, StringComparison.Ordinal))
                {
                    this.CookieStatusText.Text = "当前：使用登录用户的 Cookie";
                    this.CookieStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MacSuccessBrush");
                }
                else
                {
                    this.CookieStatusText.Text = "当前：手动填写的 Cookie";
                    this.CookieStatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "MacWarningBrush");
                }
            }
            catch { }
        }

        private void CookieTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (this.globalConfig is not { } cfg) return;
            if (sender is not TextBox tb) return;
            var value = tb.Text ?? string.Empty;
            try
            {
                this.SetConfigCookie(value);
                var session = kirakira.WPF.Services.UserSessionStore.Load();
                var isDefault = session is not null
                                && !string.IsNullOrWhiteSpace(session.Cookie)
                                && string.Equals(value, session.Cookie, StringComparison.Ordinal);

                this.suppressCookieCheckBoxEvent = true;
                try
                {
                    this.isCustomCookie = !isDefault;
                    this.OnPropertyChanged(nameof(this.IsCustomCookie));
                    this.OnPropertyChanged(nameof(this.IsDefaultCookie));
                }
                finally
                {
                    this.suppressCookieCheckBoxEvent = false;
                }

                this.RefreshCookieUI();
            }
            catch { }
        }

        private void ResetCookie_Click(object sender, RoutedEventArgs e)
        {
            if (this.globalConfig is not { } cfg) return;
            var session = kirakira.WPF.Services.UserSessionStore.Load();
            var cookie = session?.Cookie ?? string.Empty;

            try
            {
                this.SetConfigCookie(cookie);
                if (this.CookieTextBox is not null) this.CookieTextBox.Text = cookie;

                this.suppressCookieCheckBoxEvent = true;
                try
                {
                    this.isCustomCookie = false;
                    this.OnPropertyChanged(nameof(this.IsCustomCookie));
                    this.OnPropertyChanged(nameof(this.IsDefaultCookie));
                }
                finally
                {
                    this.suppressCookieCheckBoxEvent = false;
                }

                this.RefreshCookieUI();
            }
            catch { }
        }

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void TestCookie_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            try
            {
                if (this.httpApiClient is null)
                {
                    MessageBox.Show("Cookie 测试客户端不可用", "Cookie Test",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var (ok, msg) = await this.httpApiClient.TestCookieAsync().ConfigureAwait(false);
                MessageBox.Show(msg, ok ? "Cookie Test - Succeed" : "Cookie Test - Failed",
                    MessageBoxButton.OK,
                    ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "Exception in TestCookie");
                MessageBox.Show(ex.ToString(), "Cookie Test - Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ==================== 辅助 ====================
        private void SetConfigCookie(string cookie)
        {
            if (this.globalConfig is not { } cfg) return;
            try
            {
                var prop = cfg.GetType().GetProperty("OptionalCookie");
                if (prop is null) return;
                SetOptionalValue(cfg, prop, cookie);
            }
            catch { }
        }

        private static void SetOptionalValue(object config, System.Reflection.PropertyInfo prop, string value)
        {
            var optType = prop.PropertyType;
            var implicitOp = optType.GetMethod("op_Implicit", new[] { typeof(string) });
            object? optValue = implicitOp is not null
                ? implicitOp.Invoke(null, new object[] { value })
                : Activator.CreateInstance(optType, new object[] { value });
            if (optValue is not null)
                prop.SetValue(config, optValue);
        }
    }
}
