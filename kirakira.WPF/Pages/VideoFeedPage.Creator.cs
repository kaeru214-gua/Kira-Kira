using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private CancellationTokenSource? spaceRequest;
        private readonly Dictionary<string, Video> spaceVideos = new();
        private Video? returnVideo;
        private long spaceUid;
        private int nextArchivePage;
        private bool weekSelected, returnRadio, returnSong;

        private void OpenCreator(object sender, RoutedEventArgs e)
        {
            if (authorId <= 0 || QueuePanel.DataContext is not Video video) return;
            spaceUid = authorId;
            returnVideo = new Video { Id = video.Id, PartId = contentId, StartMs = Math.Max(0, player?.Time ?? 0), Title = video.Title };
            returnRadio = radioActive;
            returnSong = songActive;
            CreatorPortrait.ImageSource = Face.ImageSource;
            CreatorName.Text = video.Byline;
            CreatorDetails.Text = $"UID {spaceUid}    {Fans.Text}";
            StopVideo();
            Viewer.Visibility = Visibility.Collapsed;
            CreatorPanel.Visibility = Visibility.Visible;
            RootPage.Current?.CreatorOpened();
            CreatorTabClick(ArchiveTab, e);
        }

        private void HideCreator()
        {
            WeekDetail.Child=null;WeekDetail.Visibility=Visibility.Collapsed;
            spaceRequest?.Cancel();
            spaceRequest?.Dispose();
            spaceRequest = null;
            CreatorPanel.Visibility = Visibility.Collapsed;
            CreatorPortrait.ImageSource = null;
            CreatorCards.ItemsSource = null;
            WeekRows.Children.Clear();
            spaceVideos.Clear();
            spaceUid = 0;
            returnVideo = null;
        }

        internal bool ReturnFromCreator()
        {
            if (DynamicsPage.BackFromPost(WeekDetail)) return true;
            if (returnVideo == null) return false;
            _ = StartVideo(returnVideo, returnRadio, returnSong);
            return true;
        }

        private void BackToPlayer(object sender, RoutedEventArgs e) => ReturnFromCreator();
        private void VisitCreator(object sender, RoutedEventArgs e) => OpenSpaceUrl($"https://space.bilibili.com/{spaceUid}");

        private void OpenSpaceUrl(string link)
        {
            if (System.Text.RegularExpressions.Regex.IsMatch(link, "^BV[a-zA-Z0-9]{10}$"))
                link = "https://www.bilibili.com/video/" + link;
            if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !uri.Host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception) { CreatorStatus.Text = "无法打开浏览器"; }
        }

        private void CreatorTabClick(object sender, RoutedEventArgs e)
        {
            if (spaceUid <= 0) return;
            spaceRequest?.Cancel();
            spaceRequest?.Dispose();
            spaceRequest = new CancellationTokenSource();
            var token = spaceRequest.Token;
            if (sender == ActivityTab || sender == ArchiveTab) weekSelected = sender == ActivityTab;
            ArchiveTab.SetResourceReference(BackgroundProperty, weekSelected ? "MacControlBrush" : "MacAccentSoftBrush");
            ActivityTab.SetResourceReference(BackgroundProperty, weekSelected ? "MacAccentSoftBrush" : "MacControlBrush");
            CreatorHost.Visibility = weekSelected ? Visibility.Collapsed : Visibility.Visible;
            CreatorWeek.Visibility = weekSelected ? Visibility.Visible : Visibility.Collapsed;
            MoreArchives.Visibility = Visibility.Collapsed;
            CreatorScroll.ScrollToTop();
            CreatorWeek.ScrollToTop();
            CreatorCards.ItemsSource = null;
            WeekRows.Children.Clear();
            spaceVideos.Clear();
            nextArchivePage = 1;
            if (weekSelected) _ = LoadCreatorWeekAsync(spaceUid, token);
            else _ = LoadCreatorArchiveAsync(spaceUid, token);
        }

        private void NextArchive(object sender, RoutedEventArgs e)
        {
            if (spaceRequest != null && !weekSelected) _ = LoadCreatorArchiveAsync(spaceUid, spaceRequest.Token);
        }

        private void ShowArchive(IEnumerable<Video> batch)
        {
            foreach (var item in batch.Where(v => v.Uid == spaceUid && !string.IsNullOrWhiteSpace(v.Id)))
                spaceVideos[item.Id] = new Video {
                    Id = item.Id, Cover = item.Cover, Title = item.Title, Duration = item.Duration,
                    Plays = item.Plays, CommentsOnScreen = item.CommentsOnScreen, Stats = item.Stats,
                    Time = item.Time, Byline = CreatorName.Text,
                    CardByline = CreatorName.Text + " · " + DateTimeOffset.FromUnixTimeSeconds(item.Time).LocalDateTime.ToString("yyyy年MM月dd日")
                };
            var offset = CreatorScroll.VerticalOffset;
            CreatorCards.ItemsSource = spaceVideos.Values.OrderByDescending(v => v.Time).ToArray();
            CreatorScroll.ScrollToVerticalOffset(offset);
        }

        private async Task LoadCreatorArchiveAsync(long uid, CancellationToken token)
        {
            MoreArchives.Visibility = Visibility.Collapsed;
            CreatorStatus.Text = "正在获取投稿…";
            try
            {
                if (nextArchivePage == 1)
                {
                    var cache = await Task.Run(() => ReadIndex(uid).Items, token);
                    token.ThrowIfCancellationRequested();
                    ShowArchive(cache.Concat(videos.Values).Concat(freshPosts.Values));
                }
                var (page, count) = await ArchivePage(uid, nextArchivePage, token);
                token.ThrowIfCancellationRequested();
                if (nextArchivePage == 1) spaceVideos.Clear();
                ShowArchive(page);
                CreatorStatus.Text = count == 0 ? "暂无投稿" : $"已显示 {spaceVideos.Count} / {count} 条投稿";
                if (nextArchivePage * 30 < count && page.Count > 0)
                {
                    nextArchivePage++;
                    MoreArchives.Content = "更多投稿";
                    MoreArchives.Visibility = Visibility.Visible;
                }
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                CreatorStatus.Text = spaceVideos.Count == 0 ? "暂时无法获取投稿" :
                    nextArchivePage == 1 ? $"暂时无法刷新，显示缓存的 {spaceVideos.Count} 条投稿" : "暂时无法获取后续投稿";
                MoreArchives.Content = "重试";
                MoreArchives.Visibility = Visibility.Visible;
            }
            catch (Exception) when (token.IsCancellationRequested) { }
        }

        private async Task LoadCreatorWeekAsync(long uid, CancellationToken token)
        {
            CreatorStatus.Text = "正在获取本周动态…";
            try
            {
                var now = DateTimeOffset.Now;
                var monday = DynamicsPage.Monday(now.LocalDateTime);
                var cookie = await DynamicsPage.GetFeedCookieAsync();
                var cursors = new HashSet<string>();
                var ids = new HashSet<string>();
                var entries = new List<DynamicsPage.DynamicItem>();
                string offset = "";
                while (cursors.Add(offset))
                {
                    token.ThrowIfCancellationRequested();
                    var data = await DynamicsPage.GetFeedAsync(uid, offset, cookie, token);
                    token.ThrowIfCancellationRequested();
                    if ((int?)data["code"] == 0 && data.SelectToken("data.items") == null && (bool?)data.SelectToken("data.has_more") == false) break;
                    if ((int?)data["code"] != 0 || data.SelectToken("data.items") is not JArray rows)
                        throw new InvalidOperationException();
                    bool crossedMonday = false;
                    foreach (var item in rows.OfType<JObject>())
                    {
                        var author = (long?)item.SelectToken("modules.module_author.mid");
                        if (author.HasValue && author.Value != uid) continue;
                        var stamp = (long?)item.SelectToken("modules.module_author.pub_ts") ?? 0;
                        if (stamp > 0 && stamp < monday && (string?)item.SelectToken("modules.module_tag.text") != "置顶")
                            crossedMonday = true;
                        if (!DynamicsPage.InWeek(stamp, monday, now.ToUnixTimeSeconds())) continue;
                        if (item["id_str"] is JToken id && !ids.Add(id.ToString())) continue;
                        entries.Add(DynamicsPage.ParseEntry(item, CreatorName.Text, Brushes.Transparent, false));
                    }
                    offset = (string?)data.SelectToken("data.offset") ?? "";
                    if (crossedMonday || rows.Count == 0 || offset.Length == 0 || (bool?)data.SelectToken("data.has_more") != true) break;
                }
                foreach (var entry in entries.OrderByDescending(v => v.PubTs))
                {
                    var body = new StackPanel();
                    var time = new TextBlock { Text = entry.Time, FontSize = 13 };
                    time.SetResourceReference(TextBlock.ForegroundProperty, "MacAccentTextBrush");
                    body.Children.Add(time);
                    body.Children.Add(new TextBlock { Text = entry.Text, TextWrapping = TextWrapping.Wrap,
                        FontSize = 15, LineHeight = 24, Margin = new Thickness(0, 6, 0, 6) });
                    if (Picture(entry.ImageUrl) is ImageSource image)
                        body.Children.Add(new Image { Source = image, MaxHeight = 200, MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left });
                    var button = new Button { Content = body, HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(18, 12, 18, 12),
                        Margin = new Thickness(0, 0, 12, 12), ToolTip = "查看动态详情" };
                    button.SetResourceReference(BackgroundProperty, "MacCardBrush");
                    button.Click += (_, __) => DynamicsPage.ShowPost(WeekDetail,entry);
                    WeekRows.Children.Add(button);
                }
                CreatorStatus.Text = entries.Count == 0 ? "暂未获取到本周动态" : $"本周动态 · {entries.Count} 条";
            }
            catch (Exception) { if (!token.IsCancellationRequested) CreatorStatus.Text = "本周动态获取失败，请刷新重试"; }
        }
    }
}
