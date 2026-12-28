using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using kirakira.Core;
using kirakira.WPF.Services;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class DynamicsPage
    {
        private static readonly HttpClient http = CreateHttpClient();
        private static readonly Dictionary<string, ImageSource?> imageCache = new(StringComparer.Ordinal);
        private static string buvidCookie = "";
        private static readonly Color[] Palette =
        {
            Color.FromRgb(0x9B, 0x7B, 0xFF),
            Color.FromRgb(0xFF, 0x9E, 0xB8),
            Color.FromRgb(0x8F, 0xA8, 0xFF),
            Color.FromRgb(0xFF, 0x8F, 0xAB),
            Color.FromRgb(0x8B, 0x7B, 0xEB),
        };

        private static readonly Dictionary<string, long> KnownUids = new(StringComparer.OrdinalIgnoreCase)
        {
            ["贝拉"] = 672353429,
            ["嘉然"] = 672328094,
            ["乃琳"] = 672342685,
            ["心宜"] = 3537115310721181,
            ["思诺"] = 3537115310721781,
        };

        private readonly ObservableCollection<DynamicItem> allItems = new();
        private readonly ObservableCollection<DynamicItem> visibleItems = new();
        private readonly ObservableCollection<StreamerTile> streamerTiles = new();
        private readonly Dictionary<string, Brush> avatarByRoom = new(StringComparer.Ordinal);
        private readonly DispatcherTimer refreshTimer;
        private string? selectedRoomName;
        private bool refreshing,reloadRequested;
        private bool initialized;
        private bool loadingImages, reloadImages;
        private int lastErrors;
        private long displayedWeek;
        internal static long Monday(DateTime local)
        {
            var day=local.Date.AddDays(-(((int)local.DayOfWeek+6)%7));
            return new DateTimeOffset(day).ToUnixTimeSeconds();
        }
        internal static bool InWeek(long stamp,long monday,long now)=>stamp>=monday && stamp<=now;
        private void ResetWeek()
        {
            displayedWeek=Monday(DateTime.Now);
            cursors.Clear();
            allItems.Clear();
            lastErrors=0;
            ApplyFilter();
        }
        private INotifyCollectionChanged? subscribedRooms;

        public DynamicsPage()
        {
            this.InitializeComponent();
            this.StreamerBar.ItemsSource = this.streamerTiles;
            this.FeedList.ItemsSource = this.visibleItems;
            FeedList.SizeChanged+=(s,e)=>AlignCard();
            FeedScroll.SizeChanged+=(s,e)=>AlignCard();
            this.refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            this.refreshTimer.Tick += async (s, e) => { if(IsVisible && !refreshing && (FeedScroll.VerticalOffset<1 || displayedWeek!=Monday(DateTime.Now))) await LoadAsync(); };
            this.Loaded += this.DynamicsPage_Loaded;
            this.DataContextChanged += (s, e) => this.SubscribeRooms();
            this.Unloaded += (s, e) => this.refreshTimer.Stop();
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                UseCookies = false,
                UseProxy = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                                         System.Net.DecompressionMethods.Deflate,
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(18) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/132.0.0.0 Safari/537.36");
            return client;
        }

#pragma warning disable VSTHRD100
        private async void DynamicsPage_Loaded(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            if (this.initialized)
            {
                this.refreshTimer.Start();
                if(displayedWeek!=Monday(DateTime.Now))await LoadAsync();
                return;
            }
            this.initialized = true;
            this.SubscribeRooms();
            await this.BuildStreamerTilesAsync();
            if (this.StreamerBar.SelectedIndex < 0 && this.streamerTiles.Count > 0)
                this.StreamerBar.SelectedIndex = 0;
            await this.LoadAsync();
            this.refreshTimer.Start();
        }

        private void SubscribeRooms()
        {
            if (this.DataContext is not IRecorder recorder) return;
            var rooms = (INotifyCollectionChanged)recorder.Rooms;
            if (ReferenceEquals(this.subscribedRooms, rooms)) return;
            if (this.subscribedRooms != null)
                this.subscribedRooms.CollectionChanged -= this.Rooms_CollectionChanged;
            this.subscribedRooms = rooms;
            rooms.CollectionChanged += this.Rooms_CollectionChanged;
        }

        private async void Rooms_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (!this.initialized) return;
            await this.BuildStreamerTilesAsync();
            if (this.StreamerBar.SelectedIndex < 0 && this.streamerTiles.Count > 0)
                this.StreamerBar.SelectedIndex = 0;
            await this.LoadAsync();
        }

        private async Task BuildStreamerTilesAsync()
        {
            this.streamerTiles.Clear();
            this.avatarByRoom.Clear();
            var rec = this.DataContext as IRecorder;
            var rooms = rec?.Rooms.ToList() ?? new List<IRoom>();
            var accent = this.TryFindResource("MacAccentBrush") as Brush
                         ?? new SolidColorBrush(Color.FromRgb(0x5B, 0x8D, 0xEF));
            this.streamerTiles.Add(new StreamerTile("全部动态", "", null, accent, true));

            var avatars = await Task.WhenAll(rooms.Select(room => this.LoadAvatarAsync(room)));
            for (var i = 0; i < rooms.Count; i++)
            {
                var room = rooms[i];
                var name = string.IsNullOrWhiteSpace(room.Name) ? "房间 " + room.RoomConfig.RoomId : room.Name;
                var avatar = avatars[i];
                var brush = avatar != null
                    ? new ImageBrush(avatar) { Stretch = Stretch.UniformToFill }
                    : accent;
                this.avatarByRoom[name] = brush;
                this.streamerTiles.Add(new StreamerTile(name, InitialOf(name), room, brush, false));
            }
        }

        private static string InitialOf(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            return name.Substring(0, 1);
        }

        private static JToken? GetToken(JToken? token, params string[] path)
        {
            foreach (var part in path)
            {
                if (token is not JObject obj) return null;
                token = obj[part];
            }
            return token;
        }

        private static string? GetString(JToken? token, params string[] path)
            => GetToken(token, path)?.ToString();

        private static long ResolveUid(IRoom room)
        {
            if (room.Uid>0) return room.Uid;
            foreach (var pair in KnownUids)
            {
                if ((room.Name ?? "").IndexOf(pair.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return pair.Value;
            }
            return room.Uid;
        }

        private static Color PickTheme(string name)
        {
            if (name.IndexOf("贝拉", StringComparison.OrdinalIgnoreCase) >= 0) return Color.FromRgb(0xDB, 0x7D, 0x74);
            if (name.IndexOf("嘉然", StringComparison.OrdinalIgnoreCase) >= 0) return Color.FromRgb(0xE7, 0x99, 0xB0);
            if (name.IndexOf("乃琳", StringComparison.OrdinalIgnoreCase) >= 0) return Color.FromRgb(0x57, 0x66, 0x90);
            if (name.IndexOf("心宜", StringComparison.OrdinalIgnoreCase) >= 0) return Color.FromRgb(0xC9, 0x37, 0x73);
            if (name.IndexOf("思诺", StringComparison.OrdinalIgnoreCase) >= 0) return Color.FromRgb(0x72, 0x52, 0xC0);
            var index = ((name ?? "").GetHashCode() & int.MaxValue) % Palette.Length;
            return Palette[index];
        }

        private async Task<BitmapImage?> LoadAvatarAsync(IRoom room)
        {
            var url = room.RawBilibiliApiJsonData?.SelectToken("user_info.base_info.face")?.Value<string>()
                      ?? room.RawBilibiliApiJsonData?.SelectToken("user_info.face")?.Value<string>()
                      ?? room.RawBilibiliApiJsonData?.SelectToken("room_info.user_info.face")?.Value<string>();
            if (string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    var api = "https://api.live.bilibili.com/live_user/v1/UserInfo/get_anchor_in_room" +
                              "?roomid=" + room.RoomConfig.RoomId;
                    using var response = await http.GetAsync(api);
                    var json = JObject.Parse(await response.Content.ReadAsStringAsync());
                    url = json.SelectToken("data.info.face")?.Value<string>();
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(url)) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(url, UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                return image;
            }
            catch
            {
                return null;
            }
        }

        private void StreamerBar_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            this.selectedRoomName = (this.StreamerBar.SelectedItem as StreamerTile)?.Room?.Name;
            this.ApplyFilter();
        }

#pragma warning disable VSTHRD100
        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
#pragma warning restore VSTHRD100
        {
            await this.LoadAsync();
        }

        private string kind = "";
        internal void FilterKind(string value)
        {
            kind = value;
            ApplyFilter();
        }

        private void FitColumns(object sender,SizeChangedEventArgs e)
        {
            Rail.Width = new GridLength(e.NewSize.Width < 920 ? 156 : 208);
        }
        private void ApplyFilter(string? anchor=null)
        {
            wheelAccumulator = 0;
            cardIndex=0;
            if(anchor==null)FeedScroll.ScrollToTop();
            this.visibleItems.Clear();
            var current=DateTimeOffset.Now;
            var monday=Monday(current.LocalDateTime);
            foreach (var item in this.allItems.Where(i=>InWeek(i.PubTs,monday,current.ToUnixTimeSeconds()))
                         .Where(i => kind.Length == 0 || i.Kind == kind)
                         .Where(x => string.IsNullOrEmpty(this.selectedRoomName)
                                     || string.Equals(x.RoomName, this.selectedRoomName, StringComparison.Ordinal))
                         .OrderByDescending(x => x.PubTs))
            {
                this.visibleItems.Add(item);
            }
            if(!string.IsNullOrEmpty(anchor))cardIndex=Math.Max(0,visibleItems.ToList().FindIndex(i=>i.DynamicId==anchor));
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(AlignCard));
            this.StatusText.Text = visibleItems.Count>0 ? "" :
                lastErrors>0 ? $"本周动态暂时无法完整读取（{lastErrors} 位主播请求失败）" : "暂未获取到本周动态";
        }

        private static async Task<ImageSource?> LoadImageAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url.Substring(7);
            lock (imageCache)
            {
                if (imageCache.TryGetValue(url, out var cached)) return cached;
            }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Referrer = new Uri("https://www.bilibili.com/");
                request.Headers.TryAddWithoutValidation("User-Agent","Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
                using var response = await http.SendAsync(request);
                if (!response.IsSuccessStatusCode) return null;
                var bytes = await response.Content.ReadAsByteArrayAsync();
                using var stream = new MemoryStream(bytes);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.StreamSource = stream;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 900;
                bitmap.EndInit();
                bitmap.Freeze();
                lock (imageCache)
                {
                    if(imageCache.Count>=96) imageCache.Remove(imageCache.Keys.First());
                    imageCache[url] = bitmap;
                }
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeUrl(string url)
        {
            if (url.StartsWith("//", StringComparison.Ordinal)) return "https:" + url;
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return "https://" + url.Substring(7);
            return url;
        }

        private void FeedItem_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.Handled) return;
            if (sender is not FrameworkElement { DataContext: DynamicItem item }) return;
            var match = System.Text.RegularExpressions.Regex.Match(item.Link ?? "", "BV[a-zA-Z0-9]{10}");
            if (match.Success) { RootPage.Current?.OpenVideo(match.Value); return; }
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = item.Author + "  ·  " + item.Time, FontWeight = FontWeights.Bold });
            panel.Children.Add(new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,12,0,12) });
            if (item.HasImage) panel.Children.Add(new Image { Source = item.ImageSource, Stretch = Stretch.Uniform });
            foreach (var extra in item.ExtraImages)
                panel.Children.Add(new Image { Source = extra, Stretch = Stretch.Uniform, Margin = new Thickness(0,8,0,0) });
            new Window { Owner = Window.GetWindow(this), Title = "动态详情", Width = 580, Height = 620,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }.ShowDialog();
        }

        private int wheelAccumulator;

        private void FeedScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not ScrollViewer viewer || e.Handled) return;
            e.Handled=true;
            wheelAccumulator+=e.Delta;
            if(Math.Abs(wheelAccumulator)<120)return;
            var step=wheelAccumulator<0?1:-1;
            wheelAccumulator=0;
            if(step>0 && cardIndex+1>=visibleItems.Count && cursors.Count>0){
                _=AdvanceAfterLoad();return;
            }
            cardIndex=Math.Max(0,Math.Min(visibleItems.Count-1,cardIndex+step));
            AlignCard();
            if(step>0 && cardIndex+4>=visibleItems.Count && cursors.Count>0)_=LoadAsync(true);
        }
        private async Task AdvanceAfterLoad(){
            if(refreshing)return;
            var index=cardIndex;
            var id=visibleItems.ElementAtOrDefault(index)?.DynamicId;
            await LoadAsync(true);
            if(id!=null && visibleItems.ElementAtOrDefault(cardIndex)?.DynamicId==id && cardIndex+1<visibleItems.Count)
                cardIndex++;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(AlignCard));
        }
        private int cardIndex;
        private readonly Dictionary<long,string> cursors=new();
        private void AlignCard()
        {
            if(FeedList.ItemContainerGenerator.ContainerFromIndex(cardIndex) is FrameworkElement card && FeedScroll.ViewportHeight>0)
            {
                var end=FeedList.ItemContainerGenerator.ContainerFromIndex(visibleItems.Count-1) as FrameworkElement;
                var pad=Math.Max(0,FeedScroll.ViewportHeight-(end?.ActualHeight??0));
                if(Math.Abs(FeedList.Margin.Bottom-pad)>.5)FeedList.Margin=new Thickness(0,0,0,pad);
                var y=card.TranslatePoint(new Point(0,0),FeedList).Y;
                if(Math.Abs(y-FeedScroll.VerticalOffset)>.5)FeedScroll.ScrollToVerticalOffset(y);
            }
        }

        private void RichText_Loaded(object sender, RoutedEventArgs e)
        {
            if (sender is not TextBlock block || block.DataContext is not DynamicItem item) return;
            block.Inlines.Clear();
            foreach (var part in item.Parts)
            {
                if (!string.IsNullOrEmpty(part.Text))
                {
                    kirakira.WPF.Services.EmojiText.Append(block,part.Text);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(part.EmojiUrl)) continue;
                var image = new Image
                {
                    Width = 22,
                    Height = 22,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(1, 0, 1, 0),
                };
                try
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(part.EmojiUrl, UriKind.Absolute);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    image.Source = bitmap;
                }
                catch { }
                block.Inlines.Add(new InlineUIContainer(image)
                {
                    BaselineAlignment = BaselineAlignment.Center,
                });
            }
            if (block.Inlines.Count == 0)
                kirakira.WPF.Services.EmojiText.Append(block,item.Text);
        }

        private async Task LoadImagesAsync()
        {
            if (this.loadingImages) { reloadImages = true; return; }
            this.loadingImages = true;
            try
            {
                var pending = this.allItems
                    .Where(x => x.ImageSource == null && !string.IsNullOrWhiteSpace(x.ImageUrl))
                    .ToList();
                using var gate = new System.Threading.SemaphoreSlim(4);
                var tasks = pending.Select(async item =>
                {
                    await gate.WaitAsync();
                    try
                    {
                        var source = await LoadImageAsync(item.ImageUrl);
                        if (source == null && item.ImageUrl.Contains(".hdslb.com/") && !item.ImageUrl.Contains("@"))
                            source=await LoadImageAsync(item.ImageUrl+"@900w.jpg");
                        if (source != null) item.SetImage(source);
                        foreach (var url in item.ExtraUrls)
                        {
                            var extra = await LoadImageAsync(url);
                            if (extra != null) item.ExtraImages.Add(extra);
                        }
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
                await Task.WhenAll(tasks);
            }
            finally
            {
                this.loadingImages = false;
                if (reloadImages)
                {
                    reloadImages = false;
                    _ = LoadImagesAsync();
                }
            }
        }

        internal static async Task<string> GetFeedCookieAsync()
        {
            var cookie = UserSessionStore.Load()?.Cookie ?? "";
            // Optional read-only override for the feed. Never pass it to upload or recording services.
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                kirakiraVersion.ProfileName, "feed-cookie.txt");
            if (File.Exists(path))
            {
                var value = File.ReadAllText(path).Trim();
                if (value.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase)) value = value.Substring(7).Trim();
                if (value.Length > 0)
                {
                    if (value.Contains("\r") || value.Contains("\n") || !value.Contains("="))
                        throw new InvalidDataException("请将 Cookie 放在一行内");
                    cookie = value;
                }
            }
            if (cookie.IndexOf("buvid3=", StringComparison.OrdinalIgnoreCase) >= 0) return cookie;
            if (string.IsNullOrWhiteSpace(buvidCookie))
            {
                try
                {
                    using var finger = await http.GetAsync("https://api.bilibili.com/x/frontend/finger/spi");
                    var fj = JObject.Parse(await finger.Content.ReadAsStringAsync());
                    var b3 = fj.SelectToken("data.b_3")?.Value<string>() ?? "";
                    var b4 = fj.SelectToken("data.b_4")?.Value<string>() ?? "";
                    if (b3.Length > 0)
                        buvidCookie = $"buvid3={b3}; buvid4={b4}; b_nut={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
                }
                catch { }
            }
            return string.Join("; ", new[] { cookie, buvidCookie }
                .Where(x => !string.IsNullOrWhiteSpace(x)));

        }

        internal static async Task<JObject> GetFeedAsync(long uid, string offset, string requestCookie, CancellationToken token)
        {
            var url = "https://api.bilibili.com/x/polymer/web-dynamic/v1/feed/space" +
                      $"?host_mid={uid}&timezone_offset=-480&platform=web" +
                      "&features=itemOpusStyle,listOnlyfans,opusBigCover,onlyfansVote,decorationCard,onlyfansAssetsV2,ugcDelete,onlyfansQaCard";
            if (offset.Length > 0) url += "&offset=" + Uri.EscapeDataString(offset);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Referrer = new Uri("https://space.bilibili.com/" + uid);
            if (!string.IsNullOrWhiteSpace(requestCookie))
                request.Headers.TryAddWithoutValidation("Cookie", requestCookie);
            using var response = await http.SendAsync(request, token);
            if((int)response.StatusCode==412 || (int)response.StatusCode==429)
                return new JObject{["code"]=-(int)response.StatusCode};
            response.EnsureSuccessStatusCode();
            return JObject.Parse(await response.Content.ReadAsStringAsync());
        }

        private static bool IsLiked(JToken? value) => value?.ToString()=="1" || bool.TryParse(value?.ToString(),out var liked) && liked;

        internal static DynamicItem ParseEntry(JObject item,string? name,Brush avatarBrush,bool hasAvatar)
        {
            int Count(string key)=>int.TryParse(item.SelectToken(key)?.ToString(),out var n)?n:0;
            var author = GetString(item, "modules", "module_author", "name")
                         ?? name ?? "主播";
            var tsToken = GetToken(item, "modules", "module_author", "pub_ts");
            long ts = 0;
            long.TryParse(tsToken?.ToString(), out ts);
            var desc = GetToken(item, "modules", "module_dynamic", "desc");
            var opus = GetToken(item, "modules", "module_dynamic", "major", "opus");
            var summary = GetToken(opus, "summary");
            var nodes = GetToken(desc, "rich_text_nodes") as JArray
                        ?? GetToken(summary, "rich_text_nodes") as JArray;

            var text = GetString(desc, "text")
                       ?? GetString(summary, "text")
                       ?? GetString(item, "modules", "module_dynamic", "major", "archive", "title")
                       ?? GetString(opus, "title")
                       ?? GetString(item, "modules", "module_dynamic", "major", "article", "title")
                       ?? GetString(item, "modules", "module_dynamic", "major", "draw", "items", "description")
                       ?? GetString(item, "modules", "module_dynamic", "additional", "reserve", "title")
                       ?? GetString(item, "modules", "module_dynamic", "topic", "name")
                       ?? "";

            var emojis = new List<string>();
            var parts = new List<RichPart>();
            var emojiTokens = new HashSet<string>(StringComparer.Ordinal);
            if (nodes != null)
            {
                foreach (var node in nodes.OfType<JObject>())
                {
                    if (!string.Equals(node.Value<string>("type"), "RICH_TEXT_NODE_TYPE_EMOJI",
                            StringComparison.Ordinal))
                    {
                        var value = node.Value<string>("text") ?? "";
                        if (value.Length > 0) parts.Add(new RichPart { Text = value });
                        continue;
                    }

                    var emoji = node.SelectToken("emoji") as JObject;
                    var token = emoji?.Value<string>("text") ?? node.Value<string>("text");
                    if (!string.IsNullOrWhiteSpace(token)) emojiTokens.Add(token);
                    var icon = emoji?.Value<string>("icon_url")
                               ?? emoji?.Value<string>("webp_url")
                               ?? node.Value<string>("icon_url");
                        if (!string.IsNullOrWhiteSpace(icon))
                        {
                            icon = NormalizeUrl(icon);
                            parts.Add(new RichPart { EmojiUrl = icon });
                            if (!emojis.Contains(icon)) emojis.Add(icon);
                        }
                }
                if (string.IsNullOrWhiteSpace(text))
                    text = string.Join("", nodes.OfType<JObject>()
                        .Where(n => !string.Equals(n.Value<string>("type"),
                            "RICH_TEXT_NODE_TYPE_EMOJI", StringComparison.Ordinal))
                        .Select(n => n.Value<string>("text") ?? ""));
            }
            foreach (var token in emojiTokens)
                if(!string.IsNullOrEmpty(token))text = text.Replace(token, "");
            text = text.Trim();
            var major = item.SelectToken("modules.module_dynamic.major") as JObject;
            var liveCard=GetString(major,"live_rcmd","content");
            JObject? live=null;
            if(!string.IsNullOrWhiteSpace(liveCard)) try {live=JObject.Parse(liveCard!);} catch(Newtonsoft.Json.JsonException) { }
            if (string.IsNullOrWhiteSpace(text)) text=(string?)live?.SelectToken("live_play_info.title")
                ?? (string?)major?.SelectToken("live.title") ?? (string?)major?.SelectToken("common.title")
                ?? (string?)major?.SelectToken("article.title") ?? (string?)major?.SelectToken("archive.title")
                ?? (string?)major?.SelectToken("blocked.hint_message") ?? "";
            if (parts.Count == 0 && text.Length>0) parts.Add(new RichPart { Text = text });

            var drawItems = GetToken(item, "modules", "module_dynamic", "major",
                "draw", "items") as JArray;
            var opusPics = GetToken(opus, "pics") as JArray;
            var imageUrl = (drawItems?.First as JObject)?["src"]?.ToString()
                           ?? (opusPics?.First as JObject)?["url"]?.ToString()
                           ?? GetString(item, "modules", "module_dynamic", "major", "archive", "cover")
                           ?? "";
            if (string.IsNullOrWhiteSpace(imageUrl)) imageUrl = (string?)live?.SelectToken("live_play_info.cover")
                ?? (string?)major?.SelectToken("live.cover") ?? (string?)major?.SelectToken("common.cover")
                ?? (string?)major?.SelectToken("article.covers[0]") ?? (string?)major?.SelectToken("ugc_season.cover") ?? "";
            if (!string.IsNullOrWhiteSpace(imageUrl))
                imageUrl = NormalizeUrl(imageUrl);

            var original = item["orig"] as JObject;
            var originalMajor = original?.SelectToken("modules.module_dynamic.major");
            if (original != null)
            {
                var body = original.SelectToken("modules.module_dynamic.desc.text")?.ToString()
                    ?? originalMajor?.SelectToken("opus.summary.text")?.ToString()
                    ?? originalMajor?.SelectToken("archive.title")?.ToString() ?? "";
                var quote = "\n\n转发自 " + original.SelectToken("modules.module_author.name") + "  " + body;
                parts.Add(new RichPart { Text = quote });
                text += quote;
            }
            var pictures = new[] { drawItems, opusPics, originalMajor?.SelectToken("draw.items") as JArray,
                originalMajor?.SelectToken("opus.pics") as JArray }
                .OfType<JArray>().SelectMany(arr => arr.Children<JObject>())
                .Select(pic => (string?)pic["src"] ?? (string?)pic["url"] ?? "")
                .Where(url => url.Length > 0).Select(NormalizeUrl).Distinct().ToList();
            if (imageUrl.Length == 0) imageUrl = pictures.FirstOrDefault() ?? (string?)originalMajor?.SelectToken("archive.cover") ?? "";
            if (text.Length==0 && imageUrl.Length==0 && parts.Count==0)
            {
                text="暂时无法显示此动态，点击查看原文";
                parts.Add(new RichPart { Text=text });
            }
            var itemRoomName = name ?? author;
            var theme = PickTheme(itemRoomName);
            var link = GetString(item, "modules", "module_dynamic", "major", "archive", "bvid") ?? GetString(opus, "jump_url") ?? "";
            if (string.IsNullOrWhiteSpace(link))
            {
                var id = item.Value<string>("id_str") ?? item.Value<string>("id") ?? "";
                if (!string.IsNullOrWhiteSpace(id))
                    link = "https://www.bilibili.com/opus/" + id;
            }
            if (link.StartsWith("//", StringComparison.Ordinal))
                link = "https:" + link;
            return new DynamicItem(
                itemRoomName,
                InitialOf(author),
                ts > 0 && ts <= 253402300799
                    ? DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("MM-dd HH:mm")
                    : "",
                text,
                imageUrl,
                null,
                emojis,
                parts,
                avatarBrush,
                hasAvatar,
                new SolidColorBrush(Color.FromArgb(0x66, theme.R, theme.G, theme.B)),
                new SolidColorBrush(Color.FromArgb(0xC0, theme.R, theme.G, theme.B)),
                link,
                ts) { Kind = original != null || (string?)item["type"] == "DYNAMIC_TYPE_FORWARD" ? "forward" :
                    link.Contains("BV") ? "video" : imageUrl.Length > 0 || (string?)item["type"] == "DYNAMIC_TYPE_ARTICLE" ? "picture" : "text",
                    ExtraUrls = pictures.Where(url => url != imageUrl).ToList(),
                    DynamicId = (string?)item["id_str"] ?? (string?)item["id"] ?? "",
                    Oid = (string?)item.SelectToken("basic.comment_id_str") ?? (string?)item.SelectToken("basic.comment_id") ?? "",
                    ReplyType = Count("basic.comment_type"),
                    Forwards = Count("modules.module_stat.forward.count"),
                    Comments = Count("modules.module_stat.comment.count"),
                    Likes = Count("modules.module_stat.like.count"),
                    Liked = IsLiked(item.SelectToken("modules.module_stat.like.status")) };
        }

        private async Task LoadAsync(bool older=false)
        {
            if (this.refreshing) {if(!older)reloadRequested=true;return;}
            this.refreshing = true;
            try
            {
                if(displayedWeek!=Monday(DateTime.Now)){ResetWeek();older=false;}
                long monday=displayedWeek;
                this.StatusText.Text = "正在读取…";
                var rec = this.DataContext as IRecorder;
                var rooms = rec?.Rooms.ToList() ?? new List<IRoom>();
                if (rooms.Count == 0)
                {
                    cursors.Clear();allItems.Clear();ApplyFilter();
                    this.StatusText.Text = "还没有添加主播";
                    return;
                }

                var nextCursors=older?new Dictionary<long,string>(cursors):new Dictionary<long,string>();
                var requestCookie = await GetFeedCookieAsync();
                var results = new List<DynamicItem>();
                var errors = 0;
                int malformed=0;
                var blocked=false;
                foreach (var room in rooms)
                {
                    var uid = ResolveUid(room);
                    if(uid<=0){errors++;continue;}
                    var offset="";
                    if(older && !cursors.TryGetValue(uid,out offset))continue;
                    try
                    {
                        await Task.Delay(180);
                        var roomName = room.Name ?? "主播";
                        var avatarBrush = this.avatarByRoom.TryGetValue(roomName, out var cachedBrush)
                            ? cachedBrush
                            : new SolidColorBrush(PickTheme(roomName));
                        var hasAvatar = avatarBrush is ImageBrush;

                        JObject? json = null;
                        for (var attempt = 0; attempt < 3; attempt++)
                        {
                            json = await GetFeedAsync(uid, offset, requestCookie, CancellationToken.None);
                            if (json.Value<int?>("code") == 0) break;
                            if(json.Value<int?>("code") is -352 or -412 or -429 or -101){blocked=true;break;}
                            if (attempt < 2) await Task.Delay(700);
                        }
                        if (json == null || json.Value<int?>("code") != 0)
                        {
                            errors++;
                            Serilog.Log.Warning("动态接口返回错误 UID {Uid} 代码 {Code}",uid,json?["code"]?.ToString());
                            if(blocked)break;
                            continue;
                        }

                        if(json.SelectToken("data.items") is not JArray feed){errors++;continue;}
                        var next=(string?)json.SelectToken("data.offset");
                        long now=DateTimeOffset.Now.ToUnixTimeSeconds();
                        bool currentPage=false, crossedMonday=false;
                        foreach(var entry in feed.OfType<JObject>()){
                            if(!long.TryParse(entry.SelectToken("modules.module_author.pub_ts")?.ToString(),out long timestamp))continue;
                            if(InWeek(timestamp,monday,now))currentPage=true;
                            else if(timestamp>0 && timestamp<monday && entry.SelectToken("modules.module_tag.text")?.ToString()!="置顶")crossedMonday=true;
                        }
                        if(currentPage && !crossedMonday && (bool?)json.SelectToken("data.has_more")!=false && !string.IsNullOrEmpty(next) && next!=offset)nextCursors[uid]=next!;
                        else nextCursors.Remove(uid);
                        foreach (var item in feed)
                        {
                            try
                            {
                                if(item is not JObject entry || !long.TryParse(entry.SelectToken("modules.module_author.pub_ts")?.ToString(),out long stamp)){
                                    malformed++;continue;
                                }
                                if(InWeek(stamp,monday,now))results.Add(ParseEntry(entry,roomName,avatarBrush,hasAvatar));
                            }
                            catch(Exception ex)
                            {
                                malformed++;
                                Serilog.Log.Warning("动态内容解析失败 UID {Uid} 类型 {Type} 原因 {Reason}",uid,(item as JObject)?["type"]?.ToString(),ex.GetType().Name);
                            }
                        }
                    }
                    catch(Exception ex)
                    {
                        errors++;
                        Serilog.Log.Warning("动态请求失败 UID {Uid} 原因 {Reason}",uid,ex.GetType().Name);
                    }
                    await Task.Delay(280);
                }

                if(monday!=Monday(DateTime.Now)){ResetWeek();reloadRequested=true;return;}
                if(errors>0 && !older)
                    foreach(var room in rooms){
                        var uid=ResolveUid(room);
                        if(!nextCursors.ContainsKey(uid) && !results.Any(x=>x.RoomName==room.Name) && cursors.TryGetValue(uid,out var retained))
                            nextCursors[uid]=retained;
                    }
                cursors.Clear();
                foreach(var pair in nextCursors)cursors[pair.Key]=pair.Value;
                this.lastErrors = errors;
                if(malformed>0)Serilog.Log.Warning("跳过格式异常的动态 {Count} 条",malformed);
                var anchor=older?visibleItems.ElementAtOrDefault(cardIndex)?.DynamicId:null;
                if(older || errors>0)results.AddRange(allItems.Where(i=>i.PubTs>=monday && rooms.Any(r=>r.Name==i.RoomName)));
                this.allItems.Clear();
                var ids=new HashSet<string>();
                foreach (var item in results.Where(i=>i.DynamicId=="" || ids.Add(i.DynamicId)).OrderByDescending(x => x.PubTs))
                    this.allItems.Add(item);
                this.ApplyFilter(anchor);
                if(blocked && visibleItems.Count==0)StatusText.Text="动态请求受限，请检查登录状态或稍后刷新";
                else if(malformed>0 && visibleItems.Count==0)StatusText.Text="部分动态格式异常，请稍后刷新";
                _ = this.LoadImagesAsync();
            }
            catch (Exception ex)
            {
                this.StatusText.Text = "读取动态失败：" + ex.Message;
            }
            finally
            {
                this.refreshing = false;
                if(reloadRequested){reloadRequested=false;_=LoadAsync();}
            }
        }

        public sealed class StreamerTile
        {
            public StreamerTile(string name, string initial, IRoom? room, Brush tileBrush, bool isAll)
            {
                this.Name = name;
                this.Initial = initial;
                this.Room = room;
                this.TileBrush = tileBrush;
                this.IsAll = isAll;
                this.HasAvatar = !isAll && tileBrush is ImageBrush;
            }

            public string Name { get; }
            public string Initial { get; }
            public IRoom? Room { get; }
            public Brush TileBrush { get; }
            public bool IsAll { get; }
            public bool HasAvatar { get; }
        }

        public sealed class RichPart
        {
            public string Text { get; set; } = "";
            public string EmojiUrl { get; set; } = "";
        }

        public sealed class DynamicItem : INotifyPropertyChanged
        {
            private ImageSource? imageSource;

            public DynamicItem(string roomName, string initial, string time, string text,
                string imageUrl, ImageSource? imageSource, List<string> emojiUrls, List<RichPart> parts,
                Brush avatarBrush, bool hasAvatar, Brush cardBrush, Brush borderBrush, string link, long pubTs)
            {
                this.RoomName = roomName;
                this.Author = roomName;
                this.Initial = initial;
                this.Time = time;
                this.Text = text;
                this.ImageUrl = imageUrl;
                this.imageSource = imageSource;
                this.EmojiUrls = emojiUrls;
                this.HasEmoji = emojiUrls.Count > 0;
                this.Parts = parts;
                this.AvatarBrush = avatarBrush;
                this.HasAvatar = hasAvatar;
                this.CardBrush = cardBrush;
                this.BorderBrush = borderBrush;
                this.Link = link;
                this.PubTs = pubTs;
            }

            public event PropertyChangedEventHandler? PropertyChanged;

            public string Kind { get; set; } = "text";
            public List<string> ExtraUrls { get; set; } = new();
            public System.Collections.ObjectModel.ObservableCollection<ImageSource> ExtraImages { get; } = new();
            public string DynamicId = "", Oid = "";
            public int ReplyType, Likes, Forwards, Comments;
            public bool Liked;
            public string LikeLabel => (Liked ? "已赞 " : "点赞 ") + Likes;
            public string ForwardLabel => "转发 " + Forwards;
            public string CommentLabel => "评论 " + Comments;
            public void Changed(string action)
            {
                if (action=="Like") { Liked=!Liked; Likes=Math.Max(0,Likes+(Liked?1:-1)); }
                else if (action=="Comment") Comments++;
                else Forwards++;
                PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(action+"Label"));
            }
            public string RoomName { get; }
            public string Author { get; }
            public string Initial { get; }
            public string Time { get; }
            public string Text { get; }
            public string ImageUrl { get; }
            public ImageSource? ImageSource => this.imageSource;
            public bool HasImage => this.imageSource != null;
            public List<string> EmojiUrls { get; }
            public bool HasEmoji { get; }
            public List<RichPart> Parts { get; }
            public Brush AvatarBrush { get; }
            public bool HasAvatar { get; }
            public Brush CardBrush { get; }
            public Brush BorderBrush { get; }
            public string Link { get; }
            public long PubTs { get; }

            public void SetImage(ImageSource source)
            {
                this.imageSource = source;
                this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(this.ImageSource)));
                this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(this.HasImage)));
            }
        }
    }
}
