using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private sealed class Folder
        {
            public long Id { get; set; }
            public string Title { get; set; } = "";
        }
        private readonly ObservableCollection<Video> library = new();
        private CancellationTokenSource? libraryRequest;
        private string category = "";
        private int libraryPage;
        private string HistoryFile => Path.Combine(AppContext.BaseDirectory,
            $"history-{UserSessionStore.Load()?.Uid ?? 0}.json");

        private List<Video> ReadProgress()
        {
            try
            {
                if (File.Exists(HistoryFile))
                    return JsonConvert.DeserializeObject<List<Video>>(File.ReadAllText(HistoryFile)) ?? new();
            }
            catch (Exception ex) { Serilog.Log.Debug(ex,"读取本机播放进度失败"); }
            return new();
        }

        private void SaveProgress()
        {
            if (player == null || contentId == 0 || QueuePanel.DataContext is not Video video || player.Time < 1000) return;
            try
            {
                var rows = ReadProgress();
                rows.RemoveAll(x => x.Id == video.Id && x.PartId == contentId);
                long position = player.Length > 0 && player.Time >= player.Length - 4000 ? 0 : player.Time;
                rows.Insert(0,new Video { Id = video.Id, PartId = contentId, Title = video.Title, Cover = coverUrl,
                    Byline = video.Byline + " · " + DateTime.Now.ToString("MM-dd HH:mm"),
                    Stats = position == 0 ? "已看完" : "继续观看  " + FormatTime(position), StartMs = position });
                var path = HistoryFile;
                File.WriteAllText(path + ".tmp", JsonConvert.SerializeObject(rows.Take(200)));
                if (File.Exists(path)) File.Replace(path + ".tmp",path,null);
                else File.Move(path + ".tmp",path);
                if (category == "history") ShowHistory();
            }
            catch (Exception ex) { Serilog.Log.Warning(ex,"保存本机播放进度失败"); }
        }

        private void ShowHistory()
        {
            library.Clear();
            foreach (var video in ReadProgress()) library.Add(video);
            LibraryState.Text = library.Count == 0 ? "本机暂无观看记录" : $"本机最近 {library.Count} 条 · 点击续播";
        }

        private void HideLibrary()
        {
            category = "";
            songJob?.Cancel();
            SongTools.Visibility = Visibility.Collapsed;
            replayJob?.Cancel();
            RadioTools.Visibility = Visibility.Collapsed;
            libraryRequest?.Cancel();
            libraryRequest?.Dispose();
            libraryRequest = null;
            FeedHost.Visibility = Visibility.Visible;
            LibraryPanel.Visibility = Visibility.Collapsed;
            library.Clear();
        }
        private void CloseLibrary(object sender,RoutedEventArgs e) => HideLibrary();
        private void PlayLibrary(object sender,RoutedEventArgs e)
        {
            if (category == "songs" && ((Button)sender).DataContext is Video track) { BeginSongs(track); return; }
            if (((Button)sender).DataContext is Video selected && category == "radio") { PlayRadio(selected,0); return; }
            if (((Button)sender).DataContext is Video item)
                _ = StartVideo(new Video { Id = item.Id, Title = item.Title, PartId = item.PartId, StartMs = item.StartMs });
        }

        private static async Task<JObject> AccountData(string path,CancellationToken token)
        {
            var cookie = UserSessionStore.Load()?.Cookie;
            if (string.IsNullOrWhiteSpace(cookie)) throw new InvalidOperationException("请先登录");
            var json = JObject.Parse(await ReadVod("https://api.bilibili.com/x/" + path,cookie,token));
            token.ThrowIfCancellationRequested();
            if ((int?)json["code"] != 0 || json["data"] is not JObject data)
                throw new InvalidOperationException((string?)json["message"] ?? "读取失败");
            return data;
        }

        private async void LibraryClick(object sender,RoutedEventArgs e)
        {
            HideLibrary();
            var btn = (Button)sender;
            category = (string)btn.Tag;
            LibraryTitle.Text = (string)btn.Content;
            FeedHost.Visibility = Visibility.Collapsed;
            foreach (Button entry in LibraryTabs.Children) entry.IsEnabled = entry != btn;
            RootPage.Current?.UpdateFeedTabs();
            LibraryPanel.Visibility = Visibility.Visible;
            LibraryMore.Visibility = Visibility.Collapsed;
            LibraryRows.ItemsSource = library;
            libraryPage = 0;
            FolderList.ItemsSource = null;
            FolderList.Visibility = category == "favorites" ? Visibility.Visible : Visibility.Collapsed;
            libraryRequest = new CancellationTokenSource();
            var ct = libraryRequest.Token;
            if (category == "songs") { OpenSongs(); return; }
            if (category == "radio") { PrepareReplays(); ShowRadio(); return; }
            if (category == "history") { ShowHistory(); return; }
            if (category == "later") { await LoadLibrary(ct); return; }
            LibraryState.Text = "读取收藏夹…";
            try
            {
                var data = await AccountData("v3/fav/folder/created/list-all?up_mid=" + UserSessionStore.Load()?.Uid,ct);
                var folders = (data["list"] as JArray ?? new JArray())
                    .Select(x => new Folder { Id = (long?)x["id"] ?? 0, Title = (string?)x["title"] ?? "" }).ToList();
                FolderList.ItemsSource = folders;
                if (folders.Count > 0) FolderList.SelectedIndex = 0;
                else LibraryState.Text = "暂无收藏夹";
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) LibraryState.Text = ex.Message; }
        }

        private async void ChangeFolder(object sender,SelectionChangedEventArgs e)
        {
            if (category != "favorites" || FolderList.SelectedItem is not Folder) return;
            libraryRequest?.Cancel();
            libraryRequest?.Dispose();
            libraryRequest = new CancellationTokenSource();
            libraryPage = 0;
            library.Clear();
            await LoadLibrary(libraryRequest.Token);
        }

        private async void LoadLibraryMore(object sender,RoutedEventArgs e)
        {
            if (libraryRequest != null) await LoadLibrary(libraryRequest.Token);
        }

        private async Task LoadLibrary(CancellationToken ct)
        {
            LibraryState.Text = "加载中…";
            LibraryMore.Visibility = Visibility.Collapsed;
            bool later = category == "later";
            try
            {
                var path = later ? "v2/history/toview" :
                    $"v3/fav/resource/list?media_id={((Folder)FolderList.SelectedItem).Id}&pn={libraryPage+1}&ps=20&platform=web";
                var data = await AccountData(path,ct);
                var items = data[later ? "list" : "medias"] as JArray ?? new JArray();
                foreach (var x in items)
                {
                    var id = (string?)x["bvid"] ?? (string?)x["bv_id"];
                    if (id == null || !System.Text.RegularExpressions.Regex.IsMatch(id,"^BV[a-zA-Z0-9]{10}$")) continue;
                    library.Add(new Video { Id = id, ArchiveId = (long?)x["aid"] ?? 0, Title = (string?)x["title"] ?? id,
                        Cover = (string?)x[later ? "pic" : "cover"] ?? "",
                        Byline = (string?)x.SelectToken(later ? "owner.name" : "upper.name") ?? "",
                        Stats = FormatTime(((long?)x["duration"] ?? 0)*1000),
                        Removal = later ? Visibility.Visible : Visibility.Collapsed });
                }
                libraryPage++;
                LibraryMore.Visibility = !later && items.Count > 0 && (bool?)data["has_more"] == true ? Visibility.Visible : Visibility.Collapsed;
                LibraryState.Text = library.Count == 0 ? "暂无可播放视频" : $"已加载 {library.Count} 条";
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) { LibraryState.Text = ex.Message; LibraryMore.Visibility = Visibility.Visible; }
            }
        }

        private async void AddLater(object sender,RoutedEventArgs e)
        {
            if (viewing == null || aid <= 0) return;
            var ct = viewing.Token;
            try
            {
                await SendAction("v2/history/toview/add",new(){ ["aid"]=aid.ToString() },ct);
                ViewerHint.Text = "已加入稍后再看";
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = ex.Message; }
        }

        private async void RemoveLater(object sender,RoutedEventArgs e)
        {
            if (libraryRequest == null || ((Button)sender).DataContext is not Video video || video.ArchiveId <= 0) return;
            var ct = libraryRequest.Token;
            try
            {
                await SendAction("v2/history/toview/del",new(){ ["aid"]=video.ArchiveId.ToString() },ct);
                library.Remove(video);
                LibraryState.Text = $"剩余 {library.Count} 条";
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) LibraryState.Text = ex.Message; }
        }

        private void ChooseFavorite(Button button,JObject folders,CancellationToken ct)
        {
            var menu = new ContextMenu { PlacementTarget = button };
            var rid = aid;
            foreach (var folder in folders["list"] as JArray ?? new JArray())
            {
                var item = new MenuItem { Header = (string?)folder["title"] };
                item.Click += async (_,__) =>
                {
                    if (ct.IsCancellationRequested) return;
                    try
                    {
                        await SendAction("v3/fav/resource/deal",new(){ ["rid"]=rid.ToString(), ["type"]="2",
                            ["add_media_ids"]=folder["id"]!.ToString() },ct);
                        if(ct.IsCancellationRequested)return;
                        voteVersion++; StarGlyph.Active=true;
                        ViewerHint.Text = "已收藏到 " + item.Header;
                    }
                    catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = ex.Message; }
                };
                menu.Items.Add(item);
            }
            if (menu.Items.Count == 0) throw new InvalidOperationException("未找到收藏夹");
            menu.IsOpen = true;
        }

        private Video? nextPart;
        private readonly List<(double From,double To,string Text)> captionRows = new();
        private void PlaySelection(Video item)
        {
            if (QueuePanel.DataContext is Video previous) past.Push(previous);
            future.Clear();
            _ = StartVideo(item);
        }

        private ComboBox Picker(string label, string[] labels, int selected, Action<int> pick)
        {
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0,5,0,0), ItemsSource = labels, ToolTip = label, SelectedIndex = selected };
            box.SelectionChanged += (_,__) => { if (box.SelectedIndex >= 0) pick(box.SelectedIndex); };
            if (label == "字幕")
            {
                SubtitleMenu.Tag = box;
                SubtitleMenu.Visibility = Visibility.Collapsed;
            }
            else PartsPanel.Children.Add(box);
            return box;
        }

        private long SelectPart(Video video,JObject info)
        {
            var pages = info["pages"] as JArray ?? new JArray();
            int index = Math.Max(0, pages.ToList().FindIndex(p => (long?)p["cid"] == video.PartId));
            video.RuntimeMs = 1000L * (pages.Count > 0 ? (long?)pages[index]["duration"] ?? 0 : (long?)info["duration"] ?? 0);
            var cid = pages.Count > 0 ? (long)pages[index]["cid"]! : (long)info["cid"]!;
            if (pages.Count > 1)
            {
                Video Part(int i) => new() { Id = video.Id, PartId = (long)pages[i]["cid"]!, Title = video.Title };
                Picker("选集",pages.Select((p,i) => $"P{i+1}   {p["part"]}").ToArray(),index,i => PlaySelection(Part(i)));
                video.Title += " · P" + (index+1);
                if (index+1 < pages.Count) nextPart = Part(index+1);
            }
            var season = info.SelectTokens("ugc_season.sections[*].episodes[*]")
                .Where(t => !string.IsNullOrWhiteSpace((string?)t["bvid"])).ToList();
            if (season.Count > 1)
            {
                int chosen = season.FindIndex(t => (string?)t["bvid"] == video.Id);
                Video Episode(int i) => new() { Id = (string)season[i]["bvid"]!, Title = (string?)season[i]["title"] ?? "" };
                Picker("合集",season.Select(t => "合集 · " + t["title"]).ToArray(),chosen,i => PlaySelection(Episode(i)));
                if (nextPart == null && chosen >= 0 && chosen+1 < season.Count) nextPart = Episode(chosen+1);
            }
            hasParts = pages.Count > 1 || season.Count > 1;
            UpdatePartOption();
            return cid;
        }

        private async Task LoadExtras(CancellationToken ct)
        {
            try
            {
                var data = await Api($"player/v2?aid={aid}&cid={contentId}",ct);
                if (data["view_points"] is JArray chapters && chapters.Count > 0)
                {
                    var labels = chapters.Select(t => FormatTime(((long?)t["from"] ?? 0)*1000) + "   " + t["content"]);
                    Picker("章节",new[]{"跳转章节"}.Concat(labels).ToArray(),0,i =>
                    {
                        if (i > 0 && player?.IsSeekable == true) player.Time = ((long?)chapters[i-1]["from"] ?? 0)*1000;
                    });
                }
                if (data.SelectToken("subtitle.subtitles") is JArray subtitles && subtitles.Count > 0)
                {
                    int generation = 0;
                    Picker("字幕",new[]{"关闭字幕"}.Concat(subtitles.Select(t => "字幕 · " + t["lan_doc"])).ToArray(),0,async i =>
                    {
                        var current = ++generation;
                        captionRows.Clear();
                        SubtitleBox.Visibility = Visibility.Collapsed;
                        if (i == 0) return;
                        try
                        {
                            var url = (string?)subtitles[i-1]["subtitle_url"] ?? "";
                            if (url.StartsWith("//")) url = "https:" + url;
                            var uri = new Uri(url);
                            if (uri.Scheme != "https" || !(uri.Host.EndsWith(".hdslb.com") || uri.Host.EndsWith(".bilibili.com") || uri.Host.EndsWith(".biliapi.net")))
                                throw new InvalidOperationException();
                            var text = await ReadVod(uri.AbsoluteUri,"",ct);
                            if (ct.IsCancellationRequested || current != generation) return;
                            var rows = (JArray)JObject.Parse(text)["body"]!;
                            captionRows.AddRange(rows.Select(t => ((double)t["from"]!, (double)t["to"]!, (string?)t["content"] ?? "")));
                        }
                        catch (Exception) { if (!ct.IsCancellationRequested && current == generation) ViewerHint.Text = "字幕暂不可用"; }
                    });
                }
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) Serilog.Log.Debug(ex,"视频扩展信息不可用"); }
        }

        private void UpdateCaptions(long now)
        {
            if (captionRows.Count == 0) return;
            double time = now / 1000d;
            int lo = 0, hi = captionRows.Count;
            while (lo < hi)
            {
                int mid = (lo+hi)/2;
                if (captionRows[mid].From <= time) lo = mid+1;
                else hi = mid;
            }
            var text = lo > 0 && captionRows[lo-1].To > time ? captionRows[lo-1].Text : "";
            Caption.Text = text;
            SubtitleBox.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
