using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using kirakira.Core;
using kirakira.WPF.Services;


using Newtonsoft.Json.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private sealed class Video
        {
            public long PartId { get; set; }
            public string SongLabels { get; set; } = "";
            public long RuntimeMs { get; set; }
            public Visibility RadioActions { get; set; } = Visibility.Collapsed;
            public long StartMs { get; set; }
            public long ArchiveId { get; set; }
            public Visibility Removal { get; set; } = Visibility.Collapsed;
            public long Uid { get; set; }
            public long Publisher { get; set; }
            [Newtonsoft.Json.JsonIgnore] public string CardByline { get; set; } = "";
            public long Time { get; set; }
            public string Id { get; set; } = "";
            public string Title { get; set; } = "";
            public string Cover { get; set; } = "";
            public string Duration { get; set; } = "";
            [Newtonsoft.Json.JsonIgnore] public long PlayCount => long.TryParse(Plays,out var count)?count:0;
            [Newtonsoft.Json.JsonIgnore] public string PlayLabel => PlayCount>=10000 ? $"{PlayCount/10000d:0.#}万" : Plays;
            public string Plays { get; set; } = "";
            public string CommentsOnScreen { get; set; } = "";
            public string Stats { get; set; } = "";
            public string Byline { get; set; } = "";
        }


        internal void RefreshChannel()
        {
            HideLibrary();
            CloseViewer();
            RootPage.Current?.UpdateFeedTabs();
        }

        private int sortMode;
        private double savedOffset;
        private readonly Dictionary<string, Video> videos = new();
        private readonly Dictionary<long, string> offsets = new();
        private readonly List<IRoom> rooms = new();
        private INotifyCollectionChanged? collection;
        private CancellationTokenSource? request;
        private string query = "";
        private long selected;
        private bool busy;
        internal bool StartupReady => IsLoaded && (!busy || visibleVideos.Count > 0);
        private int errors;
        private static readonly HttpClient covers = new() { Timeout = TimeSpan.FromSeconds(12) };
        private static readonly SemaphoreSlim downloads = new(5);

        public VideoFeedPage()
        {
            this.InitializeComponent();
            this.DataContextChanged += (s, e) => { if (this.IsLoaded && e.NewValue is IRecorder) this.Connect(); };
        }

        private void OnFeedLoaded(object sender, RoutedEventArgs e) {
            this.Connect();
            var restore = savedOffset;
            Dispatcher.InvokeAsync(()=>FeedScroll.ScrollToVerticalOffset(restore),System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void Connect()
        {
            if(DataContext is not IRecorder)return;
            this.Disconnect();
            this.collection = (this.DataContext as IRecorder)?.Rooms as INotifyCollectionChanged;
            if (this.collection != null) this.collection.CollectionChanged += this.RoomsChanged;
            
            this.SyncRooms();
        }

        private void Disconnect()
        {
            if (this.collection != null) this.collection.CollectionChanged -= this.RoomsChanged;
            foreach (var room in this.rooms) room.PropertyChanged -= this.RoomChanged;
            this.rooms.Clear();
        }

        private void OnFeedUnloaded(object sender, RoutedEventArgs e) { savedOffset=FeedScroll.VerticalOffset; HideLibrary(); CloseViewer(); this.Disconnect(); }

        private void Cancel()
        {
            this.request?.Cancel();
            this.request = null;
            this.busy = false;
        }

        private void RoomsChanged(object? sender, NotifyCollectionChangedEventArgs e) => this.QueueSync();
        private void RoomChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IRoom.Uid) || e.PropertyName == nameof(IRoom.Name)) this.QueueSync();
        }

        private void QueueSync() => this.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (this.IsLoaded) this.SyncRooms();
        }));

        private void SyncRooms()
        {
            foreach (var room in this.rooms) room.PropertyChanged -= this.RoomChanged;
            this.rooms.Clear();
            if (this.DataContext is IRecorder recorder) this.rooms.AddRange(recorder.Rooms);
            foreach (var room in this.rooms) room.PropertyChanged += this.RoomChanged;
            var ids = this.rooms.Select(r => r.Uid).Where(id => id > 0).Distinct().ToArray();
            if (!ids.Contains(this.selected)) this.selected = 0;
            if (!ids.OrderBy(x => x).SequenceEqual(this.offsets.Keys.OrderBy(x => x)))
            {
                this.Cancel();
                errors=0;
                foreach (var id in this.offsets.Keys.Except(ids).ToArray()) this.offsets.Remove(id);
                foreach (var id in ids.Except(this.offsets.Keys).ToArray())
                {
                    offsets.Add(id, "");
                }
                foreach (var key in this.videos.Where(v => !ids.Contains(v.Value.Uid)).Select(v => v.Key).ToArray())
                    { this.videos.Remove(key);  }
            }
            this.DrawChannels();
            this.Render();
            if (this.offsets.Values.Any(v => v == "") && !busy && errors==0)
                _ = this.LoadMoreAsync(true);
        }

        private void DrawChannels()
        {
            this.Channels.Children.Clear();
            void AddChannel(long id, string name)
            {
                var button = new Button
                {
                    Content = name, Margin = new Thickness(0,0,8,0), Cursor = System.Windows.Input.Cursors.Hand,
                    Style = (Style)this.FindResource("MacQuietButtonStyle")
                };
                if (id < 0 ? sortMode == -id : this.selected == id && (id!=0 || sortMode==0))
                {
                    button.SetResourceReference(BackgroundProperty, "MacAccentSoftBrush");
                    button.SetResourceReference(ForegroundProperty, "MacAccentBrush");
                }
                button.Click += (s, e) =>
                {
                    if(id<0) sortMode=(int)-id;
                    else { this.selected=id; if(id==0)sortMode=0; }
                    this.DrawChannels();
                    if(id==-2){RefreshFeed();return;}
                    this.BackToTop();
                    this.Render();
                };
                this.Channels.Children.Add(button);
            }
            AddChannel(0, "全部");
            AddChannel(-1,"按播放量");
            AddChannel(-2,"按时间");
            foreach (var room in this.rooms.Where(r => r.Uid > 0).GroupBy(r => r.Uid).Select(g => g.First()))
                AddChannel(room.Uid, string.IsNullOrWhiteSpace(room.Name) ? room.Uid.ToString() : room.Name);
        }

        internal void Filter(string text)
        {
            if (this.query == text.Trim()) return;
            this.query = text.Trim();
            this.BackToTop();
            this.Render();
        }

        private bool Matches(Video v) => this.query.Length == 0 ||
            (v.Title + " " + v.Byline + " " + v.Id).IndexOf(this.query, StringComparison.OrdinalIgnoreCase) >= 0 ||
            this.rooms.Any(r => r.Uid == v.Uid && (r.RoomConfig.RoomId.ToString().Contains(this.query) ||
                (r.ShortId > 0 && r.ShortId.ToString().Contains(this.query))));

        private IEnumerable<long> Pending() => this.offsets.Where(x => x.Value != "-" &&
            (this.selected == 0 || this.selected == x.Key)).Select(x => x.Key);

        private readonly System.Collections.ObjectModel.ObservableCollection<Video> visibleVideos = new();

        private readonly Random feedRandom = new Random(Guid.NewGuid().GetHashCode());
        private readonly Dictionary<string,int> feedOrder = new();

        private void MixFeed(bool reset)
        {
            var batch = videos.Values.Where(v=>offsets.ContainsKey(v.Publisher)).Select(v => v.Id).Distinct().Where(id => reset || !feedOrder.ContainsKey(id)).ToArray();
            if (reset) feedOrder.Clear();
            for (int i = batch.Length - 1; i > 0; i--)
            {
                int j = feedRandom.Next(i + 1);
                (batch[i], batch[j]) = (batch[j], batch[i]);
            }
            // Keep the previous first screen out of the next one when the pool permits.
            if (reset && batch.Length > 1 && visibleVideos.Count > 0)
            {
                var recent = new HashSet<string>(visibleVideos.Take(Math.Min(12, batch.Length / 2)).Select(v => v.Id));
                batch = batch.OrderBy(id => recent.Contains(id)).ToArray();
            }
            if (batch.Length == 0) return;
            int nextRank = feedOrder.Count == 0 ? 0 : feedOrder.Values.Max() + 1;
            foreach (var id in batch) feedOrder[id] = nextRank++;
        }

        // One video can belong to several of the locally added spaces.
        private static string SpaceKey(Video v) => v.Uid + "/" + v.Id;

        private void Render()
        {
            if(!IsLoaded && rooms.Count==0)return;
            bool randomFeed = sortMode==0 && selected == 0 && query.Length == 0;
            // Legacy cache entries predate publisher IDs. Accept an exact local nickname only.
            var known = rooms.Where(r=>r.Uid>0 && !string.IsNullOrWhiteSpace(r.Name))
                .GroupBy(r=>r.Name.Trim()).Where(g=>g.Select(r=>r.Uid).Distinct().Count()==1)
                .ToDictionary(g=>g.Key,g=>g.First().Uid);
            var verified = new HashSet<Video>();
            foreach(var v in videos.Values.Where(v=>v.Publisher>0 || v.Byline!=null))
            {
                if (v.Publisher > 0) { verified.Add(v); continue; }
                if (v.Byline == null) continue;
                int end=v.Byline.LastIndexOf(" · ",StringComparison.Ordinal);
                if(end>4 && v.Byline.StartsWith("UP  ",StringComparison.Ordinal) &&
                    known.TryGetValue(v.Byline.Substring(4,end-4).Trim(),out var publisher) &&
                    (v.Publisher==0 || v.Publisher==publisher))
                {
                    v.Publisher=publisher;
                    verified.Add(v);
                }
            }
            if(randomFeed) MixFeed(false);
            var localIds = new HashSet<long>(rooms.Select(r => r.Uid).Where(id => id > 0 && offsets.ContainsKey(id)));
            var matches = videos.Values.Where(v=>verified.Contains(v)).Concat(freshPosts.Values).Where(v => localIds.Contains(v.Uid) && localIds.Contains(v.Publisher) && (selected == 0 || v.Uid == selected) && Matches(v))
                .GroupBy(v => v.Id).Select(g => g.FirstOrDefault(v => v.Publisher == v.Uid) ?? g.First());
            var items = (sortMode==1 ? matches.OrderByDescending(v=>v.PlayCount).ThenByDescending(v=>v.Time) : randomFeed ? matches.OrderBy(v => feedOrder.TryGetValue(v.Id,out var rank) ? rank : int.MaxValue) :
                matches.OrderByDescending(v => v.Time).ThenBy(v => v.Id)).ToArray();
            var names = rooms.GroupBy(r => r.Uid).ToDictionary(g => g.Key, g => g.First().Name);
            foreach (var v in items)
                if (names.TryGetValue(v.Publisher, out var name))
                    v.CardByline = name + " · " + DateTimeOffset.FromUnixTimeSeconds(v.Time).LocalDateTime.ToString("yyyy年MM月dd日");
            if (this.Cards.ItemsSource == null) this.Cards.ItemsSource = this.visibleVideos;
            if (items.Length < visibleVideos.Count || !visibleVideos.SequenceEqual(items.Take(visibleVideos.Count)))
                visibleVideos.Clear();
            for (int i = visibleVideos.Count; i < items.Length; i++) visibleVideos.Add(items[i]);
            if (!busy && HasMore && errors == 0 && query.Length == 0)
                Dispatcher.InvokeAsync(TryPrefetch, System.Windows.Threading.DispatcherPriority.ContextIdle);
            this.Empty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            this.EmptyTitle.Text = this.rooms.Count == 0 ? "还没有添加主播" : this.busy ? "正在加载投稿…" :
                this.errors > 0 ? "投稿暂时无法加载" : this.offsets.Count == 0 ? "正在获取主播资料" :
                this.query.Length > 0 ? "没有匹配的视频" : "还没有投稿";
            this.Hint.Text = this.rooms.Count == 0 ? "请先在首页的直播卡片页添加房间，主播投稿会显示在这里" :
                this.busy ? "" : this.errors > 0 ? "暂时无法读取公开投稿，请稍后重试" :
                this.offsets.Count == 0 ? "稍后刷新，或前往直播间检查主播信息" :
                this.HasMore ? "可继续加载更早的投稿" : "可切换主播或稍后刷新";
            this.More.Visibility = !this.busy && this.HasMore && this.errors == 0 && items.Length == 0 && this.query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            this.Refresh.ToolTip = this.errors>0 ? "部分投稿暂时无法读取，点击刷新" : "刷新投稿";
            this.Refresh.IsEnabled = true;
            this.Status.Text = this.busy ? "正在加载…" : this.offsets.Count == 0 ? "" :
                $"{items.Length} 个视频" + (this.errors > 0 ? $"   ·   {this.errors} 位主播加载失败" :
                this.HasMore ? "" : "   ·   已加载全部可见投稿");
        }

        private sealed class ArchiveIndex
        {
            public List<Video> Items = new();
            public int NextPage = 1;
            public int Count;
            public bool Complete;
            public DateTime Updated;
        }

        private static string ArchiveFile(long uid) => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), kirakiraVersion.ProfileName, "archives", uid + ".json");

        private static ArchiveIndex ReadIndex(long uid)
        {
            try
            {
                var path = ArchiveFile(uid);
                foreach(var file in new[]{path,Path.ChangeExtension(path,"backup.json")})
                {
                    if(!File.Exists(file))continue;
                    try
                    {
                        var index=Newtonsoft.Json.JsonConvert.DeserializeObject<ArchiveIndex>(File.ReadAllText(file));
                        if(index!=null && index.NextPage>0 && index.Items!=null &&
                            index.Items.All(v=>v!=null && v.Uid==uid && !string.IsNullOrEmpty(v.Id)))return index;
                    }
                    catch(Exception ex) when(ex is Newtonsoft.Json.JsonException || ex is IOException)
                    {Log.Debug(ex,"尝试读取备用投稿索引 {Uid}",uid);}
                }
            }
            catch (Exception ex) { Log.Debug(ex, "历史投稿缓存读取失败"); }
            return new ArchiveIndex();
        }

        private static void WriteIndex(long uid, ArchiveIndex index)
        {
            try
            {
                var file = ArchiveFile(uid);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(file, Newtonsoft.Json.JsonConvert.SerializeObject(index));
            }
            catch (Exception ex) { Log.Debug(ex, "历史投稿缓存保存失败"); }
        }

        private static readonly LiveStreamProvider archiveApi = new() { Anonymous = true };
        private static async Task<(List<Video> page, int count)> ArchivePage(long uid, int page, CancellationToken token)
        {
            var url = await archiveApi.SignWbiAsync("https://api.bilibili.com/x/space/wbi/arc/search",
                new SortedDictionary<string,string>(StringComparer.Ordinal)
                {
                    ["mid"] = uid.ToString(), ["pn"] = page.ToString(), ["ps"] = "30",
                    ["order"] = "pubdate", ["tid"] = "0", ["platform"] = "web"
                }, token).ConfigureAwait(false);
            var json = JObject.Parse(await ReadVod(url, "", token).ConfigureAwait(false));
            if ((int?)json["code"] != 0 || json.SelectToken("data.list.vlist") is not JArray rows ||
                json.SelectToken("data.page.count") == null)
                throw new InvalidDataException("投稿列表暂不可用 " + json["code"]);
            var result = new List<Video>();
            foreach (var row in rows)
            {
                var id = (string?)row["bvid"] ?? "";
                if (!Regex.IsMatch(id, "^BV[a-zA-Z0-9]{10}$")) continue;
                var ts = (long?)row["created"] ?? 0;
                var cover = (string?)row["pic"] ?? "";
                string play = (string?)row["play"] ?? "—", dm = (string?)row["video_review"] ?? "—";
                result.Add(new Video
                {
                    Id = id, Uid = uid, Publisher = (long?)row["mid"] ?? 0,  Time = ts, Title = (string?)row["title"] ?? id,
                    Cover = cover.StartsWith("//") ? "https:" + cover : cover,
                    Duration = (string?)row["length"] ?? "", Plays = play, CommentsOnScreen = dm,
                    Stats = play + " 播放   " + dm + " 弹幕",
                    Byline = "UP  " + (string?)row["author"] + " · " + DateTimeOffset.FromUnixTimeSeconds(ts).LocalDateTime.ToString("yyyy年MM月dd日")
                });
            }
            return (result, (int)json.SelectToken("data.page.count")!);
        }

        private readonly Dictionary<string,Video> freshPosts=new();
        private async Task RecentPosts(long[] ids,CancellationToken token)
        {
            foreach(var uid in ids){
                try{
                    token.ThrowIfCancellationRequested();
                    var response=await DynamicsPage.GetFeedAsync(uid,"","",token);
                    if(response.SelectToken("data.items") is not JArray rows)continue;
                    foreach(var row in rows){
                        var post=row.SelectToken("modules.module_dynamic.major.archive");
                        string id=(string?)post?["bvid"]??"";
                        if(!Regex.IsMatch(id,"^BV[a-zA-Z0-9]{10}$") || (long?)row.SelectToken("modules.module_author.mid")!=uid || row["orig"] is JObject)continue;
                        long ts=(long?)row.SelectToken("modules.module_author.pub_ts")??0;
                        if(ts<=0)continue;
                        var v=new Video{Id=id,Uid=uid,Publisher=uid,Time=ts,Title=(string?)post!["title"]??id,
                            Cover=(string?)post["cover"]??"",Duration=(string?)post["duration_text"]??"",
                            Plays=(string?)post.SelectToken("stat.play")??"",CommentsOnScreen=(string?)post.SelectToken("stat.danmaku")??""};
                        v.Stats=v.Plays+" 播放   "+v.CommentsOnScreen+" 弹幕";
                        token.ThrowIfCancellationRequested();
                        freshPosts[SpaceKey(v)]=v;
                    }
                    if(sortMode==2)Render();
                    await Task.Delay(450,token);
                }catch(OperationCanceledException){return;}catch(Exception ex){Log.Debug(ex,"动态投稿补充失败");}
            }
        }

        private bool HasMore => this.Pending().Any();

        private async Task LoadMoreAsync(bool initial = false)
        {
            if (busy) return;
            var ids = (initial ? offsets.Where(x => x.Value != "-").Select(x => x.Key) : Pending()).ToArray();
            if (ids.Length == 0) return;
            using var source = new CancellationTokenSource();
            request = source;
            var token = source.Token;
            busy = true;
            errors = 0;
            Render();
            try
            {
                var queue = new Queue<long>(ids);
                if(sortMode==2)_=RecentPosts(ids,token);
                var states = await Task.Run(() => ids.ToDictionary(id => id, id =>
                {
                    token.ThrowIfCancellationRequested();
                    return ReadIndex(id);
                }), token);
                token.ThrowIfCancellationRequested();
                foreach (var index in states.Values)
                    foreach (var item in index.Items)
                        if (!videos.ContainsKey(SpaceKey(item))) videos[SpaceKey(item)] = item;
                Render();
                // Let startup room lookups settle before starting anonymous archive requests.
                if(initial) await Task.Delay(900,token);
                var visited = new HashSet<long>();
                var lists = ids.ToDictionary(id => id, id => states[id].Items.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First()));
                int calls = 0;
                while (queue.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    var uid = queue.Dequeue();
                    var index = states[uid];
                    var byId = lists[uid];
                    bool first = visited.Add(uid);
                    int pn = first ? 1 : index.NextPage;
                    try
                    {
                        if (calls++ > 0) await Task.Delay(850, token);
                        var (batch, count) = await ArchivePage(uid, pn, token);
                        token.ThrowIfCancellationRequested();
                        if (count > 0 && batch.Count == 0) throw new InvalidDataException("投稿页为空");
                        if (first && index.Complete && index.Count == count &&
                            (DateTime.UtcNow - index.Updated).TotalHours < 24 && batch.All(v => byId.ContainsKey(v.Id)))
                        {
                            // Keep the full archive, refresh the newest page on every visit.
                        }
                        else if (first && (index.Complete || index.Count != count))
                        {
                            byId.Clear();
                            index.Complete = false;
                            index.NextPage = 1;
                        }
                        if (pn > 1 && batch.All(v => byId.ContainsKey(v.Id)))
                            throw new InvalidDataException("投稿页重复");
                        foreach (var video in batch)
                        {
                            byId[video.Id] = video;
                            videos[SpaceKey(video)] = video;
                        }
                        index.Count = count;
                        if (!index.Complete)
                        {
                            index.NextPage = Math.Max(index.NextPage, pn + 1);
                            index.Complete = byId.Count >= count;
                            if (index.Complete) index.Updated = DateTime.UtcNow;
                        }
                        if (index.Complete)
                        {
                            foreach (var key in videos.Where(x => x.Value.Uid == uid && !byId.ContainsKey(x.Value.Id)).Select(x => x.Key).ToList())
                            { videos.Remove(key);  }
                            offsets[uid] = "-";
                        }
                        else queue.Enqueue(uid);
                        if (first || index.Complete || pn % 5 == 0)
                        {
                            index.Items = byId.Values.ToList();
                            await Task.Run(() => WriteIndex(uid, index), token);
                            token.ThrowIfCancellationRequested();
                        }
                        Render();
                    }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested) return;
                        errors++;
                        Log.Warning("历史投稿索引未完成 {Uid} {Reason}",uid,ex.GetType().Name);
                        if(ex is HttpRequestException || ex.Message.Contains("-352") || ex.Message.Contains("-412") || ex.Message.Contains("-429"))break;
                    }
                }

            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (request == source)
                {
                    request = null;
                    busy = false;
                    Render();
                }
            }
        }

        private void FeedBarScroll(object sender,System.Windows.Controls.Primitives.ScrollEventArgs e) => FeedScroll.ScrollToVerticalOffset(e.NewValue);
        private void Scrolled(object sender, ScrollChangedEventArgs e)
        {

            if (e.VerticalChange > 0 || e.ViewportHeightChange > 0) TryPrefetch();
        }

        private void TryPrefetch()
        {
            if (category == "" && IsLoaded && !busy && errors == 0 && HasMore && Viewer.Visibility != Visibility.Visible &&
                FeedScroll.ViewportHeight > 0 && FeedScroll.ScrollableHeight - FeedScroll.VerticalOffset <
                Math.Max(360, FeedScroll.ViewportHeight * .8))
                _ = this.LoadMoreAsync();
        }

        private void More_Click(object sender, RoutedEventArgs e) => _ = this.LoadMoreAsync();
        private void Refresh_Click(object sender, RoutedEventArgs e) => this.RefreshFeed();

        private void RefreshFeed()
        {
            if (sortMode==0 && selected==0 && query.Length==0) MixFeed(true);
            this.Cancel();
            errors=0;
            this.BackToTop();
            foreach (var id in this.offsets.Keys.ToArray()) this.offsets[id] = "";
            this.SyncRooms();
        }


        internal void BackToTop() => this.FeedScroll.ScrollToTop();

        private void ResizeFeed(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged || e.NewSize.Width < 1) return;
            
            var available = Math.Floor(e.NewSize.Width);
            var gap = available < 960 ? 14 : 20;
            var minimum = available < 960 ? 208 : 230;
            var columns = Math.Max(1, (int)((available + gap) / (minimum + gap)));
            var width = Math.Floor((available - (columns - 1) * gap) / columns);
            var height = Math.Round(width * 9 / 16);

            var repeater = (ModernWpf.Controls.ItemsRepeater)sender;
            repeater.Resources["FeedCoverHeight"] = new GridLength(height);
            if (repeater.Layout is ModernWpf.Controls.UniformGridLayout layout)
            {
                layout.MinColumnSpacing = gap;
                layout.MinRowSpacing = gap + 20;
                layout.MinItemWidth = minimum;
                layout.MinItemHeight = height + 73;
            }
        }

        private void CoverSizeChanged(object sender, SizeChangedEventArgs e) =>
            ((Border)sender).Clip = new RectangleGeometry(new Rect(e.NewSize), 5, 5);

        private void CoverLoaded(object sender, RoutedEventArgs e) => _ = LoadCoverAsync((Image)sender);
        private void CoverChanged(object sender, DependencyPropertyChangedEventArgs e) => _ = LoadCoverAsync((Image)sender);

        private static async Task LoadCoverAsync(Image image)
        {
            if (!image.IsLoaded || image.Tag == image.DataContext) return;
            image.Source = null;
            image.Tag = image.DataContext;
            if (image.DataContext is not Video video) return;
            var url = Regex.Replace(video.Cover, "^(http:)?//", "https://");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !uri.Host.EndsWith(".hdslb.com", StringComparison.OrdinalIgnoreCase)) return;
            await downloads.WaitAsync();
            try
            {
                if (image.DataContext != video) return;
                if (!image.IsLoaded) { image.Tag = null; return; }
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Referrer = new Uri("https://www.bilibili.com/");
                using var res = await covers.SendAsync(req);
                res.EnsureSuccessStatusCode();
                using var stream = new MemoryStream(await res.Content.ReadAsByteArrayAsync());
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.StreamSource = stream;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 512;
                bmp.EndInit();
                bmp.Freeze();
                if (image.DataContext == video) image.Source = bmp;
            }
            catch (Exception ex) { Log.Debug(ex, "视频封面加载失败"); }
            finally { downloads.Release(); }
        }

        private void CloseViewer_Click(object sender, RoutedEventArgs e) => RootPage.Current?.LeaveVideo();
        internal bool ExitVideo()
        {
            if (Viewer.Visibility != Visibility.Visible)
            {
                if (LibraryPanel.Visibility != Visibility.Visible) return false;
                HideLibrary();
                RootPage.Current?.UpdateFeedTabs();
                return true;
            }
            CloseViewer();
            return true;
        }

        private void CloseViewer()
        {
            HideCreator();
            if (Viewer.Visibility == Visibility.Visible) RootPage.Current?.VideoOpened(false);
            past.Clear(); future.Clear();
            StopVideo();
            Viewer.Visibility = Visibility.Collapsed;
        }
    }
}
