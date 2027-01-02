using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using kirakira.WPF.Services;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using System.Globalization;
using LibVLCSharp.Shared;
using Newtonsoft.Json.Linq;

#nullable enable
namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        internal static readonly Lazy<LibVLC> engine = new(() =>
        {
            LibVLCSharp.Shared.Core.Initialize();
            return new LibVLC("--no-video-title-show");
        });
        // The preview engine stays lightweight. Keep separate engines for the
        // four playback configurations so changes take effect on the next open.
        private static readonly Dictionary<(bool picture, bool hardware),LibVLC> playbackEngines = new();
        private static LibVLC PlaybackEngine()
        {
            var settings = PlaybackEffects.Current;
            var key = (settings.Picture, settings.Hardware);
            if (!playbackEngines.TryGetValue(key, out var vlc))
            {
                LibVLCSharp.Shared.Core.Initialize();
                playbackEngines[key] = vlc = settings.CreateEngine("--no-video-title-show");
            }
            return vlc;
        }

        private static readonly HttpClient vod = new(new HttpClientHandler {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(18) };
        private LibVLCSharp.Shared.MediaPlayer? player;
        private CancellationTokenSource? viewing;
        private readonly DispatcherTimer ticker = new() { Interval = TimeSpan.FromMilliseconds(180) };
        private long aid;
        private int replyPage;
        private string sessionCookie = "";
        private readonly List<(long Time, string Body, int Color, int Mode)> bullets = new();
        private readonly PlaybackPreferences preferences = PlaybackPreferences.Load(false);
        private bool ratePending;
        private readonly Dictionary<int,double> laneReady = new();

        private long lastTime;
        private int nextBullet, lane;

        private static async Task<string> ReadVod(string address, string cookie, CancellationToken ct)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, address);
            req.Headers.Referrer = new Uri("https://www.bilibili.com/");
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/130.0.0.0 Safari/537.36");
            if (cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var response = await vod.SendAsync(req, ct);
            response.EnsureSuccessStatusCode();
            if(address.Contains("/dm/list.so") || address.Contains("comment.bilibili.com/"))
            {
                var bytes=await response.Content.ReadAsByteArrayAsync();
                var raw=System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\ufeff',' ','\r','\n','\t');
                if(raw.StartsWith("<",StringComparison.Ordinal))return raw;
                if(bytes.Length>2 && bytes[0]==0x1f && bytes[1]==0x8b){
                    using var gzip=new System.IO.Compression.GZipStream(new System.IO.MemoryStream(bytes),System.IO.Compression.CompressionMode.Decompress);
                    using var text=new System.IO.StreamReader(gzip);
                    return await text.ReadToEndAsync();
                }
                using var input=new System.IO.MemoryStream(bytes);
                if(bytes.Length>6 && bytes[0]==0x78 && ((bytes[0]*256+bytes[1])%31)==0)input.Position=2;
                using var deflate=new System.IO.Compression.DeflateStream(input,System.IO.Compression.CompressionMode.Decompress);
                using var reader=new System.IO.StreamReader(deflate);
                return await reader.ReadToEndAsync();
            }
            return await response.Content.ReadAsStringAsync();
        }

        private async Task<JObject> Api(string path, CancellationToken ct)
        {
            var result = JObject.Parse(await ReadVod("https://api.bilibili.com/x/" + path, sessionCookie, ct));
            ct.ThrowIfCancellationRequested();
            if ((int?)result["code"] != 0 || result["data"] is not JObject data)
                throw new InvalidOperationException((string?)result["message"] ?? "接口暂无数据");
            return data;
        }

        private async void Play_Click(object sender, RoutedEventArgs e)
        {
            if (((Button)sender).DataContext is Video video) await StartVideo(new Video { Id = video.Id, Title = video.Title, Byline = video.Byline, Stats = video.Stats });
        }

        internal void PlayId(string id) => _ = StartVideo(new Video { Id = id, Title = id });

        private async Task StartVideo(Video video, bool radio = false, bool song = false)
        {
            HideCreator();
            StopVideo();
            hasParts = false;
            songActive = song;
            SongPlayback.Visibility = song ? Visibility.Visible : Visibility.Collapsed;
            SongAdd.Visibility = song ? Visibility.Collapsed : Visibility.Visible;
            SongAdd.IsEnabled = false;
            SongAdd.Content = "＋ 歌单";
            SetRadioMode(radio);
            RadioAdd.IsEnabled = false;
            Volume.Value = Math.Round(preferences.Volume/10,MidpointRounding.AwayFromZero)*10;
            DanEnabled.IsChecked = preferences.Enabled;
            Speed.Content = preferences.Rate == 1 ? "倍速" : preferences.Rate + "×";
            viewing = new CancellationTokenSource();
            kirakira.WPF.Services.BiliUploadService.VideoViewing=true;
            var ct = viewing.Token;
            RootPage.Current?.VideoOpened(true);
            Surface.Visibility = Visibility.Visible;
            Viewer.Visibility = Visibility.Visible;
            if (CinemaHeading.Visibility != Visibility.Collapsed)
            {
                QueueCard.Visibility = Visibility.Visible;
                Cinema.Margin = new Thickness(18,16,0,16);
            }
            SetHeading(video.Title == video.Id ? "" : video.Title);
            Intro.ScrollToTop();
            QueuePanel.DataContext = video;
            UpdateDraft(this,null!);
            RevealControls();
            SwitchPanel(IntroTab, null!);
            CoCreators.Visibility = Visibility.Collapsed;
            ViewerHint.Text = "正在加载视频…";
            MoreReplies.Content = "正在加载评论…";
            SortReplies.IsEnabled = MoreReplies.IsEnabled = false;
            try
            {
                var cookie = await DynamicsPage.GetFeedCookieAsync();
                ct.ThrowIfCancellationRequested();
                sessionCookie = cookie;
                var info = await Api("web-interface/view?bvid=" + video.Id, ct);
                ct.ThrowIfCancellationRequested();
                if (info["staff"] is Newtonsoft.Json.Linq.JArray staff && staff.Count > 0)
                {
                    CoCreators.Text = "联合投稿  ·  " + string.Join("   ", staff.Select(person =>
                        ((string?)person["title"] ?? "主创") + " " + (string?)person["name"]));
                    CoCreators.Visibility = Visibility.Visible;
                }
                aid = (long)info["aid"]!;
                QueuePanel.DataContext = null;
                video.Title = (string?)info["title"] ?? video.Title;
                video.Byline = (string?)info.SelectToken("owner.name") ?? video.Byline;
                if (!radio && !song && video.StartMs == 0)
                {
                    var saved = ReadProgress().FirstOrDefault(v=>v!=null && v.Id==video.Id && (video.PartId==0 || video.PartId==v.PartId));
                    if (saved!=null && saved.StartMs>0 && (info["pages"] as JArray)?.Any(p=>(long?)p["cid"]==saved.PartId)==true)
                    {
                        video.PartId=saved.PartId;
                        video.StartMs=saved.StartMs;
                    }
                }
                var cid = SelectPart(video, info);
                nextBookmark = DateTime.UtcNow.AddSeconds(25);
                lastGoodTime=0;recoveries=0;resume = video.StartMs;
                video.StartMs = 0;
                video.PartId = cid;
                contentId = cid;
                authorId = (long?)info.SelectToken("owner.mid") ?? 0;
                coverUrl = (string?)info["pic"] ?? "";
                Backdrop.Source = Picture(coverUrl);
                var dimension = (info["pages"] as JArray)?.FirstOrDefault(p => (long?)p["cid"] == cid)?["dimension"] ?? info["dimension"];
                double width = (double?)dimension?["width"] ?? 0, height = (double?)dimension?["height"] ?? 0;
                stageRatio = width > 0 && height > 0 ? ((int?)dimension?["rotate"] == 1 ? height / width : width / height) : 0;
                FitSurface();
                RadioAdd.IsEnabled = !radio;
                SongAdd.IsEnabled = !song;
                SetHeading((string?)info["title"] ?? video.Title, info);
                video.Stats = VideoMeta.Text;
                QueuePanel.DataContext = video;
                Face.ImageSource = Picture((string?)info.SelectToken("owner.face"));
                var description = ((string?)info["desc"] ?? "").Trim();
                Description.Inlines.Clear();
                EmojiText.Append(Description, description);
                Description.Visibility = description.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                VideoInfo.Visibility = Description.Visibility;
                _ = LoadVideoTags(video.Id, ct);
                CountLabel.Text = (string?)info.SelectToken("stat.reply");
                likeCount = (long?)info.SelectToken("stat.like") ?? 0;
                Likes.Text = Compact(likeCount);
                Stars.Text = Compact(info.SelectToken("stat.favorite"));
                Shares.Text = Compact(info.SelectToken("stat.share"));
                LikeGlyph.Active=StarGlyph.Active=false;
                _ = LoadVotes(ct);
                _ = LoadExtras(ct);
                _ = LoadSide(video.Id, ct);
                _ = ReadWatchingAsync(aid, contentId, ct);
                replyPage = 1;
                _ = LoadReplies(ct);
                _ = LoadBullets(cid, ct);
                await OpenStream(cid, ct);
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = "无法播放 · " + ex.Message; }
        }

        private JObject? streams;
        private bool switching, usingLegacy;
        internal static int VideoQuality(string? setting) => setting?.Split(',')[0] switch
        {
            "250"=>64, "400"=>80, "10000"=>116, "15000"=>120, "20000"=>120, "30000"=>126, _=>126
        };
        private DateTime nextBookmark;
        private int PreferredVideoQuality()=>preferences.Quality>0 && preferences.Quality<=127 ? preferences.Quality : VideoQuality((DataContext as kirakira.Core.IRecorder)?.Config.Global.RecordingQuality);

        private async Task RecoverStream(long cid,CancellationToken token)
        {
            try{await OpenStream(cid,token);}
            catch(OperationCanceledException){}
            catch(Exception ex){if(!token.IsCancellationRequested)ViewerHint.Text="恢复失败 · "+ex.Message;}
        }

        private async Task OpenStream(long cid, CancellationToken ct)
        {
            try
            {
                usingLegacy=false;
                streams = await Api($"player/playurl?avid={aid}&cid={cid}&qn={PreferredVideoQuality()}&fnval=4048&fourk=1", ct);
                var tracks = Tracks().GroupBy(t => (int)t["id"]!).OrderByDescending(g => g.Key).Select(g => g.First()).ToList();
                if (tracks.Count > 0 && streams.SelectToken("dash.audio[0]") != null)
                {
                    switching = true;
                    Quality.Items.Clear();
                    foreach (var track in tracks)
                        Quality.Items.Add(new ComboBoxItem { Content = $"{track["height"]}P", Tag = track });
                    var selected = tracks.FindIndex(t => (int?)t["id"] <= PreferredVideoQuality());
                    Quality.SelectedIndex = selected<0 ? tracks.Count-1 : selected;
                    Quality.Visibility = Visibility.Visible;
                    switching = false;
                    for (int i=Quality.SelectedIndex;i<tracks.Count;i++)
                    {
                        try {
                            PlayTrack(tracks[i]);
                            switching = true;
                            Quality.SelectedIndex = i;
                            switching = false;
                            return;
                        }
                        catch(Exception) when(i+1<tracks.Count) { ct.ThrowIfCancellationRequested(); }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { ct.ThrowIfCancellationRequested(); }
            await OpenLegacy(cid, ct);
        }

        private IEnumerable<JToken> Tracks() => (streams?.SelectToken("dash.video") as JArray ?? new JArray())
            .Where(t => (int?)t["codecid"] == 7 || (int?)t["codecid"] == 12 || (int?)t["codecid"] == 13)
            .OrderBy(t => (int?)t["codecid"]).ThenByDescending(t => (long?)t["bandwidth"]);

        private static Uri StreamUri(JToken t)
        {
            var uri = new Uri((string)(t["baseUrl"] ?? t["base_url"])!);
            if (uri.Scheme != "https" && uri.Scheme != "http") throw new InvalidOperationException("视频地址不可用");
            return uri;
        }

        private bool? lastPauseState;
        private long lastGoodTime;
        private int recoveries;
        private long resume;
        private void PlayTrack(JToken track)
        {
            var audio = ((JArray)streams!.SelectToken("dash.audio")!).OrderByDescending(a => (long?)a["bandwidth"]).First();
            using var media = new Media(PlaybackEngine(), StreamUri(track));
            media.AddSlave(MediaSlaveType.Audio, 4, StreamUri(audio));
            BeginMedia(media);
        }

        private void ChangeQuality(object sender, SelectionChangedEventArgs e)
        {
            if (switching || Quality.SelectedItem is not ComboBoxItem item || item.Tag is not JToken track) return;
            try { resume = Math.Max(0, player?.Time ?? 0); PlayTrack(track); preferences.Quality = (int?)track["id"] ?? 0; preferences.Save(false); }
            catch { ViewerHint.Text = "画质切换失败，请重试"; }
        }

        private async Task OpenLegacy(long cid, CancellationToken ct)
        {
            try
            {
                usingLegacy=true;
                var stream = await Api($"player/playurl?avid={aid}&cid={cid}&qn={Math.Min(80,PreferredVideoQuality())}&fnval=1&platform=html5", ct);
                if (stream["durl"] is not JArray parts || parts.Count != 1 ||
                    !Uri.TryCreate((string?)parts[0]["url"], UriKind.Absolute, out var url) ||
                    (url.Scheme != "https" && url.Scheme != "http"))
                    throw new InvalidOperationException("暂无可用的单文件视频流");
                using var media = new Media(PlaybackEngine(), url);
                Quality.Items.Clear();
                Quality.Items.Add("自动"); Quality.SelectedIndex = 0;
                Quality.Visibility=Visibility.Visible;
                BeginMedia(media);
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = "无法播放 · " + ex.Message; }
        }

        private void BeginMedia(Media media)
        {
                if (!IsLoaded || viewing == null || viewing.IsCancellationRequested) return;
                ReleasePlayer();
                media.AddOption(":network-caching=2400");
                media.AddOption(":http-reconnect");
                media.AddOption(":http-referrer=https://www.bilibili.com/");
                media.AddOption(":http-user-agent=Mozilla/5.0");
                player = new LibVLCSharp.Shared.MediaPlayer(PlaybackEngine());
                PlaybackEffects.Current.Configure(player);
                player.EnableMouseInput=false;
                player.EnableKeyInput=false;
                // Only cache the host. A LibVLC overlay window is closed on unload
                // and cannot be shown again when the same feed page is revisited.
                try
                {
                    var view = new LibVLCSharp.WPF.VideoView();
                    Surface.Child = view;
                    view.MediaPlayer = player;
                    if (!player.Play(media)) throw new InvalidOperationException("播放器启动失败");
                }
                catch
                {
                    ReleasePlayer();
                    throw;
                }
                player.Volume = (int)Volume.Value;
                ratePending = preferences.Rate != 1;
                ticker.Tick += VideoTick;
                ticker.Start();
                ViewerHint.Text = "";
                CompositionTarget.Rendering += RenderFrame;
            keyHost=Window.GetWindow(this);
            if(keyHost!=null){
                keyHost.LocationChanged+=PositionOverlay;
                if(keyHost is NewMainWindow shell) shell.MoveSizeChanged+=PositionOverlay;
                keyHost.StateChanged+=PositionOverlay;
                keyHost.Activated+=PositionOverlay;
                keyHost.Deactivated+=HideOverlay;
                Surface.SizeChanged+=PositionOverlay;
                Surface.IsVisibleChanged+=SurfaceVisible;
                PositionOverlay(null,EventArgs.Empty);
                keyHost.PreviewKeyDown+=PlayerKeyDown;
                keyHost.PreviewKeyUp+=PlayerKeyUp;
                keyHost.Deactivated+=CancelScan;
            }
        }

        private async void ReplyClick(object sender, RoutedEventArgs e)
        {
            if (viewing != null) await LoadReplies(viewing.Token);
        }

        private async Task LoadReplies(CancellationToken ct)
        {
            SortReplies.IsEnabled = MoreReplies.IsEnabled = false;
            MoreReplies.Content = "正在加载…";
            try
            {
                var data = await Api($"v2/reply?type=1&oid={aid}&sort={sort}&pn={replyPage}&ps=20", ct);
                var rows = data["replies"] as JArray ?? new JArray();
                foreach (var row in rows)
                    Replies.Items.Add(MakeComment(row));
                MoreReplies.IsEnabled = rows.Count > 0 && replyPage * 20 < ((int?)data.SelectToken("page.count") ?? int.MaxValue);
                replyPage++;
                MoreReplies.Content = MoreReplies.IsEnabled ? "加载更多评论" : Replies.Items.Count == 0 ? "暂无评论" : "已加载全部评论";
            }
            catch { if (!ct.IsCancellationRequested) { MoreReplies.IsEnabled = true; MoreReplies.Content = "评论加载失败，点击重试"; } }
            finally { if (!ct.IsCancellationRequested) SortReplies.IsEnabled = true; }
        }

        private sealed class Comment : System.ComponentModel.INotifyPropertyChanged
        {
            public long Id { get; }
            public long Root { get; }
            public ImageSource? Avatar { get; }
            public string Date { get; }
            public string Author { get; }
            public string Body { get; }
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public int Vote { get; set; }
            public int Likes;
            public bool Voting;
            public bool Detail;
            public Comment AsDetail()
            {
                var copy = (Comment)MemberwiseClone();
                copy.Detail = true;
                copy.PropertyChanged = null;
                return copy;
            }
            public long Member;
            public Visibility IsUploader { get; set; } = Visibility.Collapsed;
            public Visibility IsThreadRoot => Detail && Root == Id ? Visibility.Visible : Visibility.Collapsed;
            public string ThreadHeading => $"相关回复  共{Count}条";
            public string Meta => Likes.ToString();
            public void VoteChanged() => PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(""));
            public int Count { get; }
            public string ExpandText => $"共{Count}条回复";
            public string Level { get; }
            public List<ImageSource> Pictures { get; } = new();
            public List<Comment> Preview { get; } = new();
            public JObject? Emotes { get; }
            public Visibility Expandable => !Detail && Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            public Comment(JToken row, long root = 0)
            {
                Id = (long)row["rpid"]!;
                Root = root == 0 ? Id : root;
                Author = (string?)row.SelectToken("member.uname") ?? "用户";
                Body = (string?)row.SelectToken("content.message") ?? "";
                Count = (int?)row["rcount"] ?? 0;
                Level = row.SelectToken("member.level_info.current_level") is JToken lv ? "LV" + lv : "";
                if (root == 0 && row["replies"] is JArray children)
                    foreach (var child in children.Take(2)) Preview.Add(new Comment(child, Id));
                if (row.SelectToken("content.pictures") is JArray images)
                    foreach (var picture in images)
                        if (Picture((string?)picture["img_src"]) is ImageSource image) Pictures.Add(image);
                Emotes = row.SelectToken("content.emote") as JObject;
                Avatar = Picture((string?)row.SelectToken("member.avatar"));
                Date = DateTimeOffset.FromUnixTimeSeconds((long?)row["ctime"] ?? 0).LocalDateTime.ToString("MM-dd HH:mm");
                Likes = (int?)row["like"] ?? 0;
                Vote = (int?)row["action"] ?? 0;
                Member = (long?)row["mid"] ?? 0;
            }
        }
        private void RenderReply(object sender,RoutedEventArgs e)
        {
            if (sender is not TextBlock label || label.DataContext is not Comment c) return;
            label.Inlines.Clear();
            if (!c.Detail && c.Root != c.Id)
            {
                var author = new System.Windows.Documents.Run(c.Author + "：");
                author.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "MacTextSecondaryBrush");
                label.Inlines.Add(author);
            }
            foreach (var part in System.Text.RegularExpressions.Regex.Split(c.Body, @"(\[[^\]\r\n]{1,64}\])"))
            {
                var emote = c.Emotes?[part] as JObject;
                if (emote != null && Picture((string?)emote["url"]) is ImageSource pic)
                {
                    var size = (int?)emote.SelectToken("meta.size") == 2 ? 48 : 22;
                    label.Inlines.Add(new System.Windows.Documents.InlineUIContainer(new Image { Source = pic, Width = size, Height = size, ToolTip = part }));
                }
                else kirakira.WPF.Services.EmojiText.Append(label,part);
            }
        }

        private TextBlock ReplyLine(Comment comment)
        {
            var line = new TextBlock { DataContext = comment, TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0,4,0,4) };
            line.SetResourceReference(TextBlock.ForegroundProperty, "MacTextPrimaryBrush");
            RenderReply(line, null!);
            return line;
        }

        private void RenderPreview(object sender, RoutedEventArgs e)
        {
            if (sender is not StackPanel panel || panel.DataContext is not Comment c) return;
            panel.Children.Clear();
            foreach (var child in c.Preview) panel.Children.Add(ReplyLine(child));
        }

        private void ChooseEmoji(object sender, RoutedEventArgs e)
        {
            CloseFlyout();
            DynamicsPage.OpenEmotes((Button)sender,Draft);
        }

        private void UpdateDraft(object sender, RoutedEventArgs e)
        {
            if (Post == null) return;
            Post.Opacity = string.IsNullOrWhiteSpace(Draft.Text) ? .45 : 1;
            CancelDraft.Visibility = target != null || Draft.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private int sort = 2;
        private Comment? target;
        private async void ChangeSort(object sender, RoutedEventArgs e)
        {
            if (viewing == null || !SortReplies.IsEnabled) return;
            sort = sender == SortReplies ? 2 : 0;
            SortReplies.SetResourceReference(Control.ForegroundProperty, sort == 2 ? "MacTextPrimaryBrush" : "MacTextSecondaryBrush"); Latest.SetResourceReference(Control.ForegroundProperty, sort == 0 ? "MacTextPrimaryBrush" : "MacTextSecondaryBrush");
            Replies.Items.Clear();
            replyPage = 1;
            await LoadReplies(viewing.Token);
        }

        private void Compose(object sender, RoutedEventArgs e)
        {
            if (!Post.IsEnabled) return;
            target = ((Button)sender).DataContext as Comment;
            Editor.Visibility = Visibility.Visible;
            TargetLabel.Text = target == null ? "发表评论" : "回复 @" + target.Author;
            UpdateDraft(sender,e);
            Draft.Focus();
        }

        private void CancelReply(object sender, RoutedEventArgs e)
        {
            if (!Post.IsEnabled) return;
            TargetLabel.Text = "";
            Draft.Clear();
            target = null;
            UpdateDraft(this, null!);
        }

        private async void SubmitReply(object sender, RoutedEventArgs e)
        {
            if (viewing == null || !Post.IsEnabled || string.IsNullOrWhiteSpace(Draft.Text)) return;
            var ct = viewing.Token;
            var (sess, csrf) = DanmakuSender.ReadCredentials();
            if (sess.Length == 0 || csrf.Length == 0) { TargetLabel.Text = "请先登录后再发布"; return; }
            Post.IsEnabled = Draft.IsEnabled = false;
            try
            {
                var form = new Dictionary<string,string> {
                    ["type"]="1", ["oid"]=aid.ToString(), ["message"]=Draft.Text.Trim(), ["csrf"]=csrf,
                    ["root"]=(target?.Root ?? threadRoot?.Id ?? 0).ToString(), ["parent"]=(target?.Id ?? threadRoot?.Id ?? 0).ToString()
                };
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.bilibili.com/x/v2/reply/add");
                request.Headers.Referrer = new Uri("https://www.bilibili.com/video/" + ((Video)QueuePanel.DataContext).Id);
                request.Headers.TryAddWithoutValidation("Cookie", $"SESSDATA={sess}; bili_jct={csrf}");
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
                request.Content = new FormUrlEncodedContent(form);
                using var response = await vod.SendAsync(request, ct);
                var json = JObject.Parse(await response.Content.ReadAsStringAsync());
                ct.ThrowIfCancellationRequested();
                if ((int?)json["code"] != 0) { TargetLabel.Text = (string?)json["message"] ?? "发布失败"; return; }
                Draft.Clear();
                TargetLabel.Text = "";
                ViewerHint.Text = "已提交，实际显示以平台审核为准";
                target = null;
            UpdateDraft(this, null!);
            }
            catch { if (!ct.IsCancellationRequested) TargetLabel.Text = "提交结果未知，请先检查评论"; }
            finally { if (!ct.IsCancellationRequested) Post.IsEnabled = Draft.IsEnabled = true; }
        }

        private async Task LoadBullets(long cid, CancellationToken ct)
        {
            try
            {
                string xml;
                try {
                    xml=await ReadVod($"https://api.bilibili.com/x/v1/dm/list.so?oid={cid}",sessionCookie,ct);
                    if(xml.IndexOf("<d ",StringComparison.Ordinal)<0) throw new FormatException();
                }
                catch(Exception) when(!ct.IsCancellationRequested) {
                    xml=await ReadVod($"https://comment.bilibili.com/{cid}.xml", "", ct);
                }
                var rows = await Task.Run(() => XDocument.Parse(System.Text.RegularExpressions.Regex.Replace(xml,@"[\x00-\x08\x0B\x0C\x0E-\x1F]","")).Descendants("d")
                    .Select(d => new { Fields = ((string?)d.Attribute("p") ?? "").Split(','), Text = d.Value })
                    .Where(d => d.Fields.Length >= 4 && d.Text.Length <= 150 &&
                        double.TryParse(d.Fields[0],NumberStyles.Float,CultureInfo.InvariantCulture,out _) &&
                        int.TryParse(d.Fields[3],out _) && int.TryParse(d.Fields[1],out _))
                    .Select(d => ((long)(double.Parse(d.Fields[0], CultureInfo.InvariantCulture) * 1000), d.Text, int.Parse(d.Fields[3]), int.Parse(d.Fields[1])))
                    .OrderBy(d => d.Item1).ToArray(), ct);
                ct.ThrowIfCancellationRequested();
                bullets.AddRange(rows);
                DanEnabled.ToolTip = rows.Length + " 条弹幕";
                lastTime = -10000;
            }
            catch { if (!ct.IsCancellationRequested) DanEnabled.ToolTip = "弹幕加载失败"; }
        }

        private void VideoTick(object sender, EventArgs e)
        {
            var mp = player;
            if (mp == null) return;
            if(mp.IsPlaying && mp.Time>0)lastGoodTime=mp.Time;
            bool cutShort=mp.State==VLCState.Ended && !songActive && !radioActive && lastGoodTime>0 &&
                Math.Max(Progress.Maximum,mp.Length)>lastGoodTime+3500;
            if(cutShort && recoveries++<2 && viewing!=null && !viewing.IsCancellationRequested){
                ticker.Stop();resume=Math.Max(1,lastGoodTime-500);
                ViewerHint.Text="正在恢复播放…";
                _=RecoverStream(contentId,viewing.Token);return;
            }
            if(cutShort){ticker.Stop();ViewerHint.Text="视频提前断开，请重新打开";return;}
            if (mp.State == VLCState.Error)
            {
                ticker.Stop();
                if(viewing==null || viewing.IsCancellationRequested)return;
                while(Quality.SelectedIndex>=0 && Quality.SelectedIndex+1<Quality.Items.Count)
                {
                    switching=true;
                    Quality.SelectedIndex++;
                    switching=false;
                    if(Quality.SelectedItem is not ComboBoxItem entry || entry.Tag is not JToken lower)continue;
                    resume=(long)Progress.Value;
                    try { PlayTrack(lower); return; } catch(Exception) { }
                }
                if(!usingLegacy){ _=OpenLegacy(contentId,viewing.Token); return; }
                ViewerHint.Text="视频加载失败，请重试";
                return;
            }
            if (ratePending && mp.IsPlaying) { mp.SetRate(preferences.Rate); ratePending = false; }
            var now = Math.Max(0, mp.Time);
            if (VolumeGlyph.Active != (Volume.Value == 0))
            {
                VolumeGlyph.Active = Volume.Value == 0;
                SoundMark.Data = System.Windows.Media.Geometry.Parse(VolumeGlyph.Active
                    ? "M15,8 L22,15 M22,8 L15,15" : "M15,8 Q18,11.5 15,15 M18,4 Q25,11.5 18,19");
            }
            SoundToggle.ToolTip = $"音量 {Volume.Value:0}% · 点击选择，滚轮调节";
            CheckVideoPointer();
            if ((DateTime.UtcNow - lastPointer).TotalSeconds >= 2) HideTransport();
            if (mp.State == VLCState.Ended && songActive) { AdvanceSong(1,true); return; }
            if (mp.State == VLCState.Ended && radioActive) { AdvanceRadio(); return; }
            if (mp.State == VLCState.Ended && AutoPart.IsChecked == true && nextPart != null)
            {
                PlaySelection(nextPart);
                return;
            }
            if (mp.IsPlaying && mp.AudioTrackCount < 1 && now > 3000) ViewerHint.Text = "音轨未加载，请重新打开视频";
            if (mp.Volume != (int)Volume.Value) mp.Volume = (int)Volume.Value;
            Progress.Maximum = Math.Max(1, mp.Length);
            if (!Progress.IsMouseCaptureWithin) Progress.Value = now;
            ClockLabel.Text = CompactClock.Text = FormatTime(now) + " / " + FormatTime(mp.Length);
            if(lastPauseState!=mp.IsPlaying){
                lastPauseState=mp.IsPlaying;
                PlaybackGlyph.Active=mp.IsPlaying;
                PauseMark.Data=System.Windows.Media.Geometry.Parse(mp.IsPlaying?"M0,0 H5 V18 H0 Z M11,0 H16 V18 H11 Z":"M0,0 L16,9 0,18 Z");
            }
            if (resume > 0 && mp.IsSeekable && mp.IsPlaying)
            {
                if(mp.Length<=0 || resume<mp.Length)mp.Time=resume;
                resume=0;
            }
            if(mp.IsPlaying && resume==0 && !radioActive && !songActive && DateTime.UtcNow>=nextBookmark)
            {
                nextBookmark=DateTime.UtcNow.AddSeconds(25);
                SaveProgress();
            }
        }

        private readonly Stopwatch clock = new();
        private long sample = -1;
        private double renderPosition, correction;
        private void RenderFrame(object sender, EventArgs e)
        {
            if (player == null || (DanEnabled.IsChecked!=true && DanLayer.Children.Count==0)) return;
            long time = Math.Max(0, player.Time);
            // Advance on render frames and ease small corrections from VLC's coarse time samples.
            var elapsed = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            if (sample < 0 || Math.Abs(time - sample) > 1200 || elapsed > 1000)
            {
                renderPosition = time;
                correction = 0;
            }
            else if (player.IsPlaying)
            {
                renderPosition += elapsed * player.Rate;
                if (sample != time) correction = time - renderPosition;
                var step = correction * Math.Min(1, elapsed / 250);
                renderPosition += step;
                correction -= step;
                renderPosition = Math.Min(renderPosition, time + 750 * player.Rate);
            }
            else if (time != sample) renderPosition = time;
            var pos = (long)renderPosition;
            if (pos < lastTime && lastTime - pos < 450) pos = lastTime;
            sample = time;
            DrawBullets(pos);
        }

        private static string FormatTime(long ms)
        {
            var duration = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            var clock = duration.ToString(@"mm\:ss");
            return duration.TotalHours >= 1 ? $"{(long)duration.TotalHours}:{clock}" : clock;
        }

        private void DrawBullets(long now)
        {
            if (now < lastTime || now - lastTime > 1500 )
            {
                DanLayer.Children.Clear();
                laneReady.Clear();
                fixedSlots.Clear();
                nextBullet = bullets.FindIndex(b => b.Time >= now-750);
                if (nextBullet < 0) nextBullet = bullets.Count;
            }
            lastTime = now;
            if(DanLayer.ActualWidth<1 || DanLayer.ActualHeight<1){lastTime=-10000;return;}
            if (DanEnabled.IsChecked != true)
            {
                DanLayer.Children.Clear();
                laneReady.Clear();
                fixedSlots.Clear();
                while (nextBullet < bullets.Count && bullets[nextBullet].Time <= now) nextBullet++;
                return;
            }
            double height = DanLayer.ActualHeight;
            double size = preferences.Size * (preferences.ScaleVideo ? Math.Max(.75,Math.Min(1.6,DanLayer.ActualWidth/900)) : 1);
            double pitch = Math.Ceiling(size * 1.4);
            double top = preferences.Area == 2 ? height / 2 : 0;
            double bottom = Math.Min(height * (preferences.ProtectCaptions ? .82 : 1),top + height * DisplayPercent / 100);
            int lanes = Math.Max(1, (int)((bottom - top - 6) / pitch));
            double speed = DanLayer.ActualWidth / (preferences.Seconds * 1000);
            int budget=6;
            while (budget-->0 && nextBullet < bullets.Count && bullets[nextBullet].Time <= now)
            {
                var b = bullets[nextBullet++];
                if (now - b.Time > 800 || DanLayer.Children.Count >= lanes * 5) continue;
                bool pinned = b.Mode == 4 || b.Mode == 5;
                if ((pinned && preferences.HideFixed) || (!pinned && b.Mode < 7 && preferences.HideMoving) ||
                    (b.Mode >= 7 && preferences.HideAdvanced) || (preferences.HideColor && b.Color != 0xffffff)) continue;
                var body = b.Body;
                if (b.Mode >= 7)
                {
                    if (b.Mode != 7) continue;
                    try { body = JArray.Parse(body)[4]?.ToString() ?? ""; } catch { continue; }
                }
                if (preferences.BlockKeywords.Split(new[]{',','，'},StringSplitOptions.RemoveEmptyEntries).Any(word => word.Trim().Length > 0 && body.IndexOf(word.Trim(),StringComparison.OrdinalIgnoreCase)>=0)) continue;
                int chosen = -1;
                for (int n = 0; n < lanes; n++)
                {
                    var candidate = pinned ? (b.Mode == 4 ? lanes-1-n : n) : (lane + n) % lanes;
                    if (fixedSlots.TryGetValue(candidate,out var expires) && expires > now) continue;
                    if (laneReady.TryGetValue(candidate, out var until) && until > now) continue;
                    chosen = candidate;
                    break;
                }
                if (chosen < 0 && preferences.Density == 2 && !pinned) chosen = lane % lanes;
                if (chosen < 0) continue;
                lane = (chosen + 1) % lanes;
                var label = new TextBlock { Tag = pinned ? -now - 1 : now, FontSize = size,
                    Opacity = Math.Max(.1,preferences.Opacity / 100.0), FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(Color.FromRgb((byte)(b.Color >> 16), (byte)(b.Color >> 8), (byte)b.Color)),
                    Effect = preferences.Stroke ? new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth = 1, BlurRadius = 3 } : null,
                    CacheMode=new System.Windows.Media.BitmapCache{SnapsToDevicePixels=false}, RenderTransform = new TranslateTransform() };
                EmojiText.Append(label,body);
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (pinned) fixedSlots[chosen] = now + 4000;
                else laneReady[chosen] = now + (label.DesiredSize.Width + (preferences.Density == 0 ? 52 : 8)) / speed;
                Canvas.SetTop(label, 6 + top + chosen * pitch);
                DanLayer.Children.Add(label);
            }
            for (int i = DanLayer.Children.Count - 1; i >= 0; i--)
            {
                var item = (TextBlock)DanLayer.Children[i];
                long born = (long)item.Tag;
                if (born < 0)
                {
                    if (now + born + 1 >= 4000) DanLayer.Children.RemoveAt(i);
                    else ((TranslateTransform)item.RenderTransform).X = Math.Max(0,(DanLayer.ActualWidth-item.DesiredSize.Width)/2);
                    continue;
                }
                double x = DanLayer.ActualWidth - (now - born) * speed;
                if (x < -item.DesiredSize.Width) DanLayer.Children.RemoveAt(i);
                else ((TranslateTransform)item.RenderTransform).X = x;
            }
        }

        private void TimelineHint(object sender, System.Windows.Input.MouseEventArgs e)
        {
            var thumb=(double)Progress.FindResource("AnniversaryThumbSize");
            var fraction=(e.GetPosition(Progress).X-thumb/2)/Math.Max(1,Progress.ActualWidth-thumb);
            Progress.ToolTip=FormatTime((long)(Math.Max(0,Math.Min(1,fraction))*Progress.Maximum));
        }

        private Window? keyHost;
        private DispatcherTimer? scan;
        private int direction;
        private bool holding, wasPlaying;
        private long scanOrigin;
        private readonly Stopwatch scanWatch=new();
        private void PlayerKeyDown(object sender,System.Windows.Input.KeyEventArgs args)
        {
            if(args.Key==System.Windows.Input.Key.Space && player!=null &&
                System.Windows.Input.Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase &&
                System.Windows.Input.Keyboard.Modifiers==System.Windows.Input.ModifierKeys.None && activePopup?.IsOpen!=true){
                args.Handled=true;
                if(!args.IsRepeat) PauseClick(sender,args);
                return;
            }
            if(player?.IsSeekable!=true || args.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase ||
                System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase ||
                System.Windows.Input.Keyboard.Modifiers!=System.Windows.Input.ModifierKeys.None ||
                activePopup?.IsOpen==true || (args.Key!=System.Windows.Input.Key.Left && args.Key!=System.Windows.Input.Key.Right))return;
            args.Handled=true;
            if(args.IsRepeat || direction!=0)return;
            direction=args.Key==System.Windows.Input.Key.Left?-1:1;
            scanWatch.Restart();
            scan=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(320)};
            scan.Tick+=ScanTick;
            scan.Start();
        }
        private void ScanTick(object sender,EventArgs args)
        {
            if(player==null || direction==0)return;
            if(!holding){
                holding=true; wasPlaying=player.IsPlaying;
                scanOrigin=Math.Max(0,player.Time);
                scanWatch.Restart();
                if(direction>0){
                    if(!wasPlaying)player.Play();
                    player.SetRate(2f);
                    scan?.Stop();
                } else {
                    if(wasPlaying)player.SetPause(true);
                    if(scan!=null)scan.Interval=TimeSpan.FromMilliseconds(150);
                }
            }
            if(direction<0)player.Time=Math.Max(0,scanOrigin-2*scanWatch.ElapsedMilliseconds);
        }
        private void PlayerKeyUp(object sender,System.Windows.Input.KeyEventArgs args)
        {
            if(direction==0 || args.Key!=(direction<0?System.Windows.Input.Key.Left:System.Windows.Input.Key.Right))return;
            args.Handled=true; EndScan(true);
        }
        private void CancelScan(object sender,EventArgs args)=>EndScan(false);
        private void EndScan(bool jump)
        {
            scan?.Stop(); scan=null;
            if(direction!=0 && player!=null){
                if(holding){
                    player.SetRate(preferences.Rate);
                    player.SetPause(!wasPlaying);
                }else if(jump)player.Time=Math.Max(0,Math.Min(Math.Max(0,player.Length),player.Time+direction*5000L));
            }
            direction=0; holding=false;
        }

        private void SeekKey(object sender,System.Windows.Input.KeyEventArgs e)
        {
            if(player?.IsSeekable!=true) return;
            var value=e.Key switch {
                System.Windows.Input.Key.Left or System.Windows.Input.Key.Down => Progress.Value-5000,
                System.Windows.Input.Key.Right or System.Windows.Input.Key.Up => Progress.Value+5000,
                System.Windows.Input.Key.Home => 0,
                System.Windows.Input.Key.End => Progress.Maximum,
                _ => double.NaN };
            if(double.IsNaN(value)) return;
            e.Handled=true;
            Progress.Value=Math.Max(0,Math.Min(Progress.Maximum,value));
            player.Time=(long)Progress.Value;
        }

        private void SeekEnd(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (player?.IsSeekable == true) player.Time = (long)Progress.Value;
        }

        private void PauseClick(object sender, RoutedEventArgs e)
        {
            if (player == null) return;
            if (player.State == VLCState.Ended) { player.Stop(); player.Play(); }
            else player.SetPause(player.IsPlaying);
        }

        private long contentId, authorId;
        private int currentPageNumber;
        private long likeCount;
        private string coverUrl = "";
        private readonly Stack<Video> past = new(), future = new();
        private static ImageSource? Picture(string? url)
        {
            try
            {
                var uri = LiveEmoticon.LiveImage(url);
                return uri == null ? null : new System.Windows.Media.Imaging.BitmapImage(uri);
            }
            catch { return null; }
        }

        private bool windowScreen;
        private DateTime lastPointer;

        private void CheckVideoPointer()
        {
            if (!windowScreen || keyHost?.IsActive != true || !VideoStage.IsVisible ||
                PresentationSource.FromVisual(VideoStage) == null) return;
            // VLC uses a native child window. It can take mouse movement away from WPF.
            var cursor = System.Windows.Forms.Cursor.Position;
            var point = VideoStage.PointFromScreen(new Point(cursor.X, cursor.Y));
            if (point.X < 0 || point.X >= VideoStage.ActualWidth ||
                point.Y < VideoStage.ActualHeight - Math.Max(95, Transport.ActualHeight) ||
                point.Y >= VideoStage.ActualHeight) return;
            if (!VideoOverlay.IsOpen) PositionOverlay(null, EventArgs.Empty);
            RevealControls();
        }
        private void RevealControls()
        {
            lastPointer = DateTime.UtcNow;
            Transport.Visibility = Visibility.Visible;
        }

        private void LeaveTransport(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (!windowScreen) HideTransport();
        }
        private void HideTransport()
        {
            if (Transport.Visibility != Visibility.Visible || Transport.IsMouseCaptureWithin || Transport.IsMouseOver ||
                DanDraft.IsKeyboardFocusWithin || Quality.IsDropDownOpen || activePopup?.IsOpen == true) return;
            Transport.Visibility = Visibility.Hidden;
        }
        private void ShowTransport(object sender,System.Windows.Input.MouseEventArgs e) => RevealControls();
        private double previousVolume = 65;
        private void MuteVideo(object sender,RoutedEventArgs e)
        {
            if (Volume.Value > 0) { previousVolume = Volume.Value; Volume.Value = 0; }
            else Volume.Value = previousVolume;
        }
        private void VolumeWheel(object sender,System.Windows.Input.MouseWheelEventArgs e)
        {
            Volume.Value = Math.Max(0, Math.Min(100, Volume.Value + Math.Sign(e.Delta) * 10));
            e.Handled = true;
        }
        private void DanKey(object sender,System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Enter || !SendDan.IsEnabled) return;
            e.Handled = true;
            SendBullet(SendDan,e);
        }
        private void CinemaResize(object sender,SizeChangedEventArgs e)
        {
            if (QueuePanel == null) return;
            QueuePanel.Width = Math.Round(Math.Min(352, Math.Max(268, e.NewSize.Width * .255)));
        }
        private void SwitchPanel(object sender,RoutedEventArgs e)
        {
            bool intro = sender == IntroTab;
            Intro.Visibility = IntroLine.Visibility = intro ? Visibility.Visible : Visibility.Collapsed;
            Comments.Visibility = CommentLine.Visibility = intro ? Visibility.Collapsed : Visibility.Visible;
            IntroTab.SetResourceReference(Control.ForegroundProperty, intro ? "MacAccentBrush" : "MacTextPrimaryBrush");
            CommentTab.SetResourceReference(Control.ForegroundProperty, intro ? "MacTextPrimaryBrush" : "MacAccentBrush");
        }
        private void SetHeading(string title, JObject? info = null)
        {
            VideoHeading.Inlines.Clear();
            EmojiText.Append(VideoHeading, title);
            VideoHeading.ToolTip = title;
            var meta = new List<string>();
            if (long.TryParse((string?)info?.SelectToken("stat.view"), out var views))
                meta.Add(Compact(views) + " 播放");
            if (long.TryParse((string?)info?.SelectToken("stat.danmaku"), out var bullets))
                meta.Add(Compact(bullets) + " 弹幕");
            if ((long?)info?["pubdate"] is long time && time > 0)
                meta.Add(DateTimeOffset.FromUnixTimeSeconds(time).LocalDateTime.ToString("yyyy-MM-dd HH:mm"));
            VideoMeta.Text = string.Join("     ", meta);
        }

        private void OpenOriginalVideo(object sender, RoutedEventArgs e)
        {
            if (QueuePanel.DataContext is not Video video || string.IsNullOrEmpty(video.Id)) return;
            var url = "https://www.bilibili.com/video/" + Uri.EscapeDataString(video.Id);
            if (currentPageNumber > 1) url += "?p=" + currentPageNumber;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { ViewerHint.Text = "无法打开浏览器"; }
        }

        private async Task LoadVideoTags(string id, CancellationToken ct)
        {
            try
            {
                var url = "https://api.bilibili.com/x/web-interface/view/detail/tag?bvid=" + Uri.EscapeDataString(id);
                var result = JObject.Parse(await ReadVod(url, sessionCookie, ct));
                if (ct.IsCancellationRequested || result["data"] is not JArray tags) return;
                ShowVideoTags(tags.Select(tag => (string?)tag["tag_name"] ?? ""));
            }
            catch (Exception) { /* Tags are optional. Keep the description available. */ }
        }

        private void ShowVideoTags(IEnumerable<string> tags)
        {
            VideoTags.Children.Clear();
            foreach (var tag in tags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
            {
                var text = new TextBlock { Text = tag, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 190, ToolTip = tag };
                text.SetResourceReference(TextBlock.ForegroundProperty, "MacAccentTextBrush");
                var chip = new Border { Child = text, Padding = new Thickness(9,0,9,0), Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0,3,6,3) };
                text.VerticalAlignment = VerticalAlignment.Center;
                chip.SetResourceReference(Border.BackgroundProperty, "MacAccentSoftBrush");
                VideoTags.Children.Add(chip);
            }
            if (VideoTags.Children.Count > 0) VideoInfo.Visibility = Visibility.Visible;
        }

        private void SetInfoExpanded(bool expanded)
        {
            Description.MaxHeight = expanded ? double.PositiveInfinity : 42;
            VideoTags.MaxHeight = expanded ? double.PositiveInfinity : 30;
            ExpandInfo.Content = expanded ? "收起" : "展开";
        }

        private void ExpandInfoClick(object sender,RoutedEventArgs e) => SetInfoExpanded(!double.IsInfinity(Description.MaxHeight));

        private Visibility savedQueue;
        private Thickness savedCinemaMargin;
        private void VideoScreenClick(object sender, RoutedEventArgs e)
        {
            (Window.GetWindow(this) as NewMainWindow)?.RootPage.TogglePlayerScreen(SetVideoScreen);
        }
        private void SetVideoScreen(bool enabled)
        {
            CloseFlyout();
            if (enabled)
            {
                savedQueue = QueueCard.Visibility;
                savedCinemaMargin = Cinema.Margin;
            }
            QueueCard.Visibility = enabled ? Visibility.Collapsed : savedQueue;
            CinemaHeading.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            Backdrop.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            Cinema.Margin = enabled ? new Thickness(0) : savedCinemaMargin;
            VideoScreenButton.ToolTip = enabled ? "退出窗口全屏 · Esc" : "窗口全屏";
            windowScreen = enabled;
            VideoOverlay.IsOpen = false;
            RevealControls();
            Dispatcher.InvokeAsync(() => PositionOverlay(null, EventArgs.Empty), DispatcherPriority.Loaded);
        }

        private void Wide(object sender,RoutedEventArgs e)
        {
            bool hide = QueueCard.Visibility == Visibility.Visible;
            QueueCard.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            Cinema.Margin = new Thickness(18,16,hide ? 18 : 0,16);
        }
        private double stageRatio;
        private void FitSurface()
        {
            double w = VideoStage.ActualWidth, h = VideoStage.ActualHeight;
            if (w <= 0 || h <= 0) return;
            Surface.Width = stageRatio > 0 ? Math.Min(w, h * stageRatio) : w;
            Surface.Height = stageRatio > 0 ? Math.Min(h, w / stageRatio) : h;
        }
        private void StageResized(object sender, SizeChangedEventArgs e)
        {
            if (Surface == null || VideoHitLayer == null || CompactClock == null) return;
            var narrow = e.NewSize.Width < 540;
            ClockLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            CompactClock.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            WatchingLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            DanComposer.Visibility = e.NewSize.Width < 665 ? Visibility.Collapsed : Visibility.Visible;
            Quality.Width = e.NewSize.Width < 695 ? 82 : 94;
            FitSurface();
            PositionOverlay(sender,e);
        }
        private void SurfaceVisible(object sender,DependencyPropertyChangedEventArgs e)=>PositionOverlay(sender,EventArgs.Empty);
        private void HideOverlay(object sender,EventArgs e)=>VideoOverlay.IsOpen=false;
        private void PositionOverlay(object? sender,EventArgs e)
        {
            if(keyHost is NewMainWindow { IsMovingOrSizing: true })
            {
                if(VideoOverlay.IsOpen)VideoOverlay.IsOpen=false;
                return;
            }
            double width = VideoStage.ActualWidth, height = VideoStage.ActualHeight;
            if (width <= 0 || height <= 0) { VideoOverlay.IsOpen = false; return; }
            double layerHeight = height;
            // A WPF popup is capped at 75% of the monitor area. Keep its bottom
            // edge anchored to the stage instead of clipping the transport controls.
            if (PresentationSource.FromVisual(VideoStage) is System.Windows.Interop.HwndSource source)
            {
                var screen = System.Windows.Forms.Screen.FromHandle(source.Handle).Bounds;
                var dpi = VisualTreeHelper.GetDpi(VideoStage);
                var limit = Math.Floor(.74 * screen.Width * screen.Height / (dpi.DpiScaleX * dpi.DpiScaleY * width));
                layerHeight = Math.Min(height, Math.Max(1, limit));
            }
            VideoHitLayer.Width = width;
            VideoHitLayer.Height = layerHeight;
            VideoOverlay.VerticalOffset = height - layerHeight;
            VideoOverlay.IsOpen=player!=null && Surface.IsVisible && keyHost?.IsActive==true && keyHost.WindowState!=WindowState.Minimized;
            if(VideoOverlay.IsOpen){VideoOverlay.HorizontalOffset=.1;VideoOverlay.HorizontalOffset=0;}
        }
        private void SurfaceClick(object sender,System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
            VideoHitLayer.Focus();
            RevealControls();
            PauseClick(sender,e);
        }
        private void SpeedClick(object sender,RoutedEventArgs e)
        {
            if (player == null) return;
            var menu = new ContextMenu();
            foreach (var rate in new float[] { .5f,.75f,1,1.25f,1.5f,2 })
            {
                var item = new MenuItem { Header = rate + "×", IsChecked = preferences.Rate == rate };
                item.Click += (_,__) => { preferences.Rate = rate; preferences.Save(false); player?.SetRate(rate); Speed.Content = rate + "×"; };
                menu.Items.Add(item);
            }
            menu.PlacementTarget = Speed;
            menu.IsOpen = true;
        }
        private void MoreMenu(object sender,RoutedEventArgs e) => Command("menu",(Button)sender);
        internal void Command(string action,Button anchor)
        {
            if (QueuePanel.DataContext is not Video current) return;
            if (action == "wide") { Wide(anchor,null!); return; }
            if (action == "menu")
            {
                var menu = new ContextMenu { PlacementTarget = anchor };
                var retry = new MenuItem { Header = "重新加载" };
                retry.Click += (_,__) => _ = StartVideo(current);
                var copy = new MenuItem { Header = "复制视频链接" };
                copy.Click += (_,__) => Clipboard.SetText("https://www.bilibili.com/video/" + current.Id);
                menu.Items.Add(retry); menu.Items.Add(copy);
                var later = new MenuItem { Header = "添加到稍后再看" };
                later.Click += AddLater;
                menu.Items.Add(later);
                menu.IsOpen = true;
                return;
            }
            var source = action == "prev" ? past : future;
            if (source.Count == 0) { if (action == "prev") RootPage.Current?.LeaveVideo(); return; }
            (action == "prev" ? future : past).Push(current);
            _ = StartVideo(source.Pop());
        }

        private static string Compact(JToken? value)
        {
            long n = (long?)value ?? 0;
            return n >= 10000 ? $"{n / 10000.0:0.#}万" : n.ToString();
        }
        private async Task LoadSide(string id,CancellationToken ct)
        {
            try
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                var allowed = new HashSet<long>(rooms.Where(r=>r.Uid>0).Select(r=>r.Uid));
                var candidates = videos.Values.Where(x=>x.Id!=id && allowed.Contains(x.Uid) && allowed.Contains(x.Publisher))
                    .GroupBy(x=>x.Id).Select(group=>group.First()).OrderByDescending(x=>x.Time).Take(18);
                foreach (var next in candidates)
                {
                    var line = new DockPanel { Margin = new Thickness(0,10,0,10) };
                    var pic = new Image { Width = Math.Min(140, QueuePanel.Width * .37), Stretch = Stretch.UniformToFill, Source = Picture(next.Cover), Margin = new Thickness(0,0,10,0) };
                    pic.Height = pic.Width * .5625;
                    var thumb = new Grid { VerticalAlignment = VerticalAlignment.Top };
                    thumb.Children.Add(pic);
                    thumb.Children.Add(new TextBlock { Text = next.Duration, FontSize = 11, Foreground = Brushes.White, Background = new SolidColorBrush(Color.FromArgb(130,0,0,0)), VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0,0,14,4) });
                    line.Children.Add(thumb);
                    var details = new StackPanel();
                    details.SetResourceReference(TextBlock.ForegroundProperty, "MacTextPrimaryBrush");
                    details.Children.Add(new TextBlock { Text = next.Title, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxHeight = 41, TextTrimming = TextTrimming.CharacterEllipsis });
                    var secondary = new TextBlock { Text = $"{rooms.FirstOrDefault(r=>r.Uid==next.Publisher)?.Name}\n▷ {next.PlayLabel}   ☷ {next.CommentsOnScreen}", FontSize = 12, Margin = new Thickness(0,5,0,0) };
                    secondary.SetResourceReference(TextBlock.ForegroundProperty, "MacTextSecondaryBrush");
                    details.Children.Add(secondary);
                    line.Children.Add(details);
                    line.Cursor = System.Windows.Input.Cursors.Hand;
                    line.MouseLeftButtonUp += (sender,args) => { if(!rooms.Any(r=>r.Uid==next.Publisher))return; if (QueuePanel.DataContext is Video current) past.Push(current); future.Clear(); _ = StartVideo(next); };
                    Related.Children.Add(line);
                    RelatedTitle.Visibility = Visibility.Visible;
                }
            }
            catch { if (ct.IsCancellationRequested) return; }
            try
            {
                var data = await Api($"web-interface/card?mid={authorId}",ct);
                Fans.Text = data["follower"] == null ? "" : $"{Compact(data["follower"])} 粉丝";
                if ((bool?)data["following"] == true) Follow.Content = "已关注";
            }
            catch { if (ct.IsCancellationRequested) return; }
        }

        internal static string OnlineLabel(JToken? value)
        {
            var number = value?.ToString().Trim();
            return number != null && System.Text.RegularExpressions.Regex.IsMatch(number, @"^[0-9]+(?:\.[0-9]+)?[万亿]?\+?$")
                ? number + " 人正在看" : "";
        }

        private async Task ReadWatchingAsync(long archive, long part, CancellationToken ct)
        {
            if (archive <= 0 || part <= 0) return;
            while (!ct.IsCancellationRequested)
            {
                string next = "";
                try
                {
                    var online = await Api($"player/online/total?aid={archive}&cid={part}", ct);
                    next = OnlineLabel(online["total"]);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception) { /* optional metadata */ }
                if (ct.IsCancellationRequested || archive != aid || part != contentId) return;
                WatchingLabel.Text = next;
                if (next.Length == 0) return;
                try { await Task.Delay(TimeSpan.FromMinutes(1), ct); }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task SendAction(string path, Dictionary<string,string> form,CancellationToken ct)
        {
            var (sess,csrf) = DanmakuSender.ReadCredentials();
            if (sess.Length == 0 || csrf.Length == 0) throw new InvalidOperationException("请先登录");
            form["csrf"] = csrf;
            using var request = new HttpRequestMessage(HttpMethod.Post,"https://api.bilibili.com/x/" + path);
            request.Headers.Referrer = new Uri("https://www.bilibili.com/");
            request.Headers.TryAddWithoutValidation("Cookie",$"SESSDATA={sess}; bili_jct={csrf}");
            request.Content = new FormUrlEncodedContent(form);
            using var response = await vod.SendAsync(request,ct);
            var data = JObject.Parse(await response.Content.ReadAsStringAsync());
            ct.ThrowIfCancellationRequested();
            if ((int?)data["code"] != 0) throw new InvalidOperationException((string?)data["message"] ?? "操作失败");
        }
        private async void SendBullet(object sender,RoutedEventArgs e)
        {
            if (player == null || viewing == null || string.IsNullOrWhiteSpace(DanDraft.Text)) return;
            var ct = viewing.Token;
            SendDan.IsEnabled = false;
            try
            {
                await SendAction("v2/dm/post",new() { ["type"]="1",["oid"]=contentId.ToString(),["msg"]=DanDraft.Text.Trim(),["progress"]=Math.Max(0,player.Time).ToString(),["color"]=sendColor.ToString(),["fontsize"]=sendSize.ToString(),["mode"]=sendMode.ToString(),["rnd"]=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString() },ct);
                DanDraft.Clear(); ViewerHint.Text = "弹幕已提交";
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = ex.Message; }
            finally { if (!ct.IsCancellationRequested) SendDan.IsEnabled = true; }
        }
        private async Task LoadVotes(CancellationToken ct)
        {
            if(string.IsNullOrEmpty(sessionCookie)) return;
            var version=voteVersion;
            try {
                var state=await Api("web-interface/archive/relation?aid="+aid,ct);
                if(version!=voteVersion || ct.IsCancellationRequested) return;
                LikeGlyph.Active=(bool?)state["like"]==true;
                StarGlyph.Active=(bool?)state["favorite"]==true;
            } catch(Exception) { }
        }
        private int voteVersion;
        private async void Social(object sender,RoutedEventArgs e)
        {
            if (viewing == null || aid == 0 || QueuePanel.DataContext is not Video current) return;
            var ct = viewing.Token;
            var button = (Button)sender;
            button.IsEnabled = false;
            try
            {
                var form = new Dictionary<string,string> { ["aid"]=aid.ToString() };
                string path;
                switch (button.Tag)
                {
                    case "share": Clipboard.SetText("https://www.bilibili.com/video/" + current.Id); ViewerHint.Text = "链接已复制"; return;
                    case "follow":
                        if ((string)Follow.Content == "已关注") return;
                        path = "relation/modify"; form["fid"]=authorId.ToString(); form["act"]="1"; form["re_src"]="11"; break;
                    case "fav":
                        var folders = await Api("v3/fav/folder/created/list-all?up_mid=" + UserSessionStore.Load()?.Uid,ct);
                        ChooseFavorite(button, folders, ct);
                        return;
                    default: path="web-interface/archive/like"; form["like"]=LikeGlyph.Active?"2":"1"; break;
                }
                voteVersion++;
                await SendAction(path,form,ct);
                if(ct.IsCancellationRequested)return;
                if((string)button.Tag=="like"){
                    LikeGlyph.Active=!LikeGlyph.Active;
                    likeCount = Math.Max(0, likeCount + (LikeGlyph.Active ? 1 : -1));
                    Likes.Text = Compact(likeCount);
                }
                if (button == Follow) Follow.Content = "已关注";
                ViewerHint.Text = "操作成功";
            }
            catch (Exception ex) { if (!ct.IsCancellationRequested) ViewerHint.Text = ex.Message; }
            finally { button.IsEnabled = true; }
        }

        internal void ShowSurface(bool visible)
        {
            Surface.Visibility = visible ? Visibility.Visible : Visibility.Hidden;
        }

        private void ReleasePlayer()
        {
            CompositionTarget.Rendering -= RenderFrame;
            EndScan(false);
            if(keyHost!=null){
                VideoOverlay.IsOpen=false;
                keyHost.LocationChanged-=PositionOverlay;
                if(keyHost is NewMainWindow shell) shell.MoveSizeChanged-=PositionOverlay;
                keyHost.StateChanged-=PositionOverlay;
                keyHost.Activated-=PositionOverlay;
                keyHost.Deactivated-=HideOverlay;
                Surface.SizeChanged-=PositionOverlay;
                Surface.IsVisibleChanged-=SurfaceVisible;
                keyHost.PreviewKeyDown-=PlayerKeyDown;
                keyHost.PreviewKeyUp-=PlayerKeyUp;
                keyHost.Deactivated-=CancelScan;
                keyHost=null;
            }
            ticker.Stop();
            ticker.Tick -= VideoTick;
            if (player != null)
            {
                if (Surface.Child is LibVLCSharp.WPF.VideoView view)
                {
                    view.MediaPlayer = null;
                    Surface.Child = null;
                }
                var old = player;
                player = null;
                _ = Task.Run(() => { old.Stop(); old.Dispose(); });
            }
            clock.Reset();
            sample = -1;
        }

        private void StopVideo()
        {
            SaveProgress();
            RadioAdd.ToolTip = null;
            RadioAdd.Content = "＋ 轮播频道";
            if (category == "radio") ShowRadio();
            nextPart = null;
            PartsPanel.Children.Clear();
            Surface.Visibility = Visibility.Hidden;
            if (viewing != null)
            {
                preferences.Volume = Volume.Value;
                preferences.Enabled = DanEnabled.IsChecked == true;
                preferences.Save(false);
            }
            viewing?.Cancel();
            viewing?.Dispose();
            viewing = null;
            kirakira.WPF.Services.BiliUploadService.VideoViewing=false;
            sessionCookie = "";
            ReleasePlayer();
            currentPageNumber = 0;
            contentId = authorId = aid = 0;
            ViewerHint.Text = WatchingLabel.Text = Fans.Text = CountLabel.Text = DanDraft.Text = "";
            Face.ImageSource = null;
            Backdrop.Source = null;
            stageRatio = 0;
            Related.Children.Clear();
            VideoInfo.Visibility = RelatedTitle.Visibility = Visibility.Collapsed;
            VideoTags.Children.Clear();
            Description.Text = "";
            Likes.Text = Stars.Text = Shares.Text = "";
            SetInfoExpanded(false);
            Follow.Content = "＋ 关注";
            SendDan.IsEnabled = true;
            Speed.Content = "倍速";
            resume = 0;
            Quality.Visibility=Visibility.Collapsed;
            streams = null;
            Quality.Items.Clear();
            TargetLabel.Text = "";
            Draft.Clear();
            Post.IsEnabled = Draft.IsEnabled = true;
            target = null;
            UpdateDraft(this, null!);
            ResetThread();
            CloseFlyout();
            sort = 2;
            SortReplies.SetResourceReference(Control.ForegroundProperty, "MacTextPrimaryBrush"); Latest.SetResourceReference(Control.ForegroundProperty, "MacTextSecondaryBrush");
            DanLayer.Children.Clear();
            bullets.Clear();
            laneReady.Clear();
            nextBullet = lane = 0;
            lastTime = 0;
            Replies.Items.Clear();
            QueuePanel.DataContext = null;
            ClockLabel.Text = CompactClock.Text = "";
            Progress.Value = 0;
        }
    }
}
