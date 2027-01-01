using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using kirakira.Core.Api.Http;
using kirakira.WPF.Services;
using QRCoder;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Windows.Controls;
using Serilog;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class UserPage
    {
        private static readonly ILogger logger = Log.ForContext<UserPage>();

        private readonly LoginApiClient loginApiClient = new();
        private CancellationTokenSource? qrPollingCts;
        private string? _streamerFolder;

        private readonly bool loginOnly;
        public UserPage() : this(false) { }

        internal UserPage(bool loginOnly)
        {
            this.InitializeComponent();
            this.loginOnly = loginOnly;
            this.Loaded += this.UserPage_Loaded;
            this.Unloaded += this.UserPage_Unloaded;
            if (loginOnly)
            {
                this.CancelSwitch.Content = "退出软件";
                return;
            }
            this.InitializeTidComboBox();
            SpeedCap.SelectedIndex=Math.Max(0,Array.IndexOf(new[]{0,1,2,4,8,16},BiliUploadSettings.LimitMiB));
            draftTimer.Tick+=(_,__)=>FlushDraft();Unloaded+=(_,__)=>FlushDraft();
            foreach(var box in new[]{TitleBox,TagsBox,DescBox,SourceBox})box.TextChanged+=QueueDraft;
            TidComboBox.SelectionChanged+=QueueDraft;
            foreach(System.Windows.Controls.Primitives.ToggleButton box in new System.Windows.Controls.Primitives.ToggleButton[]{CopyrightZizhiRadio,CopyrightZhuanzaiRadio,NoReprintCheckBox,CloseDanmuCheckBox,CloseReplyCheckBox})box.Click+=QueueDraft;
            checkAccount.Tick+=(_,__)=>_ = CheckLogin();
        }

        internal enum ViewMode { Profile, Upload, Messages, Switch }
        private ViewMode mode;

        private int qrGeneration;
        internal string SectionTitle => this.mode switch
        {
            ViewMode.Upload => "投稿中心",
            ViewMode.Messages => "消息",
            ViewMode.Switch => "切换账号",
            _ => "我的"
        };

        internal void SelectMode(ViewMode next)
        {
            if (this.mode == ViewMode.Switch && next != ViewMode.Switch)
            {
                this.qrGeneration++;
                this.StopQrPolling();
            }
            if (mode != next) { tab = next == ViewMode.Profile ? "/upload/video" : ""; ResetAccountPages(); }
            this.mode = next;
            if (this.IsLoaded) this.RefreshLoginState();
        }

        private CancellationTokenSource? accountRequest;
        private string tab = "/upload/video";
        private readonly System.Collections.Generic.Stack<string> cursors = new();
        private string offset = "";
        private void ResetAccountPages()
        {
            offset = "";
            cursors.Clear();
        }
        private static readonly HttpClient accountHttp = new(new HttpClientHandler
        {
            UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        }) { Timeout = TimeSpan.FromSeconds(16) };

        private void CloseSpace()
        {
            accountRequest?.Cancel();
            accountRequest?.Dispose();
            accountRequest = null;
            SpaceHost.Content = null;
            AccountLoading.Visibility = Visibility.Visible;
        }
        private void FitProfile(object sender,SizeChangedEventArgs e)
        {
            Metrics.Visibility = e.NewSize.Width < 680 ? Visibility.Collapsed : Visibility.Visible;
            SearchBar.Width = e.NewSize.Width < 560 ? 165 : 220;
            AccountColumn.Width = new GridLength(0,GridUnitType.Star);
        }
        private WrapPanel? accountCards;
        private void SearchNow(object sender,RoutedEventArgs e)
        {
            AccountSearch.Focus();
            FilterSubmissions();
        }
        private void SearchKey(object sender,System.Windows.Input.KeyEventArgs e)
        {
            if(e.Key==System.Windows.Input.Key.Escape) AccountSearch.Clear();
            else if(e.Key!=System.Windows.Input.Key.Enter) return;
            FilterSubmissions();
            e.Handled=true;
        }
        private void SearchCards(object sender,TextChangedEventArgs e) => FilterSubmissions();
        private void FilterSubmissions()
        {
            if (accountCards == null) return;
            foreach (FrameworkElement card in accountCards.Children)
                card.Visibility = (card.Tag?.ToString() ?? "").IndexOf(AccountSearch.Text.Trim(),StringComparison.OrdinalIgnoreCase) >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        private async Task MetricsAsync(UserSession session,CancellationToken token)
        {
            try
            {
                var data = await AccountData("https://api.bilibili.com/x/web-interface/card?mid="+session.Uid,session,token);
                Metric0.Text = data["archive_count"]?.ToString() ?? "—";
                Metric1.Text = data.SelectToken("card.attention")?.ToString() ?? "—";
                Metric2.Text = data["follower"]?.ToString() ?? "—";
            }
            catch { }
        }
        private void Profile_Click(object sender, RoutedEventArgs e)
        {
            ResetAccountPages();
            tab = (string)((Button)sender).Tag;
            RefreshLoginState();
        }
        private void SpaceBack_Click(object sender, RoutedEventArgs e)
        {
            ResetAccountPages();
            tab = "";
            RefreshLoginState();
        }
        private static async Task<JToken> AccountData(string url, UserSession account, CancellationToken token)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,url);
            req.Headers.Referrer = new Uri("https://www.bilibili.com/");
            req.Headers.TryAddWithoutValidation("Cookie",account.Cookie);
            req.Headers.TryAddWithoutValidation("User-Agent","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");
            using var response = await accountHttp.SendAsync(req,token);
            var json = JObject.Parse(await response.Content.ReadAsStringAsync());
            token.ThrowIfCancellationRequested();
            if ((int?)json["code"] != 0) throw new InvalidOperationException((string?)json["message"] ?? "加载失败");
            return json["data"] as JObject ?? new JObject();
        }
        private async Task OpenSpaceAsync(UserSession account)
        {
            accountRequest = new CancellationTokenSource();
            var token = accountRequest.Token;
            SpaceStatus.Text = "正在读取…";
            var list = new StackPanel();
            Metric0.Text = Metric1.Text = Metric2.Text = "—";
            _ = MetricsAsync(account,token);
            AccountSearch.Clear();
            foreach (Button button in ProfileNav.Children)
            {
                bool active = (string)button.Tag == tab || (tab.StartsWith("fav:") && (string)button.Tag == "/favlist");
                button.IsEnabled = !active || tab.StartsWith("fav:");
                button.SetResourceReference(ForegroundProperty,active ? "MacAccentBrush" : "MacTextPrimaryBrush");
            }
            var cards = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
            accountCards = cards;
            cards.SizeChanged += (_,e) =>
            {
                if (!e.WidthChanged || e.NewSize.Width < 1) return;
                var columns = Math.Max(1,(int)((e.NewSize.Width+20)/240));
                cards.ItemWidth = Math.Floor(e.NewSize.Width/columns);
                foreach (Button card in cards.Children)
                    ((Grid)card.Content).Height = Math.Max(1,(cards.ItemWidth-20)*9/16);
            };
            var scroll = new ScrollViewer { Tag="AccountList", VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
            void Row(string title, string? detail = null, Action? click = null)
            {
                var body = new StackPanel { Margin = new Thickness(6,10,6,10) };
                var text = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                text.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
                body.Children.Add(text);
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    var more = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,6,0,0), LineHeight = 21 };
                    more.SetResourceReference(ForegroundProperty,"MacTextSecondaryBrush");
                    body.Children.Add(more);
                }
                if (click == null) list.Children.Add(body);
                else
                {
                    var button = new Button { Content = body, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
                    button.SetResourceReference(StyleProperty, "MacQuietButtonStyle");
                    button.Click += (_,__) => click();
                    list.Children.Add(button);
                }
            }
            void Video(JToken video)
            {
                var id = (string?)video["bvid"] ?? (string?)video.SelectToken("history.bvid") ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(id,"^BV[a-zA-Z0-9]{10}$")) return;
                if (cards.Parent == null) list.Children.Add(cards);
                var title = (string?)video["title"] ?? id;
                var url = LiveEmoticon.LiveImage((string?)video["cover"] ?? (string?)video["pic"]);
                var frame = new Grid { Height = 143, ClipToBounds = true };
                frame.SizeChanged += (_,e) => frame.Clip = new System.Windows.Media.RectangleGeometry(new Rect(e.NewSize),6,6);
                if (url != null) frame.Children.Add(new Image { Source = new BitmapImage(url), Stretch = System.Windows.Media.Stretch.UniformToFill });
                var duration = (int?)video["duration"] ?? 0;
                var viewed = (int?)video["progress"] ?? 0;
                string Time(int secs) => $"{secs/60:00}:{secs%60:00}";
                frame.Children.Add(new TextBlock { Text = viewed < 0 ? "已看完" : duration > 0 ? (viewed > 0 ? Time(viewed)+"/" : "")+Time(duration) : (string?)video["duration_text"], Background = System.Windows.Media.Brushes.Black, Opacity=.8, Foreground=System.Windows.Media.Brushes.White, FontSize=12, Margin=new Thickness(8),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom });
                var card = new Button {
                    Tag=title, ToolTip=title, Content=frame, Margin=new Thickness(0,0,20,24),
                    Template=(ControlTemplate)FindResource("MyVideoTile"), FocusVisualStyle=null,
                    Cursor=System.Windows.Input.Cursors.Hand, HorizontalAlignment=HorizontalAlignment.Stretch
                };
                System.Windows.Automation.AutomationProperties.SetName(card,title);
                card.Click += (_,__) => RootPage.Current?.OpenVideo(id);
                cards.Children.Add(card);
            }
            try
            {
                const string api = "https://api.bilibili.com/x/";
                if (mode == ViewMode.Messages)
                {
                    Row("消息中心", "最近通知");
                    Row("回复我的",null,()=> { tab = ""; RefreshLoginState(); });
                    Row("收到的赞",null,()=> { tab = "like"; RefreshLoginState(); });
                    Row("@我的",null,()=> { tab = "at"; RefreshLoginState(); });
                    var category = tab == "like" || tab == "at" ? tab : "reply";
                    var data = await AccountData(api+$"msgfeed/{category}?platform=web&build=0",account,token);
                    foreach (var msg in data["items"] as JArray ?? data.SelectToken("total.items") as JArray ?? new JArray())
                    {
                        var id = (string?)msg.SelectToken("item.uri") ?? "";
                        var bv = System.Text.RegularExpressions.Regex.Match(id,"BV[a-zA-Z0-9]{10}");
                        Row((string?)msg.SelectToken("user.nickname") ?? (string?)msg.SelectToken("users[0].nickname") ?? (category == "like" ? "收到赞" : "回复"), (string?)msg.SelectToken("item.source_content") ?? (string?)msg.SelectToken("item.title") ?? (string?)msg.SelectToken("item.content"), bv.Success ? () => RootPage.Current?.OpenVideo(bv.Value) : null);
                    }
                    if (list.Children.Count == 4) Row("暂无通知");
                }
                else
                {
                    string cursor=offset;
                    string? next=null;
                    var ids=new System.Collections.Generic.HashSet<string>();
                    for(int batch=0;batch<5;batch++)
                    {
                        var data=await DynamicsPage.GetFeedAsync(account.Uid,cursor,account.Cookie,token);
                        token.ThrowIfCancellationRequested();
                        if((int?)data["code"]!=0)throw new InvalidOperationException((string?)data["message"]);
                        foreach(var item in data.SelectToken("data.items") as JArray??new JArray())
                        {
                            if(item.SelectToken("modules.module_dynamic.major.archive") is JObject video &&
                               (long?)item.SelectToken("modules.module_author.mid")==account.Uid &&
                               (string?)item["type"]!="DYNAMIC_TYPE_FORWARD" && ids.Add((string?)video["bvid"]??"")) Video(video);
                        }
                        next=(string?)data.SelectToken("data.offset");
                        if((bool?)data.SelectToken("data.has_more")!=true || string.IsNullOrEmpty(next) || next==cursor){next=null;break;}
                        if(cards.Children.Count>=12)break;
                        cursor=next!;
                    }
                    if (cursors.Count > 0) Row("‹ 上一页",null,()=> { offset = cursors.Pop(); RefreshLoginState(); });
                    if (!string.IsNullOrEmpty(next) && next != offset)
                        Row("更早投稿 ›",null,()=> { cursors.Push(offset); offset = next!; RefreshLoginState(); });
                }
                if (list.Children.Count == 0) Row("暂无可见内容");
                FilterSubmissions();
                SpaceHost.Content = scroll;
                AccountLoading.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { if (!token.IsCancellationRequested)
                {
                    if (list.Children.Count > 0)
                    {
                        Row("暂时无法读取更多内容，请刷新重试");
                        FilterSubmissions();
                SpaceHost.Content = scroll;
                        AccountLoading.Visibility = Visibility.Collapsed;
                    }
                    else SpaceStatus.Text = "无法加载 · " + ex.Message;
                } }
        }

        private void AccountSettings_Click(object sender, RoutedEventArgs e) => RootPage.Current?.NavigateToPage("SettingsPage");
        private void CancelSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (this.loginOnly) Window.GetWindow(this)?.Close();
            else RootPage.Current?.NavigateToPage("SettingsPage");
        }
        private void RetrySpace_Click(object sender, RoutedEventArgs e) => this.RefreshLoginState();

        readonly System.Windows.Threading.DispatcherTimer checkAccount=new(){Interval=TimeSpan.FromMinutes(5)};
        bool probing;
        async Task CheckLogin(){
            if(loginOnly||mode!=ViewMode.Upload||!IsLoaded||probing)return;
            var current=UserSessionStore.Load();
            probing=true;
            try{
                var result=await BiliUploadService.LoginStatus(current);
                if(IsLoaded&&mode==ViewMode.Upload&&current?.Uid==UserSessionStore.Load()?.Uid)
                    AccountValidity.Text=result;
            }catch{AccountValidity.Text="登录状态暂无法确认";}finally{probing=false;}
        }
        void UploadChanged(object? sender,System.ComponentModel.PropertyChangedEventArgs e){
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(()=>{if(IsLoaded)RefreshAutoUploadStatus();}));
        }
        private void UserPage_Loaded(object sender, RoutedEventArgs e)
        {
            if(!loginOnly){
                BiliUploadSession.Instance.PropertyChanged+=UploadChanged;
                BiliUploadQueue.Instance.PropertyChanged+=UploadChanged;
            }
            this.RefreshLoginState();
        }

        private void UserPage_Unloaded(object sender, RoutedEventArgs e)
        {
            checkAccount.Stop();
            if(!loginOnly){
                BiliUploadSession.Instance.PropertyChanged-=UploadChanged;
                BiliUploadQueue.Instance.PropertyChanged-=UploadChanged;
            }
            this.StopQrPolling();
            this.qrGeneration++;
            this.CloseSpace();
            if (this.mode == ViewMode.Switch) this.mode = ViewMode.Profile;
        }

        private void RefreshLoginState()
        {
            checkAccount.Stop();
            var session = UserSessionStore.Load();
            if(draftKey.Length!=0&&session?.Uid!=draftUid){
                FlushDraft();draftUid=null;draftKey="";dirtyDraft=false;
                PickedFileText.Text="";_coverPath=null;coverVersion++;CoverPreview.Source=null;
                TitleBox.Clear();TagsBox.Clear();DescBox.Clear();SourceBox.Clear();_streamerFolder=null;
                UpdateUploadPreview();
            }
            this.CloseSpace();
            this.CancelSwitch.Visibility = this.loginOnly || this.mode == ViewMode.Switch ? Visibility.Visible : Visibility.Collapsed;
            if (session is not null && this.mode != ViewMode.Switch)
            {
                this.ShowLoggedIn(session);
                this.StopQrPolling();
            }
            else
            {
                this.ShowNotLoggedIn();
                _ = this.RefreshQrCodeAsync();
            }
        }

        private void ShowLoggedIn(UserSession session)
        {
            if (this.loginOnly)
            {
                this.UpdateRootPageIcon();
                Window.GetWindow(this).DialogResult=true;
                return;
            }
            this.qrGeneration++;
            this.CancelSwitch.Visibility = Visibility.Collapsed;
            this.NotLoggedInPanel.Visibility = Visibility.Collapsed;
            var upload = this.mode == ViewMode.Upload;
            if (mode==ViewMode.Profile) tab="/upload/video";
            SearchBar.Visibility = mode == ViewMode.Profile ? Visibility.Visible : Visibility.Collapsed;
            this.ProfileNav.Visibility = this.mode == ViewMode.Profile ? Visibility.Visible : Visibility.Collapsed;
            this.SpacePanel.Visibility = upload ? Visibility.Collapsed : Visibility.Visible;
            this.UploadPanel.Visibility = upload ? Visibility.Visible : Visibility.Collapsed;
            if (!upload) _ = this.OpenSpaceAsync(session);
            this.LoggedInPanel.Visibility = Visibility.Visible;

            this.AvatarImage.Source = null;
            this.UsernameText.Text = session.Username;
            this.UidText.Text = "UID: " + session.Uid;
            _ = this.LoadAvatarAsync(session.AvatarUrl);

            this.UpdateRootPageIcon();

            if (upload)
            {
                AccountValidity.Text="正在核对登录状态…";
                _=CheckLogin();checkAccount.Start();
                this.AutoUploadBox.IsChecked = BiliUploadSettings.AutoUploadEnabled;
                this.RefreshAutoUploadStatus();
            }

        }

        private void ShowNotLoggedIn()
        {
            this.NotLoggedInPanel.Visibility = Visibility.Visible;
            this.LoggedInPanel.Visibility = Visibility.Collapsed;
        }

        private async Task LoadAvatarAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try
            {
                using var client = new HttpClient();
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");
                client.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");
                var bytes = await client.GetByteArrayAsync(url).ConfigureAwait(false);

                await this.Dispatcher.InvokeAsync(() =>
                {
                    var image = new BitmapImage();
                    using (var ms = new MemoryStream(bytes))
                    {
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = ms;
                        image.EndInit();
                    }
                    image.Freeze();
                    if (UserSessionStore.Load()?.AvatarUrl == url) this.AvatarImage.Source = image;
                });
            }
            catch (Exception ex)
            {
                logger.Debug(ex, "加载用户头像失败");
            }
        }

        private async Task RefreshQrCodeAsync()
        {
            this.StopQrPolling();
            var generation = ++this.qrGeneration;
            this.QrLoading.IsActive = true;
            this.QrLoading.Visibility = Visibility.Visible;
            this.QrExpiredOverlay.Visibility = Visibility.Collapsed;
            this.QrStatusText.Text = "正在加载二维码...";

            try
            {
                var (url, key) = await this.loginApiClient.GenerateQrCodeAsync().ConfigureAwait(true);
                if (generation != this.qrGeneration || !this.IsLoaded) return;
                this.RenderQrCode(url);

                this.QrLoading.IsActive = false;
                this.QrLoading.Visibility = Visibility.Collapsed;
                this.QrStatusText.Text = "请使用哔哩哔哩手机客户端扫码";

                this.StartQrPolling(key);
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "生成二维码失败");
                this.QrLoading.IsActive = false;
                this.QrLoading.Visibility = Visibility.Collapsed;
                this.QrStatusText.Text = "生成二维码失败：" + ex.Message;
            }
        }

        private void RenderQrCode(string url)
        {
            var generator = new QRCodeGenerator();
            var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
            var png = new PngByteQRCode(data);
            var bytes = png.GetGraphic(10);

            var image = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = ms;
                image.EndInit();
            }
            image.Freeze();
            this.QrImage.Source = image;
        }

        private void StartQrPolling(string key)
        {
            this.qrPollingCts = new CancellationTokenSource();
            var token = this.qrPollingCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        await Task.Delay(2000, token).ConfigureAwait(false);
                        if (token.IsCancellationRequested) return;

                        var result = await this.loginApiClient.PollQrCodeAsync(key).ConfigureAwait(false);

                        await this.Dispatcher.InvokeAsync(() =>
                        {
                            if (result.IsWaiting)
                            {
                                this.QrStatusText.Text = "等待扫码";
                            }
                            else if (result.IsScanned)
                            {
                                this.QrStatusText.Text = "已扫码，请在手机上确认";
                            }
                        });

                        if (result.IsExpired)
                        {
                            await this.Dispatcher.InvokeAsync(() =>
                            {
                                this.QrStatusText.Text = "二维码已失效";
                                this.QrExpiredOverlay.Visibility = Visibility.Visible;
                            });
                            return;
                        }

                        if (result.IsSuccess)
                        {
                            await this.HandleLoginSuccessAsync(result.Cookie, token).ConfigureAwait(false);
                            return;
                        }
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    logger.Warning(ex, "轮询二维码状态失败");
                }
            }, token);
        }

        private async Task HandleLoginSuccessAsync(string cookie, CancellationToken token)
        {
            try
            {
                var userInfo = await this.loginApiClient.GetUserInfoAsync(cookie).ConfigureAwait(false);

                var session = new UserSession
                {
                    Uid = userInfo.Uid,
                    Username = userInfo.Username,
                    AvatarUrl = userInfo.AvatarUrl,
                    Cookie = cookie,
                    LoginTime = DateTimeOffset.Now,
                };

                await this.Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || !this.IsLoaded) return;
                    UserSessionStore.Save(session);
                    this.ApplySessionToConfig(session);
                    if (this.mode == ViewMode.Switch) this.mode = ViewMode.Profile;
                    this.ShowLoggedIn(session);
                });
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "登录失败");
                await this.Dispatcher.InvokeAsync(() =>
                {
                    this.QrStatusText.Text = "登录失败：" + ex.Message;
                });
            }
        }

        private void StopQrPolling()
        {
            try { this.qrPollingCts?.Cancel(); } catch { }
            try { this.qrPollingCts?.Dispose(); } catch { }
            this.qrPollingCts = null;
        }

        private void RefreshQr_Click(object sender, RoutedEventArgs e)
        {
            _ = this.RefreshQrCodeAsync();
        }

        internal static void Logout()
        {
            UserSessionStore.Clear();
            ClearSessionFromConfig();
            RootPage.Current?.UpdateUserIcon();
        }

        private void UpdateRootPageIcon()
        {
            try
            {
                if (Application.Current.MainWindow is NewMainWindow mw && mw.RootPage is RootPage root)
                {
                    root.UpdateUserIcon();
                }
            }
            catch { }
        }

        // ============================================================
        // 登录成功后应用会话到 GlobalConfig
        // ============================================================
        private void ApplySessionToConfig(UserSession session)
        {
            try
            {
                var config = RootPage.ServiceProvider?.GetService(typeof(kirakira.Core.Config.V3.GlobalConfig)) as kirakira.Core.Config.V3.GlobalConfig;
                var recorder = RootPage.ServiceProvider?.GetService(typeof(kirakira.Core.IRecorder)) as kirakira.Core.IRecorder;
                if (config is null) return;

                config.Cookie = session.Cookie;
                config.RecordingQuality = "10000,hevc10000"; // 1080p 原画(高帧率)，AVC/HEVC 都接受
                recorder?.SaveConfig();

                logger.Information("登录后已自动设置 Cookie 与画质为 1080p 原画(高帧率)");
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "应用登录会话到配置失败");
            }
        }

        private static void ClearSessionFromConfig()
        {
            try
            {
                var config = RootPage.ServiceProvider?.GetService(typeof(kirakira.Core.Config.V3.GlobalConfig)) as kirakira.Core.Config.V3.GlobalConfig;
                var recorder = RootPage.ServiceProvider?.GetService(typeof(kirakira.Core.IRecorder)) as kirakira.Core.IRecorder;
                if (config is null) return;

                config.Cookie = string.Empty;
                config.RecordingQuality = "250,hevc250"; // 退回 720p 超清，AVC/HEVC 都接受
                recorder?.SaveConfig();

                logger.Information("已清除登录 Cookie，画质退回 720p 超清");
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "清除登录会话时出错");
            }
        }

        // ============================ 自动上传状态 ============================

        private void RefreshAutoUploadStatus()
        {
            try
            {
                var s = BiliUploadSession.Instance;
                this.AutoUploadStatusPanel.Visibility = this.AutoUploadBox.IsChecked == true
                    ? Visibility.Visible : Visibility.Collapsed;

                this.AutoUploadTitleText.Text = string.IsNullOrEmpty(s.Title) ? "（等待录播结束）" : s.Title;
                var q = BiliUploadQueue.Instance;
                if (!s.IsRunning && q.PendingCount > 0)
                    this.AutoUploadStageText.Text = "排队中（前面还有 " + q.PendingCount + " 个任务）";
                else
                    this.AutoUploadStageText.Text = string.IsNullOrEmpty(s.Stage) ? "空闲" : s.Stage;
                this.AutoUploadProgress.Value = s.Percent;
                this.AutoUploadResultText.Text = s.Result;
                this.AutoUploadResultText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
                    s.IsError ? "MacDangerBrush" : "MacSuccessBrush");
            }
            catch { }
        }

        private void ClearUploadStatus_Click(object sender, RoutedEventArgs e)
        {
            BiliUploadSession.Instance.Reset();
            this.RefreshAutoUploadStatus();
        }

        // ============================ B站上传 ============================

        private sealed class TidOption
        {
            public string DisplayName { get; set; } = string.Empty;
            public int Tid { get; set; }
            public override string ToString() => this.DisplayName;
        }

        private static readonly TidOption[] TidOptions = new[]
        {
            new TidOption { DisplayName = "自动匹配（推荐）", Tid = 0 },
            new TidOption { DisplayName = "娱乐", Tid = 5 },
            new TidOption { DisplayName = "音乐", Tid = 3 },
            new TidOption { DisplayName = "单机游戏", Tid = 17 },
            new TidOption { DisplayName = "网络游戏", Tid = 20 },
            new TidOption { DisplayName = "手机游戏", Tid = 21 },
            new TidOption { DisplayName = "生活", Tid = 160 },
        };

        private string? _coverPath;

        private void InitializeTidComboBox()
        {
            this.TidComboBox.ItemsSource = TidOptions;
            this.TidComboBox.SelectedIndex = 0;
        }

        private void AutoUploadBox_Changed(object sender, RoutedEventArgs e)
        {
            var auto = this.AutoUploadBox.IsChecked == true;

            this.AutoUploadStatusPanel.Visibility = auto ? Visibility.Visible : Visibility.Collapsed;
            this.RefreshAutoUploadStatus();
            BiliUploadSettings.AutoUploadEnabled = auto;
        }

                UploadOverrides CurrentPost()=>new UploadOverrides
                {
                    Title = this.TitleBox.Text.Trim(),
                    Desc = this.DescBox.Text,
                    Tags = this.TagsBox.Text.Trim(),
                    Tid = (this.TidComboBox.SelectedItem as TidOption)?.Tid ?? 0,
                    CoverPath = this._coverPath,
                    Copyright = this.CopyrightZizhiRadio.IsChecked == true ? 1 : 2,
                    Source = this.SourceBox.Text.Trim(),
                    NoReprint = this.NoReprintCheckBox.IsChecked == true,
                    CloseDanmu = this.CloseDanmuCheckBox.IsChecked == true,
                    CloseReply = this.CloseReplyCheckBox.IsChecked == true,
                };

        void OpenDesk(object sender,RoutedEventArgs e){
            FlushDraft();
            PostingCenter.Show(this,SelectRecording);
        }
        void EditPresets(object sender,RoutedEventArgs e)=>PostingCenter.Templates(this,UserSessionStore.Load()?.Uid??0);
        long? draftUid;
        bool dirtyDraft;
        string draftKey="";
        readonly System.Windows.Threading.DispatcherTimer draftTimer=new(){Interval=TimeSpan.FromMilliseconds(800)};
        void QueueDraft(object sender,RoutedEventArgs e){
            if(draftKey.Length==0||UserSessionStore.Load()?.Uid!=draftUid)return;
            dirtyDraft=true;draftTimer.Stop();draftTimer.Start();
        }
        void FlushDraft(){
            draftTimer.Stop();
            if(draftKey.Length==0)return;
            if(!dirtyDraft||draftUid.GetValueOrDefault()<=0||draftUid!=UserSessionStore.Load()?.Uid)return;
            try{
                PostingDesk.Save(draftUid.Value,new PostingDesk.Item{File=PickedFileText.Text,Fields=CurrentPost(),Key=draftKey});
                dirtyDraft=false;
            }catch{UploadStatusText.Text="草稿未能保存，请检查视频和磁盘空间。";}
        }
        void LoadDraft(string path){
            try{
                draftUid=UserSessionStore.Load()?.Uid;
                draftKey=RecognitionCache.Key("manual-1|"+draftUid+"|"+RecognitionCache.Version(path));
                var d=draftUid>0?PostingDesk.Read(draftUid.Value,draftKey)?.Fields:null;
                if(d==null&&RecognitionCache.TryRead(draftKey,out var json))d=Newtonsoft.Json.JsonConvert.DeserializeObject<UploadOverrides>(json);
                if(d==null)return;
                TitleBox.Text=d.Title??"";DescBox.Text=d.Desc??"";TagsBox.Text=d.Tags??"";SourceBox.Text=d.Source??"";
                CopyrightZizhiRadio.IsChecked=d.Copyright==1;CopyrightZhuanzaiRadio.IsChecked=d.Copyright!=1;
                NoReprintCheckBox.IsChecked=d.NoReprint;CloseDanmuCheckBox.IsChecked=d.CloseDanmu;CloseReplyCheckBox.IsChecked=d.CloseReply;
                TidComboBox.SelectedItem=TidComboBox.Items.OfType<TidOption>().FirstOrDefault(x=>x.Tid==d.Tid)??TidComboBox.Items[0];
                if(File.Exists(d.CoverPath)){coverVersion++;_coverPath=d.CoverPath;ShowCoverPreview(d.CoverPath!);}
                UploadStatusText.Text="已恢复这份录播的投稿草稿，请核对。";
            }catch(Exception){UploadStatusText.Text="无法恢复投稿草稿，请重新填写。";}
        }
        void LimitChanged(object sender,SelectionChangedEventArgs e){
            if(SpeedCap.IsLoaded&&SpeedCap.SelectedIndex>=0)BiliUploadSettings.LimitMiB=new[]{0,1,2,4,8,16}[SpeedCap.SelectedIndex];
        }
        private void PickRecording_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "选择录播文件", Filter = "录播文件|*.flv;*.mp4" };
            if(d.ShowDialog()==true)SelectRecording(d.FileName);
        }
        void SelectRecording(string path){
            FlushDraft();draftKey="";dirtyDraft=false;
            TitleBox.Clear();DescBox.Clear();SourceBox.Clear();TagsBox.Clear();
            PickedFileText.Text=path;
            TryAutoFillInfo(path);UpdateUploadPreview();
            _=LoadCoverPreviewAsync(path);LoadDraft(path);
            if(draftKey.Length>0){dirtyDraft=true;draftTimer.Stop();draftTimer.Start();}
        }

        private int coverVersion;
        private void EditRecordingCover(object sender,RoutedEventArgs e){
            string video=PickedFileText.Text;
            if(!System.IO.File.Exists(video)){MessageBox.Show("请先选择录播文件");return;}
            try{
                if(CoverDesigner.ShowEditor(this,CoverMatch.Preview(video),video))_=LoadCoverPreviewAsync(video);
            }catch(Exception ex){MessageBox.Show(ex.Message);}
        }
        private async Task LoadCoverPreviewAsync(string videoPath)
        {
            int id=++coverVersion;
            _coverPath=null;CoverPreview.Source=null;
            var scratch=CoverPlan.Scratch();
            try{
                var existing=await Task.Run(()=>SongCut.RecordingCover(Path.GetDirectoryName(videoPath)!,scratch,CancellationToken.None));
                if(id!=coverVersion)return;
                if(existing!=null){
                    ShowCoverPreview(existing);
                    return;
                }
                var match=CoverMatch.Preview(videoPath);
                var plan=CoverPlan.Load(match.Scope);
                var preview=plan.Mode==0?await VideoCoverExtractor.ExtractKeyframeAsync(videoPath):
                    await Task.Run(()=>plan.Generate(videoPath,scratch,match,CancellationToken.None));
                if(id==coverVersion && preview!=null)ShowCoverPreview(preview);
            }catch(Exception ex){logger.Debug(ex,"封面预览失败");}
            finally{CoverPlan.Clean(scratch);}
        }

        private void PickCover_Click(object sender, RoutedEventArgs e)
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "选择封面", Filter = "图片|*.jpg;*.jpeg;*.png;*.webp" };
            if (d.ShowDialog() == true)
            {
                coverVersion++;this._coverPath = d.FileName;QueueDraft(sender,e);
                this.ShowCoverPreview(d.FileName);
            }
        }

        private void ShowCoverPreview(string path)
        {
            try { var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                image.UriSource=new Uri(path);image.EndInit();image.Freeze();this.CoverPreview.Source=image; }
            catch { this.CoverPreview.Source = null; }
        }

        private void TryAutoFillInfo(string path)
        {
            try
            {
                var titleFolder = Path.GetDirectoryName(path);
                var streamerFolder = titleFolder == null ? null : Path.GetDirectoryName(titleFolder);
                this._streamerFolder = streamerFolder;

                var streamerName = string.Empty;
                if (streamerFolder != null)
                {
                    var folderName = Path.GetFileName(streamerFolder);
                    var dash = folderName.IndexOf('-');
                    if (dash > 0) streamerName = folderName.Substring(dash + 1);
                }
                var liveTitle = titleFolder == null ? string.Empty : Path.GetFileName(titleFolder);
                var date = File.GetLastWriteTime(path).ToString("yyyy年MM月dd日");
                this.TitleBox.Text = "【" + streamerName.Trim() + "】" + date + liveTitle.Trim();

                var tags = streamerFolder == null ? null : StreamerTagPresetStore.Get(streamerFolder);
                if (!string.IsNullOrEmpty(tags)) this.TagsBox.Text = tags;

                var desc = streamerFolder == null ? string.Empty : ReadDescTxtLocal(streamerFolder);
                if (!string.IsNullOrEmpty(desc)) this.DescBox.Text = desc;
                var preset=PostingDesk.Apply(UserSessionStore.Load()?.Uid??0,"录播",streamerName,liveTitle,CurrentPost());
                TitleBox.Text=preset.Title;TagsBox.Text=preset.Tags;DescBox.Text=preset.Desc;
            }
            catch { }
        }

        private void TitleBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            this.TitleCountText.Text = (this.TitleBox.Text?.Length ?? 0) + "/80";
        }

        /// <summary>显示实际会上传的文件（与 BiliUploadOrchestrator 取文件逻辑一致）。</summary>
        private void UpdateUploadPreview()
        {
            try
            {
                var flv = this.PickedFileText.Text;
                if (string.IsNullOrWhiteSpace(flv))
                {
                    this.UploadFilesText.Text = "（未选择文件）";
                    return;
                }

                var dir = Path.GetDirectoryName(flv) ?? string.Empty;
                var baseName = Path.GetFileNameWithoutExtension(flv);
                var clean=BiliUploadOrchestrator.FindVariant(dir,baseName,"【纯净版】");
                var danmaku=BiliUploadOrchestrator.FindVariant(dir,baseName,"【弹幕版】");
                var fangzhuang = BiliUploadOrchestrator.RecordingIntro(dir);

                var sb = new System.Text.StringBuilder();
                if(UploadHistoryStore.Protected(flv))sb.AppendLine("已有提交记录，请先到创作中心核实。");
                if(UserSessionStore.Load()==null)sb.AppendLine("请先登录 B 站。");
                if(clean==null && danmaku==null)sb.AppendLine("没有压制成片，请先压制。");
                sb.AppendLine(clean==null?"— 未找到纯净版":"✔ 纯净版  "+Path.GetFileName(clean));
                sb.AppendLine(danmaku==null?"— 未找到弹幕版":"✔ 弹幕版  "+Path.GetFileName(danmaku));
                sb.AppendLine(fangzhuang != null
                    ? "✔ 防撞    " + Path.GetFileName(fangzhuang)
                    : "— 未找到防撞视频，手动投稿可跳过");
                var selected=new[]{clean,danmaku,fangzhuang}.Where(p=>p!=null).ToArray();
                if(clean!=null||danmaku!=null){
                    var bytes=selected.Sum(p=>new FileInfo(p!).Length);
                    sb.AppendLine($"预计上传 {selected.Length} 个文件 · {bytes/1048576d:0.0} MB");
                }
                this.UploadFilesText.Text = sb.ToString().TrimEnd();
            }
            catch { }
        }

        private static string ReadDescTxtLocal(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return string.Empty;
                var path = Path.Combine(folder, "简介.txt");
                return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
            }
            catch { }
            return string.Empty;
        }

        private static string? FindScreenshotLocal(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return null;
                string? best = null;
                var bestTime = DateTime.MinValue;
                foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".png" && ext != ".jpg" && ext != ".jpeg" && ext != ".webp") continue;
                    var name = Path.GetFileName(f);
                    if (name.IndexOf("screenshot", StringComparison.OrdinalIgnoreCase) < 0
                        && !name.StartsWith("截图", StringComparison.Ordinal)) continue;
                    var t = File.GetLastWriteTimeUtc(f);
                    if (t > bestTime) { bestTime = t; best = f; }
                }
                return best;
            }
            catch { }
            return null;
        }

        private void Copyright_Changed(object sender, RoutedEventArgs e)
        {
            if (this.SourcePanel == null) return;
            this.SourcePanel.Visibility = this.CopyrightZhuanzaiRadio.IsChecked == true
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SaveTags_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(this._streamerFolder))
            {
                MessageBox.Show("请先选择录播文件以确定主播文件夹", "标签预设", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            StreamerTagPresetStore.Set(this._streamerFolder!, this.TagsBox.Text.Trim());
            MessageBox.Show("标签预设已保存到主播文件夹", "标签预设", MessageBoxButton.OK, MessageBoxImage.Information);
        }

#pragma warning disable VSTHRD100
        private async void ManualUpload_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            try
            {
                var flv = this.PickedFileText.Text;
                if (string.IsNullOrWhiteSpace(flv) || !File.Exists(flv))
                {
                    MessageBox.Show("请先选择录播文件", "B站上传", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var overrides=CurrentPost();
                FlushDraft();
                if(!PostingCenter.Preview(this,overrides,CoverPreview.Source,UploadFilesText.Text,TidComboBox.Text))return;
                var info = new RecordingInfo { FlvPath = flv };
                await this.RunUploadAsync(info, overrides);
            }
            catch (Exception ex)
            {
                logger.Error(ex, "[上传] 手动上传出错");
                this.UploadStatusText.Text = "上传出错: " + ex.Message;
            }
        }

        private async Task RunUploadAsync(RecordingInfo info, UploadOverrides? overrides = null)
        {
            var session = UserSessionStore.Load();
            if (session == null) { MessageBox.Show("请先登录B站", "B站上传", MessageBoxButton.OK, MessageBoxImage.Warning); return; }

            if(draftKey.Length!=0&&session.Uid!=draftUid){
                MessageBox.Show("账号已切换，请重新选择录播文件，核对当前账号的草稿。");return;
            }
            string? approval;
            try{approval=UploadHistoryStore.Confirmation(info.FlvPath);}
            catch(Exception){MessageBox.Show("读取场次记录失败，为避免重复投稿已停止，请检查投稿历史。");return;}
            if(approval!=null &&
                MessageBox.Show("这场录播已有投稿或提交结果待核实。请先检查创作中心，确认需要重新投稿吗？",
                    "防止重复投稿",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            if(!ManualPost.IsEnabled){MessageBox.Show("已有手动投稿正在处理，请等待完成。");return;}
            string submittedKey=draftKey;
            var submittedFields=Newtonsoft.Json.JsonConvert.SerializeObject(overrides);
            ManualPost.IsEnabled=false;
            this.UploadProgress.Visibility = Visibility.Visible;
            this.UploadProgress.Value = 0;
            this.UploadStatusText.Text = "准备上传...";
            var progress = new Progress<string>(s => this.UploadStatusText.Text = s);
            try
            {
                var sender=new BiliUploadOrchestrator{RepostApproval=approval,ManualMatch=overrides?.CoverPath==null?CoverMatch.Preview(info.FlvPath):null};
                sender.RetryUpload=()=>{
                    if(TaskBoard.Busy || BiliUploadQueue.Instance.IsRunning){MessageBox.Show("请等待当前任务结束");return;}
                    var dir=System.IO.Path.GetDirectoryName(info.FlvPath)??"";
                    if(UploadHistoryStore.Contains(info.RoomId,dir,System.IO.Path.GetFileNameWithoutExtension(info.FlvPath)))
                    {MessageBox.Show("该录播已有投稿记录，请先核对稿件");return;}
                    _=RunUploadAsync(info,overrides);
                };
                var bvid = await sender.UploadAsync(info, session.Cookie, progress, CancellationToken.None, overrides,
                    new Progress<double>(p=>UploadProgress.Value=p));
                this.UploadProgress.Value = 100;
                this.UploadStatusText.Text = "已提交，等待复核  " + bvid;
                if(submittedKey!=""&&draftKey==submittedKey&&Newtonsoft.Json.JsonConvert.SerializeObject(CurrentPost())==submittedFields){
                    try{dirtyDraft=false;draftKey="";PostingDesk.Remove(session.Uid,submittedKey);RecognitionCache.Remove(submittedKey);}
                    catch{UploadStatusText.Text+="  ·  草稿未能移除，请勿重复提交"; }
                }
                if (RootPage.Current != null) await RootPage.Current.FinishRecordingAsync(info.FlvPath);
                MessageBox.Show("投稿成功: " + bvid, "B站上传", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (BiliCaptchaRequiredException)
            {
                this.UploadStatusText.Text = "投稿需要验证码";
            }
            catch (Exception ex)
            {
                logger.Error(ex, "[上传] 上传失败");
                this.UploadStatusText.Text = "上传失败: " + ex.Message;
                MessageBox.Show("上传失败: " + ex.Message, "B站上传", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { ManualPost.IsEnabled=true;this.UploadProgress.Visibility = Visibility.Collapsed;UpdateUploadPreview(); }
        }

    }
}
