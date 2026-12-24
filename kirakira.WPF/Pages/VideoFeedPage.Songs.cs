using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using kirakira.WPF.Services;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private static string SongsPath => Path.Combine(AppContext.BaseDirectory,
            $"songs-{UserSessionStore.Load()?.Uid ?? 0}.json");
        private List<Video> songs = new();
        private List<Video> songQueue = new();
        private int songIndex;
        private bool songActive;
        private string loadedSongsPath = "";
        private CancellationTokenSource? songJob;

        private static List<Video> ReadSongs(string path)
        {
            if (!File.Exists(path)) return new();
            var list = JsonConvert.DeserializeObject<List<Video>>(File.ReadAllText(path));
            if (list == null || list.Any(x => x == null || x.PartId <= 0 || string.IsNullOrEmpty(x.Id)))
                throw new InvalidDataException("本地歌单损坏");
            return list;
        }

        private static void StoreSongs(string path,List<Video> list)
        {
            if (path != SongsPath) throw new InvalidOperationException("账号已切换，请重新打开歌单");
            File.WriteAllText(path+".tmp", JsonConvert.SerializeObject(list));
            if (File.Exists(path)) File.Replace(path+".tmp",path,null);
            else File.Move(path+".tmp",path);
        }

        private void OpenSongs()
        {
            SongTools.Visibility = Visibility.Visible;
            SongImport.IsEnabled = true;
            SongCancel.Visibility = Visibility.Collapsed;
            SongHint.Text = "粘贴 BV 号或视频长链接。点击封面播放，点击「标签」后可在上方编辑。";
            songs = new();
            try
            {
                loadedSongsPath = SongsPath;
                songs = ReadSongs(loadedSongsPath);
                ShowSongs();
            }
            catch (Exception ex) { LibraryState.Text = ex.Message; }
        }

        private void ShowSongs()
        {
            library.Clear();
            var words = SongQuery.Text.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries);
            foreach (var item in songs)
            {
                var text = item.Title+" "+item.Byline+" "+item.SongLabels;
                if (!words.All(w => text.IndexOf(w,StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                item.RadioActions = Visibility.Visible;
                item.Stats = FormatTime(item.RuntimeMs)+"   "+item.SongLabels;
                library.Add(item);
            }
            LibraryState.Text = $"本机 · {library.Count} / {songs.Count} 首";
            SongTags.Clear();
        }

        private void FilterSongs(object sender,TextChangedEventArgs e)
        {
            if (category == "songs") ShowSongs();
        }

        private void PickSong(object sender,SelectionChangedEventArgs e)
        {
            if (category == "songs") SongTags.Text = (LibraryRows.SelectedItem as Video)?.SongLabels ?? "";
        }

        private void SelectSong(object sender,RoutedEventArgs e)
        {
            LibraryRows.SelectedItem = ((Button)sender).DataContext;
            SongTags.Focus();
            SongTags.SelectAll();
        }

        private void TagSong(object sender,RoutedEventArgs e)
        {
            if (LibraryRows.SelectedItem is not Video row) { SongHint.Text = "请先选择歌曲"; return; }
            var old = row.SongLabels;
            try
            {
                row.SongLabels = SongTags.Text.Trim();
                StoreSongs(loadedSongsPath,songs);
                ShowSongs();
                LibraryRows.SelectedItem = row;
                SongHint.Text = "标签已保存";
            }
            catch (Exception ex) { row.SongLabels = old; SongHint.Text = ex.Message; }
        }

        private void EditSong(Button button)
        {
            if (button.DataContext is not Video row) return;
            var list = songs.ToList();
            int i = list.IndexOf(row);
            if (i < 0) return;
            if ((string)button.Tag == "remove") list.RemoveAt(i);
            else
            {
                int target = library.IndexOf(row) + ((string)button.Tag == "up" ? -1 : 1);
                if (target < 0 || target >= library.Count) return;
                int j = list.IndexOf(library[target]);
                (list[i],list[j]) = (list[j],list[i]);
            }
            try
            {
                StoreSongs(loadedSongsPath,list);
                songs = list;
                ShowSongs();
                LibraryRows.SelectedItem = row;
            }
            catch (Exception ex) { SongHint.Text = ex.Message; }
        }

        private int AppendSongs(string path,List<Video> items)
        {
            var list = ReadSongs(path);
            var keys = new HashSet<long>(list.Select(x => x.PartId));
            int before = list.Count;
            list.AddRange(items.Where(v => keys.Add(v.PartId)));
            if (list.Count > before) StoreSongs(path,list);
            if (category == "songs" && path == loadedSongsPath) { songs = list; ShowSongs(); }
            return list.Count - before;
        }

        private void AddSong(object sender,RoutedEventArgs e)
        {
            if (QueuePanel.DataContext is not Video v || contentId == 0) return;
            try
            {
                var count = AppendSongs(SongsPath,new List<Video> { new Video {
                    Id = v.Id, PartId = contentId, Title = v.Title, Byline = v.Byline, Cover = coverUrl,
                    RuntimeMs = player != null && player.Length > 0 ? player.Length : v.RuntimeMs } });
                SongAdd.Content = count == 0 ? "已在歌单" : "已加入歌单";
                SongAdd.IsEnabled = false;
            }
            catch (Exception ex) { ViewerHint.Text = ex.Message; }
        }

        private void CancelSongs(object sender,RoutedEventArgs e) => songJob?.Cancel();

        private async void ImportSongs(object sender,RoutedEventArgs e)
        {
            var match = Regex.Match(SongLink.Text,@"(?<![A-Za-z0-9])BV[A-Za-z0-9]{10}(?![A-Za-z0-9])");
            if (!match.Success) { SongHint.Text = "请填写 BV 号或含 BV 号的视频链接"; return; }
            int scope = SongScope.SelectedIndex;
            var part = Regex.Match(SongLink.Text,@"[?&]p=(\d+)");
            int n = 1;
            if (scope == 0 && part.Success && (!int.TryParse(part.Groups[1].Value,out n) || n < 1))
            { SongHint.Text = "分 P 编号错误"; return; }
            using var job = new CancellationTokenSource();
            songJob = job;
            var ct = job.Token;
            var path = loadedSongsPath;
            SongImport.IsEnabled = false;
            SongCancel.Visibility = Visibility.Visible;
            try
            {
                SongHint.Text = "正在读取视频…";
                var first = await AccountData("web-interface/view?bvid="+match.Value,ct);
                var ids = new List<string> { match.Value };
                if (scope == 2)
                {
                    ids = first.SelectTokens("ugc_season.sections[*].episodes[*].bvid")
                        .Select(x => x.ToString()).Where(x => Regex.IsMatch(x,@"^BV[A-Za-z0-9]{10}$")).Distinct().ToList();
                    if (ids.Count == 0) throw new InvalidOperationException("没有找到合集，可改选全部分 P");
                }
                var batch = new List<Video>();
                foreach (var id in ids)
                {
                    SongHint.Text = $"核对投稿 {ids.IndexOf(id)+1} / {ids.Count} · 已找到 {batch.Count} 首";
                    if (id != match.Value) await Task.Delay(650,ct);
                    if (path != SongsPath) throw new InvalidOperationException("账号已切换");
                    var info = id == match.Value ? first : await AccountData("web-interface/view?bvid="+id,ct);
                    var pages = info["pages"] as JArray;
                    if (pages == null || pages.Count == 0 || (scope == 0 && n > pages.Count))
                        throw new InvalidDataException("未找到指定分 P，歌单未改动");
                    for (int i=0; i<pages.Count; i++)
                    {
                        if (scope == 0 && i+1 != n) continue;
                        var page = pages[i];
                        long cid = (long?)page["cid"] ?? 0;
                        if (cid <= 0) throw new InvalidDataException("分 P 数据不完整");
                        batch.Add(new Video { Id = id, PartId = cid, Cover = (string?)info["pic"] ?? "",
                            Title = ((string?)info["title"] ?? id) + (pages.Count > 1 ? $" · P{i+1} {page["part"]}" : ""),
                            Byline = (string?)info.SelectToken("owner.name") ?? "", RuntimeMs = 1000L*((long?)page["duration"] ?? 0) });
                    }
                }
                ct.ThrowIfCancellationRequested();
                int added = AppendSongs(path,batch);
                SongHint.Text = $"新增 {added} 首 · 跳过重复 {batch.Count-added} 首";
            }
            catch (Exception ex) { if (songJob == job) SongHint.Text = ct.IsCancellationRequested ? "已取消导入" : ex.Message; }
            finally
            {
                if (songJob == job)
                {
                    songJob = null;
                    SongImport.IsEnabled = true;
                    SongCancel.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void PlaySongs(object sender,RoutedEventArgs e)
        {
            if (library.Count > 0) BeginSongs(library[0]);
            else SongHint.Text = "当前没有可播放的歌曲";
        }

        private void BeginSongs(Video row)
        {
            songQueue = library.ToList();
            songIndex = songQueue.IndexOf(row);
            if (songIndex >= 0) PlaySongIndex();
        }

        private void PlaySongIndex()
        {
            var row = songQueue[songIndex];
            _ = StartVideo(new Video { Id=row.Id, PartId=row.PartId, Title=row.Title },song:true);
        }

        private void ChangeSong(object sender,RoutedEventArgs e) =>
            AdvanceSong((string)((Button)sender).Tag == "1" ? 1 : -1,false);

        private void EndSongs(object sender,RoutedEventArgs e)
        {
            songActive = false;
            SongPlayback.Visibility = Visibility.Collapsed;
            SongAdd.Visibility = Visibility.Visible;
            SongAdd.Content = "已在歌单";
            AutoPart.IsChecked = false;
            UpdatePartOption();
        }

        private void AdvanceSong(int delta,bool ended)
        {
            int next = songIndex + delta;
            if ((next < 0 || next >= songQueue.Count) && LoopSongs.IsChecked != true)
            {
                if (ended) EndSongs(this,null!);
                ViewerHint.Text = next < 0 ? "已经是第一首" : "已到歌单末尾";
                return;
            }
            songIndex = (next + songQueue.Count) % songQueue.Count;
            PlaySongIndex();
        }
    }
}
