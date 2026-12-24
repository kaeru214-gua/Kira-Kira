using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;
using Newtonsoft.Json;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private sealed class ReplaySource
        {
            public long Owner, Id;
            public bool Season;
            public string Name = "";
            public int Total;
            public bool Likely => Name.Contains("回放") || Name.Contains("录播") || Name.Contains("直播录像");
            public string Title => (Season ? "合集 · " : "系列 · ") + Name + (Total > 0 ? $" ({Total})" : "");
        }

        private CancellationTokenSource? replayJob;
        private const string ReplayHelp = "输入主播 UID 查找公开系列和合集，优先显示回放。导入会追加到本机节目单，多分 P 投稿逐集加入。";

        private void PrepareReplays()
        {
            replayJob?.Cancel();
            replayJob = null;
            ReplayUid.ItemsSource = rooms.Where(r => r.Uid > 0).GroupBy(r => r.Uid)
                .Select(g => new Folder { Id = g.Key, Title = $"{g.Key}  {g.First().Name}" }).ToList();
            ReplayUid.Text = selected > 0 ? selected.ToString() : "";
            SourceHint.Text = ReplayHelp;
            UpdateSyncLabel();
            SourceList.ItemsSource = null;
            SetImportBusy(false);
        }

        private long ReplayOwner() => long.TryParse(ReplayUid.Text.Trim().Split(' ')[0], out var uid) ? uid : 0;

        private void SetImportBusy(bool busy)
        {
            FollowReplay.IsEnabled = SyncReplay.IsEnabled = !busy;
            ReplayUid.IsEnabled = FindSources.IsEnabled = SourceList.IsEnabled = ReplayRange.IsEnabled = !busy;
            ImportSource.IsEnabled = !busy && SourceList.SelectedItem is ReplaySource;
            CancelSource.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CancelReplays(object sender, RoutedEventArgs e) => replayJob?.Cancel();

        private async Task RunReplayJob(Func<CancellationToken,Task> action)
        {
            if (replayJob != null) return;
            using var job = new CancellationTokenSource();
            replayJob = job;
            foregroundJobs++;
            SetImportBusy(true);
            try { await action(job.Token); }
            catch (OperationCanceledException) when (job.IsCancellationRequested)
            {
                if (job == replayJob) SourceHint.Text = "已取消，节目单未改动";
            }
            catch (Exception ex)
            {
                if (job == replayJob) SourceHint.Text = "读取或保存失败 · " + ex.Message;
            }
            finally
            {
                foregroundJobs--;
                if (job == replayJob) { replayJob = null; SetImportBusy(false); }
            }
        }

        private async void FindReplays(object sender, RoutedEventArgs e)
        {
            SourceList.ItemsSource = null;
            ImportSource.IsEnabled = false;
            long uid = ReplayOwner();
            if (uid <= 0) { SourceHint.Text = "请输入数字 UID，或从下拉框选择主播"; return; }
            await RunReplayJob(async ct =>
            {
                var sources = new List<ReplaySource>();
                for (int page = 1; ; page++)
                {
                    SourceHint.Text = $"正在查找系列和合集 · 第 {page} 页";
                    var data = await AccountData($"polymer/web-space/seasons_series_list?mid={uid}&page_size=20&page_num={page}&web_location=333.1387", ct);
                    var lists = data["items_lists"] ?? data;
                    int before = sources.Count;
                    foreach (bool season in new[] { false, true })
                    foreach (var item in lists[season ? "seasons_list" : "series_list"] as JArray ?? new JArray())
                    {
                        var meta = item["meta"] ?? item;
                        long id = (long?)meta[season ? "season_id" : "series_id"] ?? (long?)item["id"] ?? 0;
                        if (id <= 0 || sources.Any(x => x.Season == season && x.Id == id)) continue;
                        sources.Add(new ReplaySource { Owner = uid, Id = id, Season = season,
                            Name = (string?)meta["name"] ?? id.ToString(), Total = (int?)meta["total"] ?? 0 });
                    }
                    if (sources.Count - before < 20) break;
                    await Task.Delay(500,ct);
                }
                SourceList.ItemsSource = sources.OrderByDescending(x => x.Likely).ThenByDescending(x => x.Total).ToList();
                if (sources.Count > 0) SourceList.SelectedIndex = 0;
                SourceHint.Text = sources.Count == 0 ? "没有找到公开的系列或合集，可在视频简介中手动加入" :
                    $"共 {sources.Count} 个来源，疑似回放 {sources.Count(x => x.Likely)} 个。请核对选中的来源再导入。";
            });
        }

        private async void ImportReplays(object sender, RoutedEventArgs e)
        {
            if (SourceList.SelectedItem is not ReplaySource source) return;
            if (source.Owner != ReplayOwner()) { SourceHint.Text = "主播已更改，请重新查找"; return; }
            await RunReplayJob(async ct =>
            {
                int limit = ReplayRange.SelectedIndex == 0 ? 5 : ReplayRange.SelectedIndex == 1 ? 30 : int.MaxValue;
                var result = await FetchReplays(source,limit,null,false,ct,msg => SourceHint.Text = msg);
                var pending = result.Pending;
                int skipped = result.Skipped;
                var channel = ReadChannel();
                var keys = new HashSet<long>(channel.Rows.Select(x => x.PartId));
                var added = pending.Where(x => keys.Add(x.PartId)).ToList();
                if (added.Count > 0)
                {
                    if (channel.Rows.Count == 0) channel.Epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    channel.Rows.AddRange(added);
                    WriteChannel(channel);
                    ShowRadio();
                }
                SourceHint.Text = $"已加入 {added.Count} 个节目 · 重复 {pending.Count - added.Count} 个 · 无效 {skipped} 个";
            });
        }

        private static async Task<(List<Video> Pending, HashSet<string> Seen, int Skipped)> FetchReplays(
            ReplaySource source, int limit, HashSet<string>? known, bool baseline, CancellationToken ct, Action<string> report)
        {
                var path = RadioPath;
                var cache = LoadCache(path, source);
                int initialCount = cache.Count;
                var seen = new HashSet<string>();
                var pending = new List<Video>();
                int skipped = 0;
                try
                {
                for (int page = 1; ; page++)
                {
                    report($"正在读取第 {page} 页 · 已找到 {pending.Count} 个节目");
                    string query = source.Season
                        ? $"polymer/web-space/seasons_archives_list?mid={source.Owner}&season_id={source.Id}&sort_reverse=false&page_num={page}&page_size=30"
                        : $"series/archives?mid={source.Owner}&series_id={source.Id}&only_normal=true&sort=desc&pn={page}&ps=30";
                    if (path != RadioPath) throw new OperationCanceledException();
                    var data = await AccountData(query,ct);
                    var items = data["archives"] as JArray ?? throw new InvalidDataException("来源没有投稿列表");
                    int before = seen.Count;
                    foreach (var item in items)
                    {
                        if (seen.Count >= limit) break;
                        string bv = (string?)item["bvid"] ?? "";
                        if (bv.Length == 0) { skipped++; continue; }
                        if (!seen.Add(bv) || baseline || known?.Contains(bv) == true) continue;
                        if (cache.TryGetValue(bv, out var cached))
                        {
                            pending.AddRange(cached);
                            continue;
                        }
                        long cid = (long?)item["cid"] ?? 0;
                        long seconds = (long?)item["duration"] ?? 0;
                        string title = (string?)item["title"] ?? bv;
                        string cover = (string?)item["pic"] ?? "";
                        if (cid > 0 && seconds > 0 && (int?)item["videos"] == 1)
                        {
                            pending.Add(new Video { Id = bv, PartId = cid, RuntimeMs = seconds * 1000,
                                Title = title, Byline = source.Name, Cover = cover });
                            continue;
                        }
                        report($"核对第 {seen.Count} 条投稿的分 P · 已找到 {pending.Count} 个节目");
                        await Task.Delay(650,ct);
                        if (path != RadioPath) throw new OperationCanceledException();
                        var info = await AccountData("web-interface/view?bvid=" + Uri.EscapeDataString(bv),ct);
                        var parts = info["pages"] as JArray;
                        if (parts == null || parts.Count == 0) { skipped++; continue; }
                        int first = pending.Count;
                        for (int i = 0; i < parts.Count; i++)
                        {
                            var part = parts[i];
                            cid = (long?)part["cid"] ?? 0;
                            seconds = (long?)part["duration"] ?? 0;
                            if (cid <= 0 || seconds <= 0) { skipped++; continue; }
                            pending.Add(new Video { Id = bv, PartId = cid, RuntimeMs = seconds * 1000,
                                Title = parts.Count == 1 ? title : $"{title} · P{i+1} {part["part"]}",
                                Byline = source.Name, Cover = (string?)info["pic"] ?? cover });
                        }
                        if (pending.Count - first == parts.Count)
                        {
                            cache[bv] = pending.GetRange(first,parts.Count);
                            if (cache.Count % 10 == 0) SaveCache(path,source,cache);
                        }
                    }
                    if (seen.Count >= limit || items.Count < 30) break;
                    if (seen.Count == before) throw new InvalidDataException("来源重复返回同一页，请稍后重试");
                    await Task.Delay(600,ct);
                }
                }
                finally { if (!baseline && cache.Count > initialCount) SaveCache(path,source,cache); }
                ct.ThrowIfCancellationRequested();
                if (path != RadioPath) throw new InvalidOperationException("账号已切换，请重新导入");
                return (pending,seen,skipped);
        }

        private static string CachePath(string path,ReplaySource source) =>
            $"{path}.{source.Owner}-{source.Season}-{source.Id}.parts";

        private static Dictionary<string,List<Video>> LoadCache(string path,ReplaySource source)
        {
            try
            {
                var file = CachePath(path,source);
                if (File.Exists(file) && File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-1))
                    return JsonConvert.DeserializeObject<Dictionary<string,List<Video>>>(File.ReadAllText(file)) ?? new();
            }
            catch (Exception ex) { Serilog.Log.Debug(ex,"忽略损坏的回放缓存"); }
            return new();
        }

        private static void SaveCache(string path,ReplaySource source,Dictionary<string,List<Video>> cache)
        {
            try
            {
                var file = CachePath(path,source);
                File.WriteAllText(file + ".tmp",JsonConvert.SerializeObject(cache));
                if (File.Exists(file)) File.Replace(file + ".tmp",file,null);
                else File.Move(file + ".tmp",file);
            }
            catch (Exception ex) { Serilog.Log.Debug(ex,"无法写入回放缓存"); }
        }

        private static System.Windows.Threading.DispatcherTimer? updates;
        private static bool checking;
        private static int foregroundJobs;
        private static string syncError = "";

        internal static void StartReplayUpdates()
        {
            if (updates != null) return;
            updates = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            updates.Tick += async (_,__) =>
            {
                updates.Interval = TimeSpan.FromMinutes(15);
                if (checking || foregroundJobs != 0) return;
                try
                {
                    var data = ReadChannel();
                    if (data.Subscription == null || data.LastCheck > DateTime.UtcNow.AddHours(-6)) return;
                    await CheckSource(data.Subscription,CancellationToken.None,_ => {});
                }
                catch (Exception ex)
                {
                    syncError = "上次检查失败，将稍后重试";
                    Serilog.Log.Debug(ex,"回放更新失败");
                }
            };
            updates.Start();
        }

        private static async Task CheckSource(ReplaySource source,CancellationToken ct,Action<string> report)
        {
            if (checking) throw new InvalidOperationException("正在后台检查，请稍候");
            checking = true;
            try
            {
                var initial = ReadChannel();
                var result = await FetchReplays(source,int.MaxValue,initial.Seen,false,ct,report);
                var data = ReadChannel();
                var current = data.Subscription;
                if (current == null || current.Owner != source.Owner || current.Season != source.Season || current.Id != source.Id) return;
                if (result.Skipped > 0) throw new InvalidDataException("存在不完整的投稿，稍后重试");
                var ids = new HashSet<long>(data.Rows.Select(v => v.PartId));
                var added = result.Pending.Where(v => ids.Add(v.PartId)).ToList();
                if (data.Rows.Count == 0) data.Epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                data.Rows.AddRange(added);
                data.Seen.UnionWith(result.Seen);
                data.LastAdded = added.Count;
                data.LastCheck = DateTime.UtcNow;
                WriteChannel(data);
                syncError = "";
                if (RootPage.Current?.MainFrame.Content is VideoFeedPage page && page.category == "radio")
                {
                    page.UpdateSyncLabel();
                    if (added.Count > 0) page.ShowRadio();
                }
            }
            finally { checking = false; }
        }

        private void UpdateSyncLabel()
        {
            try
            {
                var data = ReadChannel();
                FollowReplay.Content = data.Subscription == null ? "自动追加新投稿" : "关闭自动追加";
                SyncReplay.Visibility = data.Subscription == null ? Visibility.Collapsed : Visibility.Visible;
                SyncState.Text = data.Subscription == null ? "开启后每 6 小时检查一次，仅追加新投稿" :
                    $"{data.Subscription.Owner} · {data.Subscription.Name} · {data.LastCheck.ToLocalTime():MM-dd HH:mm} 检查 · 新增 {data.LastAdded}  {syncError}";
            }
            catch (Exception ex) { SyncState.Text = ex.Message; }
        }

        private async void ToggleReplay(object sender,RoutedEventArgs e)
        {
            await RunReplayJob(async ct =>
            {
                var data = ReadChannel();
                if (data.Subscription != null)
                {
                    data.Subscription = null;
                    data.Seen.Clear();
                    WriteChannel(data);
                    SourceHint.Text = "已关闭，已有节目保留";
                }
                else
                {
                    if (SourceList.SelectedItem is not ReplaySource source || source.Owner != ReplayOwner())
                        throw new InvalidOperationException("请先查找并选择来源");
                    var result = await FetchReplays(source,int.MaxValue,null,true,ct,msg => SourceHint.Text = msg);
                    data = ReadChannel();
                    data.Subscription = source;
                    data.Seen = result.Seen;
                    data.LastCheck = DateTime.UtcNow;
                    data.LastAdded = 0;
                    WriteChannel(data);
                    syncError = "";
                    SourceHint.Text = $"已记录 {data.Seen.Count} 条已有投稿，历史节目可按需导入";
                }
                UpdateSyncLabel();
            });
        }

        private async void SyncNow(object sender,RoutedEventArgs e)
        {
            await RunReplayJob(async ct =>
            {
                var source = ReadChannel().Subscription;
                if (source != null) await CheckSource(source,ct,msg => SourceHint.Text = msg);
                UpdateSyncLabel();
                SourceHint.Text = "检查完成";
            });
        }

        private sealed class Channel
        {
            public ReplaySource? Subscription { get; set; }
            public HashSet<string> Seen { get; set; } = new();
            public DateTime LastCheck { get; set; }
            public int LastAdded { get; set; }
            public long Epoch { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            public List<Video> Rows { get; set; } = new();
        }

        private bool radioActive;
        private bool hasParts;
        private void UpdatePartOption() =>
            AutoPart.Visibility = hasParts && !radioActive && !songActive ? Visibility.Visible : Visibility.Collapsed;
        private static string RadioPath => Path.Combine(AppContext.BaseDirectory,
            $"channel-{UserSessionStore.Load()?.Uid ?? 0}.json");

        private static Channel ReadChannel()
        {
            var path = RadioPath;
            if (!File.Exists(path)) return new Channel();
            var data = JsonConvert.DeserializeObject<Channel>(File.ReadAllText(path));
            if (data?.Rows == null || data.Rows.Any(x => x.RuntimeMs <= 0 || x.PartId <= 0 || string.IsNullOrEmpty(x.Id)))
                throw new InvalidDataException("节目单格式错误");
            return data;
        }

        private static void WriteChannel(Channel data)
        {
            var path = RadioPath;
            File.WriteAllText(path + ".tmp", JsonConvert.SerializeObject(data));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        private void AddRadio(object sender, RoutedEventArgs e)
        {
            if (QueuePanel.DataContext is not Video current || contentId == 0) return;
            try
            {
                var channel = ReadChannel();
                if (!channel.Rows.Any(x => x.Id == current.Id && x.PartId == contentId))
                {
                    long length = player?.Length ?? 0;
                    if (length <= 0) length = current.RuntimeMs;
                    if (length <= 0) { RadioAdd.Content = "等待时长，点击重试"; return; }
                    if (channel.Rows.Count == 0) channel.Epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    channel.Rows.Add(new Video { Id = current.Id, PartId = contentId, Title = current.Title,
                        Byline = current.Byline, Cover = coverUrl, RuntimeMs = length });
                    WriteChannel(channel);
                }
                RadioAdd.Content = "已加入轮播";
                RadioAdd.IsEnabled = false;
            }
            catch (Exception ex) { RadioAdd.Content = "加入失败，重试"; RadioAdd.ToolTip = ex.Message; }
        }

        private static long CycleStart(Channel channel, long now)
        {
            long period = channel.Rows.Sum(x => x.RuntimeMs);
            long offset = (now - channel.Epoch) % period;
            return now - (offset < 0 ? offset + period : offset);
        }

        private void ShowRadio()
        {
            RadioTools.Visibility = Visibility.Visible;
            library.Clear();
            TuneButton.IsEnabled = false;
            try
            {
                var channel = ReadChannel();
                if (channel.Rows.Count == 0)
                {
                    LibraryState.Text = "打开视频，在简介里点击「＋ 轮播频道」添加节目";
                    return;
                }
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                long start = CycleStart(channel, now);
                foreach (var row in channel.Rows)
                {
                    long end = start + row.RuntimeMs;
                    var time = DateTimeOffset.FromUnixTimeMilliseconds(start).LocalDateTime;
                    string status = now >= start && now < end ? "正在轮播" : now < start ? "待播" : "已播";
                    row.Stats = $"{status}   {time:MM-dd HH:mm:ss}   ·   {FormatTime(row.RuntimeMs)}";
                    row.RadioActions = Visibility.Visible;
                    library.Add(row);
                    start = end;
                }
                LibraryState.Text = $"本机 · {library.Count} 个节目 · 一轮 {FormatTime(channel.Rows.Sum(x => x.RuntimeMs))}";
                TuneButton.IsEnabled = true;
            }
            catch (Exception ex) { LibraryState.Text = "节目单读取失败 · " + ex.Message; }
        }

        private void RefreshRadio(object sender, RoutedEventArgs e) => ShowRadio();

        private void EditRadio(object sender, RoutedEventArgs e)
        {
            if (category == "songs") { EditSong((Button)sender); return; }
            if (sender is not Button button || button.DataContext is not Video item) return;
            try
            {
                var channel = ReadChannel();
                var rows = channel.Rows;
                int index = rows.FindIndex(x => x.Id == item.Id && x.PartId == item.PartId);
                if (index < 0) { ShowRadio(); return; }
                if ((string)button.Tag == "remove") rows.RemoveAt(index);
                else
                {
                    int target = index + ((string)button.Tag == "up" ? -1 : 1);
                    if (target < 0 || target >= rows.Count) return;
                    (rows[index],rows[target]) = (rows[target],rows[index]);
                }
                WriteChannel(channel);
                ShowRadio();
            }
            catch (Exception ex) { LibraryState.Text = "未保存 · " + ex.Message; }
        }

        private void TuneRadio(object sender, RoutedEventArgs e)
        {
            try
            {
                var channel = ReadChannel();
                if (channel.Rows.Count == 0) { ShowRadio(); return; }
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                long offset = now - CycleStart(channel, now);
                foreach (var row in channel.Rows)
                {
                    if (offset < row.RuntimeMs) { PlayRadio(row, offset); return; }
                    offset -= row.RuntimeMs;
                }
            }
            catch (Exception ex) { LibraryState.Text = ex.Message; }
        }

        private void PlayRadio(Video item, long offset) =>
            _ = StartVideo(new Video { Id = item.Id, PartId = item.PartId, Title = item.Title, StartMs = offset }, true);

        private void SetRadioMode(bool active)
        {
            radioActive = active;
            RadioPlayback.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            UpdatePartOption();
            RadioAdd.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        }

        private void StopRadio(object sender, RoutedEventArgs e)
        {
            SetRadioMode(false);
            AutoPart.IsChecked = false;
            RadioAdd.Content = "已加入轮播";
            RadioAdd.IsEnabled = false;
        }

        private void SkipRadio(object sender, RoutedEventArgs e) => AdvanceRadio();

        private void AdvanceRadio()
        {
            try
            {
                if (QueuePanel.DataContext is Video current)
                {
                    var rows = ReadChannel().Rows;
                    int index = rows.FindIndex(x => x.Id == current.Id && x.PartId == current.PartId);
                    if (index >= 0) { PlayRadio(rows[(index + 1) % rows.Count], 0); return; }
                }
                ViewerHint.Text = "当前节目不在频道中";
            }
            catch (Exception ex) { ViewerHint.Text = ex.Message; }
            SetRadioMode(false);
        }
    }
}
