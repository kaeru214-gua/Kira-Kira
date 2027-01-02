using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;
using kirakira.WPF.Controls;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{

    internal sealed class ClipReport<T> : IProgress<T>
    {
        private readonly Action<T> deliver;
        public ClipReport(Action<T> deliver) => this.deliver = deliver;
        public void Report(T value) => deliver(value);
    }

    /// <summary>投稿时由用户在界面上覆盖的字段；为空则回退到自动推导。</summary>
    public sealed class UploadOverrides
    {
        public string? Title { get; set; }
        public string? Desc { get; set; }
        public string? Tags { get; set; }
        public int Tid { get; set; }          // 0 = 自动匹配
        public string? CoverPath { get; set; } // null = 自动抽帧
        public int Copyright { get; set; } = 2; // 1 自制 / 2 转载
        public string? Source { get; set; }
        public bool NoReprint { get; set; } = true;
        public bool CloseDanmu { get; set; }
        public bool CloseReply { get; set; }
    }

    public sealed class RecordingInfo
    {
        public string FlvPath { get; set; } = string.Empty;
        public long RoomId { get; set; }
        public string StreamerName { get; set; } = string.Empty;
        public string LiveTitle { get; set; } = string.Empty;
        public DateTimeOffset Date { get; set; } = DateTimeOffset.Now;
    }

    public sealed class BiliUploadOrchestrator
    {
        private static readonly ILogger logger = Log.ForContext<BiliUploadOrchestrator>();

        internal Action? RetryUpload { get; set; }
        internal Func<string,bool>? ConfirmSimilar { get; set; }
        internal bool AutomaticCover { get; set; }
        internal string? RepostApproval { get; set; }
        static string Explain(Exception ex){
            if(ex is OperationCanceledException)return "已停止 · "+ex.Message;
            if(ex is System.Net.Http.HttpRequestException || ex is TimeoutException)
                return "网络连接失败，请检查网络后重试";
            if(ex is UnauthorizedAccessException)return "文件无权读取，请检查目录权限";
            if(ex is IOException)return "请检查文件是否完整、是否被占用及磁盘空间 · "+ex.Message;
            return ex.Message;
        }
        internal static void Preflight(string? title,string? tags,int tid,string? cover){
            if(string.IsNullOrWhiteSpace(title)||title!.Length>80)throw new InvalidDataException("标题需要填写 1～80 个字。");
            if(tid<0)throw new InvalidDataException("分区无效，请重新选择。");
            if(NormalizeTags(tags).Split(',').Any(x=>x.Length>20))throw new InvalidDataException("单个标签过长，请缩短到 20 字内。");
            if(string.IsNullOrWhiteSpace(cover))return;
            if(!File.Exists(cover)||new FileInfo(cover).Length==0)throw new InvalidDataException("请重新选择有效封面。");
            using var stream=File.OpenRead(cover);
            try{using var image=System.Drawing.Image.FromStream(stream,false,true);}
            catch(ArgumentException){throw new InvalidDataException("封面图片无法读取。");}
        }
        static async Task VerifySubmission(BiliUploadService svc,BiliArchivePayload payload,CancellationToken ct){
            if(payload.Tid<=0)throw new InvalidOperationException("未匹配到有效分区，请在投稿页选择分区后重试。");
            await svc.VerifyBeforeCommit(ct).ConfigureAwait(false);
        }
        internal static string ContentSample(string file){
            using var input=File.OpenRead(file);
            using var data=new MemoryStream();
            var buffer=new byte[32768];
            foreach(var at in new[]{0L,input.Length/2,Math.Max(0,input.Length-buffer.Length)}){
                input.Position=at;
                int n=input.Read(buffer,0,buffer.Length);
                data.Write(buffer,0,n);
            }
            using var hash=System.Security.Cryptography.SHA256.Create();
            return input.Length+"-"+Convert.ToBase64String(hash.ComputeHash(data.ToArray()));
        }
        internal CoverMatch? ManualMatch {get;set;}

        public async Task<string> UploadAsync(RecordingInfo info,string cookie,IProgress<string>? status,CancellationToken ct,UploadOverrides? overrides=null,IProgress<double>? fileProgress=null)
        {
            using var claim=UploadHistoryStore.Reserve(info.FlvPath) ??
                throw new InvalidOperationException("这场录播正在上传或归档，请勿重复操作。");
            if(UploadHistoryStore.Confirmation(info.FlvPath)!=(AutomaticCover?null:RepostApproval))
                throw new InvalidOperationException("稿件状态已经变化，请先核对投稿历史。");
            var board=new TaskBoard("上传",Path.GetFileName(info.FlvPath),info.FlvPath);
            bool submitting=false;
            try
            {
                var bv=await UploadRecording(info,cookie,
                    new ClipReport<string>(s=>{board.Report(s);status?.Report(s);}),ct,overrides,
                    new ClipReport<double>(p=>{board.Report(p);fileProgress?.Report(p);}),
                    ()=>{submitting=true;board.Report("提交中");}).ConfigureAwait(false);
                board.Posted(bv);
                return bv;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){board.End("已取消");throw;}
            catch(Exception ex){
                if(!submitting)UploadHistoryStore.Record(info.FlvPath,r=>{
                    if(!r.Pending&&r.Aid==0){r.Title=overrides?.Title??info.LiveTitle;r.Status="上传失败 · "+PostingDesk.Advice(ex);}
                });
                var tip=submitting&&ex is not ArchiveRejectedException?"提交结果待核实，请检查投稿管理，勿重复投稿":Explain(ex);
                board.End("失败 · "+tip,submitting?null:RetryUpload);
                if((submitting && ex is not ArchiveRejectedException) || (tip!=ex.Message && ex is (IOException or System.Net.Http.HttpRequestException or TimeoutException or UnauthorizedAccessException)))
                    throw new InvalidOperationException(tip,ex);
                throw;
            }
        }

        private async Task<string> UploadRecording(RecordingInfo info, string cookie, IProgress<string>? status, CancellationToken ct, UploadOverrides? overrides, IProgress<double>? fileProgress, Action committing)
        {
            var dir = Path.GetDirectoryName(info.FlvPath) ?? string.Empty;
            var baseName = Path.GetFileNameWithoutExtension(info.FlvPath);

            var streamerFolder = Path.GetDirectoryName(dir) ?? dir;
            var fangzhuangPath = RecordingIntro(dir);

            // 纯净版/弹幕版不限容器（mp4/mkv/flv/ts），避免压制容器与硬编码不一致
            var cleanPath = FindVariant(dir, baseName, "【纯净版】");
            var danmakuPath = FindVariant(dir, baseName, "【弹幕版】");
            if (!File.Exists(info.FlvPath) && !CompleteWithoutOriginal(dir,baseName))
                throw new InvalidDataException("找不到原录播且无法验证压制文件，请检查后再试。");
            var cleanExists = cleanPath != null;
            var danmakuExists = danmakuPath != null;
            if (File.Exists(info.FlvPath) &&
                ((cleanExists && !CompressRecoveryService.IsFullVideo(info.FlvPath, cleanPath!)) ||
                 (danmakuExists && !CompressRecoveryService.IsFullVideo(info.FlvPath, danmakuPath!))))
                throw new InvalidOperationException("压制产物不完整，已停止投稿并保留源文件。");
            if (cleanExists && !IsUsableVideo(cleanPath!))
            {
                logger.Warning("[上传] 纯净版损坏或无法读取，跳过 {File}", cleanPath);
                cleanExists = false;
                cleanPath = null;
            }
            if (danmakuExists && !IsUsableVideo(danmakuPath!))
            {
                logger.Warning("[上传] 弹幕版损坏或无法读取，跳过 {File}", danmakuPath);
                danmakuExists = false;
                danmakuPath = null;
            }

            if (!cleanExists && !danmakuExists)
            {
                // 自动上传只认压制产物；不能把原始录制文件切成多个分 P 冒充正片。
                throw new Exception("没有找到纯净版/弹幕版，已跳过自动上传（不会拆分原始录制文件）。");
            }

            // Check all parts before transfer. The optional intro cannot be split.
            foreach(var path in new[]{cleanPath,danmakuPath,fangzhuangPath}){
                if(path==null)continue;
                using var readable=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(readable.Length==0)throw new InvalidDataException("上传文件为空 · "+Path.GetFileName(path));
            }
            if (fangzhuangPath != null) EnsureWithinLimit(fangzhuangPath);

            var namePart = (info.StreamerName ?? string.Empty).Trim();
            var titlePart = (info.LiveTitle ?? string.Empty).Trim();
            var autoTitle = "【" + namePart + "】" + info.Date.ToString("yyyy年MM月dd日") + titlePart;
            var title = string.IsNullOrWhiteSpace(overrides?.Title) ? autoTitle : overrides!.Title!;
            var desc = overrides?.Desc ?? ReadDescriptionTxt(streamerFolder);
            var rawTags = string.IsNullOrWhiteSpace(overrides?.Tags) ? StreamerTagPresetStore.Get(streamerFolder) : overrides!.Tags!;
            var matchRoom=AutomaticCover?CoverMatch.For(info.FlvPath,Path.GetFileName(dir),namePart,info.Date,info.RoomId.ToString()):null;
            var preset=matchRoom?.Scope==CoverScope.Recording?SpeakerLibrary.InRoom(info.RoomId.ToString()):null;
            if(preset!=null){
                if(preset.Title!="")title=preset.RecordingTitle(preset.Name,titlePart,info.Date);
                if(preset.Tags!="")rawTags=preset.Tags;
            }
            if(AutomaticCover&&overrides==null){
                var host=string.IsNullOrWhiteSpace(namePart)?preset?.Name??"":namePart;
                var saved=PostingDesk.Apply(UserSessionStore.Load()?.Uid??0,"录播",host,titlePart,new UploadOverrides{Title=title,Desc=desc,Tags=rawTags});
                title=saved.Title;desc=saved.Desc;rawTags=saved.Tags;
            }
            Preflight(title,rawTags,overrides?.Tid??0,overrides?.CoverPath);
            string sample=await Task.Run(()=>ContentSample(cleanPath??danmakuPath!),ct).ConfigureAwait(false);
            var visual=await InspectSimilarity(cleanPath??danmakuPath!,sample,AutomaticCover||RepostApproval==null,ct).ConfigureAwait(false);
            if(!string.IsNullOrWhiteSpace(overrides?.CoverPath)&&!File.Exists(overrides!.CoverPath))
                throw new InvalidOperationException("所选封面已移动，请重新选择。");
            var tags = NormalizeTags(rawTags);
            if (string.IsNullOrWhiteSpace(tags))
                logger.Information("[上传] 未找到 tag.txt，标签留空（交由 B 站处理）");
            if (string.IsNullOrWhiteSpace(desc))
                logger.Information("[上传] 未找到 简介.txt，简介留空");
            var source = string.IsNullOrWhiteSpace(overrides?.Source) ? title + "【直播录像】" : overrides!.Source!;
            var copyright = overrides?.Copyright ?? 2;

            var svc = new BiliUploadService(cookie);

            // 手动指定 > 当场已有的 cover > 录播模板或抽帧。切片走独立的投稿入口。
            string? coverLocal;
            string? coverScratch=null;
            try
            {
            if (!string.IsNullOrWhiteSpace(overrides?.CoverPath))
            {
                if(!File.Exists(overrides!.CoverPath))throw new IOException("所选封面已不存在，请重新选择。");
                coverLocal = overrides.CoverPath;
            }
            else
            {
                var coverSource = cleanExists ? cleanPath! : (danmakuExists ? danmakuPath! : fangzhuangPath!);
                var match=matchRoom??ManualMatch;
                coverScratch=CoverPlan.Scratch();
                coverLocal=await Task.Run(()=>SongCut.RecordingCover(dir,coverScratch,ct),ct).ConfigureAwait(false);
                CoverPlan? plan=null;
                if(match!=null){
                    try { plan=preset?.Template??CoverPlan.Load(match.Scope); }
                    catch(Exception ex) when(coverLocal!=null && (ex is IOException || ex is InvalidDataException || ex is Newtonsoft.Json.JsonException || ex is UnauthorizedAccessException)){
                        // 已有封面不依赖模板文件，配置损坏时只需恢复默认确认时间。
                        logger.Warning(ex,"[封面] 使用当场 cover 及默认确认时间");
                        plan=CoverPlan.Default(match.Scope);
                    }
                }
                if(coverLocal!=null){
                    status?.Report("使用本场已有封面 · "+Path.GetFileName(coverLocal));
                }else if(plan!=null && match!=null && plan.Mode!=0){
                    plan.Bind(match);
                    status?.Report("生成"+match.Kind+"封面 · "+match.Name);
                    coverLocal=await Task.Run(()=>plan.Make(coverSource,coverScratch,match.Title,match.Name,
                        match.Date,match.Room,ct),ct).ConfigureAwait(false);
                }else coverLocal = await VideoCoverExtractor.ExtractKeyframeAsync(coverSource,dir,(match?.Name??info.StreamerName)+" · "+info.Date.ToString("yyyy.MM.dd HH:mm"),match?.Title??info.LiveTitle,info.RoomId.ToString(),token:ct).ConfigureAwait(false);
                if(plan!=null && match!=null){
                    status?.Report("等待封面确认 · "+match.Name);
                    coverLocal=await CoverReview.Choose(title,coverLocal??"",coverScratch,
                        AutomaticCover?Math.Max(30,Math.Min(180,plan.WaitSeconds)):0,ct).ConfigureAwait(false);
                    CheckUpload();
                }
            }

            void CheckUpload(){
                ct.ThrowIfCancellationRequested();
                if(AutomaticCover&&fangzhuangPath==null&&!BiliUploadSettings.AllowMissingIntro)
                    throw new InvalidOperationException("缺少防撞视频，请补齐或在设置中允许无防撞投稿。");
                if(AutomaticCover&&!BiliUploadSettings.AutoUploadEnabled)throw new OperationCanceledException("自动上传已关闭。");
                if(UserSessionStore.Load()?.Cookie!=cookie)
                    throw new OperationCanceledException("登录信息已改变，请重新确认投稿。");
            }
            logger.Information("[上传] 待上传：纯净版={Clean} | 弹幕版={Danmaku} | 防撞={Fangzhuang}",
                cleanPath ?? "(无)", danmakuPath ?? "(无)", fangzhuangPath ?? "(无)");

            var parts = new List<UploadedVideoPart>();
            CheckUpload();
            if (cleanExists)
                parts.AddRange(await UploadVideoPartsAsync(svc, cleanPath!, "纯净版", status, fileProgress, ct)
                    .ConfigureAwait(false));
            CheckUpload();
            if (danmakuExists)
                parts.AddRange(await UploadVideoPartsAsync(svc, danmakuPath!, "弹幕版", status, fileProgress, ct)
                    .ConfigureAwait(false));
            if (fangzhuangPath != null)
            {
                status?.Report("上传【防撞】");
                var (fn, cid) = await svc.UploadVideoAsync(fangzhuangPath, fileProgress, ct).ConfigureAwait(false);
                parts.Add(new UploadedVideoPart { Filename = fn, Cid = cid, Title = "防撞", Desc = string.Empty });
            }

            CheckUpload();
            string coverUrl = string.Empty;
            if (!string.IsNullOrEmpty(coverLocal))
            {
                status?.Report("上传封面");
                await BiliUploadService.WaitForTransfer(ct).ConfigureAwait(false);
                coverUrl = await svc.UploadCoverAsync(coverLocal!).ConfigureAwait(false);
            }

            status?.Report("匹配分区");
            var tid = (overrides?.Tid ?? 0) > 0 ? overrides!.Tid : await svc.PredictTidAsync(parts[0].Filename, title).ConfigureAwait(false);

            status?.Report("提交投稿");
            var payload = new BiliArchivePayload
            {
                Videos = parts, Cover = coverUrl, Title = title, Copyright = copyright, Tid = tid,
                Tag = tags!, Desc = desc, Source = source,
                NoReprint = overrides?.NoReprint ?? true,
                CloseDanmu = overrides?.CloseDanmu ?? false,
                CloseReply = overrides?.CloseReply ?? false,
            };
            CheckUpload();
            await VerifySubmission(svc,payload,ct).ConfigureAwait(false);
            CheckUpload();
            UploadHistoryStore.StartWithFingerprint(info.FlvPath,title,AutomaticCover?"自动封面":Path.GetFileName(coverLocal??""),AutomaticCover?null:RepostApproval,sample,visual);
            committing();
            long aid;string bvid;
            try{(aid,bvid)=await this.SubmitWithCaptchaAsync(svc, payload, cookie).ConfigureAwait(false);}
            catch(ArchiveRejectedException){
                UploadHistoryStore.Rejected(info.FlvPath);
                throw;
            }
            UploadHistoryStore.Accepted(info.FlvPath,aid,bvid);
            logger.Information("[上传] 投稿成功 aid={Aid} bvid={Bvid}", aid, bvid);

            if (RecordingArchive.Room(streamerFolder, out var roomId))
                UploadHistoryStore.Mark(roomId,dir,baseName);
            return bvid;
            }
            finally { if(coverScratch!=null)CoverPlan.Clean(coverScratch); }
        }

        async Task<string> InspectSimilarity(string path,string sample,bool check,CancellationToken ct){
            var visual=await Task.Run(()=>UploadFingerprint.Sample(path,ct),ct).ConfigureAwait(false);
            if(!check)return visual;
            var recent=await Task.Run(()=>UploadHistoryStore.Recent().Where(r=>r.Pending||r.Aid>0||!string.IsNullOrEmpty(r.BV)).ToArray(),ct).ConfigureAwait(false);
            var exact=recent.FirstOrDefault(r=>r.ContentKey==sample);
            var duplicate=exact??recent.FirstOrDefault(r=>UploadFingerprint.Similar(r.VisualKey,visual));
            if(duplicate!=null){
                ct.ThrowIfCancellationRequested();
                var reason=(exact==null?"时长和三处抽样画面相似":"文件特征相同")+" · "+duplicate.Title+" "+duplicate.BV;
                if(AutomaticCover||ConfirmSimilar?.Invoke(reason)!=true)
                    throw new InvalidOperationException(reason+"。已停止本次投稿，请在投稿历史核实。");
            }
            return visual;
        }

        // Clips are independent exports. Never run the full-recording cleanup or append other files.
        internal async Task<string> PublishClipsAsync(IReadOnlyList<string> paths,string cookie,UploadOverrides metadata,IProgress<string> status,
            CancellationToken ct,Action beforeSubmit,IProgress<double>? transfer=null)
        {
            var board=new TaskBoard("上传",metadata.Title??"切片",string.Join("|",paths));
            bool sent=false;
            try
            {
                string sample="",visual="";
                // A multi-part post is not a duplicate merely because it shares an opening part.
                if(paths.Count==1){
                    sample=await Task.Run(()=>ContentSample(paths[0]),ct).ConfigureAwait(false);
                    visual=await InspectSimilarity(paths[0],sample,true,ct).ConfigureAwait(false);
                }
                var result=await PublishCore(paths,cookie,metadata,new ClipReport<string>(s=>{board.Report(s);status.Report(s);}),ct,
                    ()=>{beforeSubmit();sent=true;},new ClipReport<double>(p=>{board.Report(p);transfer?.Report(p);})).ConfigureAwait(false);
                UploadHistoryStore.Record(paths[0]+".clip-note.json",r=>{r.ContentKey=sample;r.VisualKey=visual;r.Title=metadata.Title??"切片";r.BV=result;r.Aid=0;r.Checked=false;r.Pending=false;r.Status="切片已提交，等待复核";r.Cover=Path.GetFileName(metadata.CoverPath??"");});
                board.Posted(result);
                return result;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){board.End("已取消");throw;}
            catch(Exception ex){
                if(paths.Count>0)UploadHistoryStore.Record(paths[0]+".clip-note.json",r=>{if(!string.IsNullOrEmpty(r.BV))return;r.Title=metadata.Title??"切片";r.Status=sent?"切片提交待核实":"切片上传失败 · "+ex.GetType().Name;});
                board.End(sent?"提交结果待核实，请检查投稿管理":"请在原切片页重试 · "+ex.Message);throw;}
        }

        private async Task<string> PublishCore(IReadOnlyList<string> paths, string cookie,
            UploadOverrides metadata, IProgress<string> status, CancellationToken ct, System.Action beforeSubmit, IProgress<double>? transfer = null)
        {
            if (paths.Count == 0 || string.IsNullOrWhiteSpace(metadata.Title)) throw new InvalidOperationException("缺少片段或标题");
            Preflight(metadata.Title,metadata.Tags,metadata.Tid,metadata.CoverPath);
            foreach(var file in paths){
                ct.ThrowIfCancellationRequested();
                if (!IsUsableVideo(file)) throw new InvalidDataException("导出的片段无法读取 · "+Path.GetFileName(file));
                EnsureWithinLimit(file);
            }
            var svc = new BiliUploadService(cookie);
            var parts = new List<UploadedVideoPart>();
            long completed = 0, total = paths.Sum(p => new FileInfo(p).Length);
            foreach (var path in paths)
            {
                ct.ThrowIfCancellationRequested();
                status.Report($"上传片段 {parts.Count+1}/{paths.Count}");
                long start = completed, size = new FileInfo(path).Length;
                var part = new ClipReport<double>(pct =>
                    transfer?.Report((100d * start + size * pct) / Math.Max(1L, total)));
                part.Report(0);
                var (fn,cid) = await svc.UploadVideoAsync(path,part,ct).ConfigureAwait(false);
                completed += size;
                part.Report(100);
                parts.Add(new UploadedVideoPart { Filename=fn, Cid=cid, Title=paths.Count==1 ? metadata.Title : $"片段 {parts.Count+1}", Desc="" });
            }
            ct.ThrowIfCancellationRequested();
            var frame = metadata.CoverPath;
            if(!string.IsNullOrEmpty(frame)&&!File.Exists(frame))throw new IOException("已确认的封面已丢失，请重新选择。");
            if (!File.Exists(frame)) {
                status.Report("正在提取封面…");
                frame=await VideoCoverExtractor.ExtractKeyframeAsync(paths[0],null,"直播切片",metadata.Title,metadata.Source?.TrimEnd('/').Split('/').Last(),true,ct).ConfigureAwait(false);
            }
            if(!string.IsNullOrEmpty(frame))status.Report("正在上传封面…");
            await BiliUploadService.WaitForTransfer(ct).ConfigureAwait(false);
            var cover = string.IsNullOrEmpty(frame) ? "" : await svc.UploadCoverAsync(frame!).ConfigureAwait(false);
            status.Report("正在匹配分区…");
            var payload = new BiliArchivePayload
            {
                Videos=parts, Title=metadata.Title!, Desc=metadata.Desc ?? "", Cover=cover,
                Tag=NormalizeTags(metadata.Tags), Copyright=2, Source=metadata.Source!,
                Tid=metadata.Tid>0?metadata.Tid:await svc.PredictTidAsync(parts[0].Filename, metadata.Title!).ConfigureAwait(false)
            };
            await VerifySubmission(svc,payload,ct).ConfigureAwait(false);
            beforeSubmit();
            status.Report("正在提交投稿…");
            var result = await SubmitWithCaptchaAsync(svc,payload,cookie).ConfigureAwait(false);
            return result.bvid;
        }

        private async Task<(long aid, string bvid)> SubmitWithCaptchaAsync(BiliUploadService svc, BiliArchivePayload payload, string cookie)
        {
            var transfer = svc;
            while (true)
            {
                try
                {
                    var result = await svc.SubmitArchiveAsync(payload).ConfigureAwait(false);
                    if (svc != transfer) transfer.ClearCompleted();
                    return result;
                }
                catch (BiliCaptchaRequiredException ex)
                {
                    var url = ex.Response["data"]?["url"]?.ToString() ?? ex.Response["url"]?.ToString();
                    if (string.IsNullOrWhiteSpace(url))
                        throw new ArchiveRejectedException("投稿需要验证码，但未返回验证码地址，请到网页版手动投稿");

                    var resultCookie = await ShowCaptchaAsync(url!).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(resultCookie))
                        throw new ArchiveRejectedException("验证码未完成，已取消投稿");

                    cookie = MergeCookies(cookie, resultCookie!);
                    svc = new BiliUploadService(cookie);
                }
            }
        }

        private static async Task<string?> ShowCaptchaAsync(string url)
        {
            var app = System.Windows.Application.Current;
            if (app == null) return null;

            var op = app.Dispatcher.InvokeAsync(new Func<Task<string?>>(async () =>
            {
                var dialog = new CaptchaDialog { Owner = app.MainWindow };
                var ok = await dialog.ShowCaptchaAsync(url).ConfigureAwait(false);
                return ok ? dialog.ResultCookie : null;
            }));
            return await op.Task.Unwrap().ConfigureAwait(false);
        }

        private static string MergeCookies(string original, string extra)
        {
            var dict = new Dictionary<string, string>();
            foreach (var part in (original + "; " + extra).Split(';'))
            {
                var kv = part.Trim().Split('=');
                if (kv.Length >= 2 && !string.IsNullOrWhiteSpace(kv[0]))
                    dict[kv[0].Trim()] = kv[1].Trim();
            }
            return string.Join("; ", dict.Select(p => p.Key + "=" + p.Value));
        }

        /// <summary>
        /// 标签规范化：B 站 tag 字段只认英文逗号分隔。
        /// 把 ; ； 、 | 换行 等统一换成逗号，去空、去重，最多 10 个。
        /// </summary>
        internal static string NormalizeTags(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            var parts = raw!.Split(
                new[] { ';', '；', ',', '，', '、', '|', '/', '\n', '\r', '\t' },
                StringSplitOptions.RemoveEmptyEntries);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var p in parts)
            {
                var t = p.Trim();
                if (t.Length == 0 || !seen.Add(t)) continue;
                list.Add(t);
                if (list.Count >= 10) break;
            }
            return string.Join(",", list);
        }

        /// <summary>上传单个文件；超过 B 站 16GB 限制时按时间拆成多个分 P。</summary>
        private static async Task<List<UploadedVideoPart>> UploadVideoPartsAsync(
            BiliUploadService svc, string path, string label,
            IProgress<string>? status, IProgress<double>? progress, CancellationToken ct)
        {
            var result = new List<UploadedVideoPart>();
            var size = new FileInfo(path).Length;
            if (size <= BiliUploadService.MaxVideoBytes)
            {
                status?.Report("上传【" + label + "】");
                var (fn, cid) = await svc.UploadVideoAsync(path, progress, ct).ConfigureAwait(false);
                result.Add(new UploadedVideoPart { Filename = fn, Cid = cid, Title = label, Desc = string.Empty });
                return result;
            }

            var duration = MediaProbe.Probe(path)?.DurationSec ?? 0;
            if (duration <= 0)
                throw new VideoTooLargeException(path, size);

            const long targetBytes = 8L * 1024 * 1024 * 1024;
            var preferredCount = Math.Max(2, (int)Math.Ceiling(size / (double)targetBytes));
            // 大于 4GB 的 MP4 需要 64 位 ffmpeg；miniffmpeg 会报 Invalid data。
            var ffmpeg = VideoCompressService.FfmpegPath;
            // B 站对分 P 更稳定地接受 MP4；FLV 源也用 copy 重新封装成 MP4，
            // 避免部分分片在 B 站侧被判定为不可识别。
            var ext = ".mp4";
            var tempDir = Path.Combine(Maintenance.Parts,
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                for (var splitAttempt = 0; splitAttempt < 3; splitAttempt++)
                {
                    var count = preferredCount + splitAttempt * 2;
                    var partSeconds = duration / count;
                    var retry = false;
                    for (var i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var partPath = Path.Combine(tempDir, "part" + (i + 1) + ext);
                        if (File.Exists(partPath)) File.Delete(partPath);
                        var start = i * partSeconds;
                        var length = Math.Min(partSeconds, Math.Max(0, duration - start));
                        var args = "-hide_banner -loglevel error -y " +
                                   (splitAttempt == 0
                                       ? "-ss " + start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                                         " -i \"" + path + "\""
                                       : "-i \"" + path + "\" -ss " +
                                         start.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)) +
                                   " -t " +
                                   length.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) +
                                   " -c copy -avoid_negative_ts make_zero \"" + partPath + "\"";
                        var run = await Cli.Wrap(ffmpeg)
                            .WithValidation(CommandResultValidation.None)
                            .WithWorkingDirectory(Path.GetDirectoryName(ffmpeg)!)
                            .WithArguments(args)
                            .ExecuteBufferedAsync(ct).ConfigureAwait(false);

                        var partDuration = File.Exists(partPath)
                            ? MediaProbe.Probe(partPath)?.DurationSec ?? 0
                            : 0;
                        if (partDuration <= 0.5)
                            logger.Warning("[上传] 分段探测时长异常，继续按文件大小校验 {Part}", partPath);
                        if (run.ExitCode != 0 || !File.Exists(partPath) ||
                            new FileInfo(partPath).Length == 0 ||
                            new FileInfo(partPath).Length > BiliUploadService.MaxVideoBytes)
                        {
                            retry = true;
                            break;
                        }

                        var title = label + "Part" + (i + 1);
                        status?.Report("上传【" + title + "】");
                        // Temporary split paths change on every retry. Identify the exact source and cut instead.
                        var identity = CompressionCheckpoint.Identity(path) + "|split-v1|" + splitAttempt + "|" + count + "|" + i;
                        var (fn, cid) = await svc.UploadFileAsync(partPath, progress, ct, identity).ConfigureAwait(false);
                        result.Add(new UploadedVideoPart { Filename = fn, Cid = cid, Title = title, Desc = string.Empty });
                        try { File.Delete(partPath); } catch { }
                    }
                    if (!retry) break;
                    // 上一次拆分的分片仍过大或无法识别：清空临时文件，增加分片数重试。
                    foreach (var old in Directory.EnumerateFiles(tempDir, "part*.mp4")) {
                        try { File.Delete(old); } catch { }
                    }
                    result.Clear();
                    if (splitAttempt == 2)
                        throw new Exception("分段上传失败：无法生成合规的视频分段，请检查源文件时长/编码");
                }
            }
            finally
            {
                Maintenance.CompleteParts(tempDir);
            }
            return result;
        }

        private static void EnsureWithinLimit(string path)
        {
            if (!File.Exists(path)) return;
            var length = new FileInfo(path).Length;
            if (length > BiliUploadService.MaxVideoBytes)
                throw new VideoTooLargeException(path, length);
        }

        private static void CheckAllWithinLimit(params string?[] paths)
        {
            foreach (var p in paths)
            {
                if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) continue;
                var len = new FileInfo(p).Length;
                if (len > BiliUploadService.MaxVideoBytes)
                    throw new VideoTooLargeException(p!, len);
            }
        }

        /// <summary>按后缀找同目录下任意容器的文件（mp4/mkv/flv/ts）。</summary>
        internal static bool CompleteWithoutOriginal(string directory,string stem)
        {
            var clean=FindVariant(directory,stem,"【纯净版】");
            var dan=FindVariant(directory,stem,"【弹幕版】");
            if (clean==null || (File.Exists(Path.Combine(directory,stem+".ass")) && dan==null)) return false;
            if (!IsUsableVideo(clean)) return false;
            return dan==null || CompressRecoveryService.IsFullVideo(clean,dan);
        }

        private static bool IsUsableVideo(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length <= 0) return false;
                var probe=MediaProbe.Probe(path);
                return probe!=null && !string.IsNullOrEmpty(probe.VideoCodec) && probe.DurationSec>=.5;
            }
            catch { return false; }
        }

        internal static string? FindVariant(string dir, string baseName, string suffix)
        {
            foreach (var ext in new[] { ".mp4", ".mkv", ".flv", ".ts" })
            {
                var p = Path.Combine(dir, baseName + suffix + ext);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public static bool HasFangzhuang(string flvPath)
        {
            var dir = Path.GetDirectoryName(flvPath) ?? string.Empty;
            return RecordingIntro(dir) != null;
        }

        internal static string? RecordingIntro(string dir)
        {
            var folder = Path.GetDirectoryName(dir) ?? dir;
            var tag = RecordingGroupTagService.Load(dir);
            if (tag?.Kind == "团播" && tag.Members.Count == 3 &&
                new[] { "贝拉", "嘉然", "乃琳" }.All(n => tag.Members.Contains(n)))
            {
                var clip = Path.Combine(Path.GetDirectoryName(folder) ?? folder, "A-SOUL团播防撞", "防撞.mp4");
                if (File.Exists(clip)) return clip;
            }
            var local = FindFangzhuang(folder);
            if (local != null) return local;
            // Shared intros must match this room exactly. Never pick the first video
            // in a collection or guess by partial streamer names.
            var root = Path.GetDirectoryName(folder);
            if (root == null || !RecordingArchive.Room(folder, out var roomId)) return null;
            var shared = Path.Combine(root, "防撞");
            var name = Path.GetFileName(folder).Split(new[]{'-'},2)[1];
            var alias = roomId switch {
                22632424 => "贝拉", 22637261 => "嘉然", 22625027 => "乃琳",
                30849777 => "心宜", 30858592 => "思诺", _ => ""
            };
            foreach (var key in new[]{ roomId.ToString(), name, alias }) {
                if (string.IsNullOrWhiteSpace(key)) continue;
                var file = Path.Combine(shared, key + "防撞.mp4");
                if (File.Exists(file) && new FileInfo(file).Length > 0) return file;
            }
            return null;
        }

        private static string? FindFangzhuang(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return null;
                foreach (var f in Directory.EnumerateFiles(folder, "*.mp4", SearchOption.TopDirectoryOnly))
                    if (Path.GetFileName(f).Contains("防撞")) return f;
            }
            catch (Exception ex) { logger.Debug(ex, "[上传] 查找防撞文件失败"); }
            return null;
        }

        private const string DescriptionFileName = "简介.txt";

        internal static string ReadDescriptionTxt(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) return string.Empty;
                var path = Path.Combine(folder, DescriptionFileName);
                return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
            }
            catch (Exception ex) { logger.Debug(ex, "[上传] 读取简介失败"); }
            return string.Empty;
        }

    }
}
