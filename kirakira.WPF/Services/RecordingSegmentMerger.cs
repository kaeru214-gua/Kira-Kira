using System;
using System.Collections.Generic;
using System.Diagnostics;
using CliWrap;
using CliWrap.Buffered;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>
    /// 同一场直播因 CDN 断流产生的多个 FLV，在最后一次写入结束后自动拼接。
    /// </summary>
    public static class RecordingSegmentMerger
    {
        private sealed class Segment
        {
            public string Path { get; set; } = "";
            public DateTime Open { get; set; }
            public DateTime Close { get; set; }
            public double Duration { get; set; }
            public long Length,Modified;
            public long ChatLength=-1,ChatModified;
            public bool ChatUnchanged(){
                var xml=new FileInfo(DanmakuPath);
                return xml.Exists?xml.Length==ChatLength&&xml.LastWriteTimeUtc.Ticks==ChatModified:ChatLength<0;
            }
            public double Offset;
            public string DanmakuPath => System.IO.Path.ChangeExtension(this.Path, ".xml");
        }

        private sealed class Batch
        {
            public string OutputDirectory { get; set; } = "";
            public Func<bool>? IsLive { get; set; }
            public Func<string, Task>? Process { get; set; }
            public List<Segment> Segments { get; } = new();
            public CancellationTokenSource Delay { get; set; } = new();
        }

        private static readonly ILogger Logger = Log.ForContext(typeof(RecordingSegmentMerger));
        private static readonly Dictionary<string, Batch> Batches = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new();
        static readonly Dictionary<string,(long bytes,long ticks,double duration)> durationCache=new(StringComparer.OrdinalIgnoreCase);
        static double ClosedDuration(string path){
            var f=new FileInfo(path);
            if(durationCache.TryGetValue(path,out var item)&&item.bytes==f.Length&&item.ticks==f.LastWriteTimeUtc.Ticks)return item.duration;
            double duration=GetFlvDurationSeconds(path);
            if(durationCache.Count>=512)durationCache.Clear();
            durationCache[path]=(f.Length,f.LastWriteTimeUtc.Ticks,duration);
            return duration;
        }
        private static readonly SemaphoreSlim MergeGate = new(1,1);
        private static bool Waiting(string folder){
            lock(Gate)return Batches.Values.Any(x=>StringComparer.OrdinalIgnoreCase.Equals(x.OutputDirectory,folder));
        }
        internal static bool SameSession(DateTime open,DateTime close,double seconds,DateTime next)
            => next - (seconds>0 && close<=open ? open.AddSeconds(seconds) : close) <= TimeSpan.FromMinutes(15);


        public sealed class ExistingMergeResult
        {
            public string MergedPath { get; set; } = "";
            public string TitleFolder { get; set; } = "";
            public DateTime Open { get; set; }
        }

        /// <summary>
        /// 启动时扫描最近的录制文件夹，把断流重连留下的多个 FLV 补合并。
        /// 已经存在 -merged- 文件的目录会跳过，避免重复处理。
        /// </summary>
        public static async Task<IReadOnlyList<ExistingMergeResult>> MergeExistingRecentAsync(
            string root, TimeSpan maxAge, Func<string, bool>? skipRoom = null)
        {
            await MergeGate.WaitAsync().ConfigureAwait(false);
            try{return await ScanClosed(root,maxAge,skipRoom).ConfigureAwait(false);}
            finally{MergeGate.Release();}
        }

        private static async Task<IReadOnlyList<ExistingMergeResult>> ScanClosed(string root,TimeSpan maxAge,Func<string,bool>? skipRoom)
        {
            var results = new List<ExistingMergeResult>();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return results;
            var cutoff = maxAge == TimeSpan.MaxValue ? DateTime.MinValue : DateTime.Now - maxAge;
            foreach (var streamerDir in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (!RecordingArchive.Room(streamerDir, out _) || skipRoom?.Invoke(streamerDir) == true) continue;
                    foreach (var titleDir in Directory.EnumerateDirectories(streamerDir))
                    {
                        try{
                        if (Waiting(titleDir) || !RecordingArchive.Session(titleDir) || Directory.GetLastWriteTime(titleDir) < cutoff) continue;
                        var files = Directory.EnumerateFiles(titleDir, "*.flv", SearchOption.TopDirectoryOnly)
                            .Where(p => CompressRecoveryService.IsRecording(p) && !RecordingRepair.IsFixedPart(p))
                            .Where(p => Path.GetFileName(p).IndexOf("-merged-", StringComparison.OrdinalIgnoreCase) < 0)
                            .Select(p => new { Path = p, Open = ParseFileOpenTime(p) })
                            .Where(x => x.Open != null)
                            .OrderBy(x => x.Open)
                            .ToList();
                        // A merged recording with no remaining fragments needs no tag-by-tag rescan.
                        if (files.Count == 0) continue;
                        if (files.Count<2 || files.Any(x=>File.GetLastWriteTimeUtc(x.Path)>DateTime.UtcNow.AddMinutes(-2))) continue;
                        var completed = Directory.EnumerateFiles(titleDir,"*-merged-*.flv")
                            .Where(CompressRecoveryService.IsRecording).Select(p=>Path.GetFileNameWithoutExtension(p)).ToArray();
                        // Ignore fragments that already belong to a merged session, but not later shows with the same title.
                        var segments = files.Select(x => new Segment
                        {
                            Path = x.Path,
                            Open = x.Open!.Value,
                            Close = x.Open!.Value,
                            Duration = ClosedDuration(x.Path),
                        }).ToList();

                        foreach (var group in GroupSegments(segments))
                        {
                            if(completed.Any(name=>group.Any(f=>name.StartsWith(Path.GetFileNameWithoutExtension(f.Path)+"-merged-",StringComparison.OrdinalIgnoreCase))))continue;
                            if (group.Count < 2 || Waiting(titleDir) || skipRoom?.Invoke(streamerDir)==true) continue;
                            if(group.Any(s=>s.Duration<=0 || File.Exists(Path.ChangeExtension(s.Path,".mp4")) ||
                                UploadHistoryStore.Confirmation(s.Path)!=null ||
                                Directory.EnumerateFiles(titleDir).Any(p=>Path.GetFileName(p).StartsWith(Path.GetFileNameWithoutExtension(s.Path)+"【",StringComparison.OrdinalIgnoreCase))))continue;
                            var merged = Path.Combine(titleDir,
                                Path.GetFileNameWithoutExtension(group[0].Path) + "-merged-" +
                                DateTime.Now.ToString("HHmmss") + ".flv");
                            if (File.Exists(merged)) continue;
                            if (!await ConcatAsync(group, merged).ConfigureAwait(false)) continue;
                            await DeleteOriginalSegments(group, merged).ConfigureAwait(false);
                            Logger.Information("[合并] 已补合并历史分段：{Merged}", merged);
                            results.Add(new ExistingMergeResult
                            {
                                MergedPath = merged,
                                TitleFolder = titleDir,
                                Open = group[0].Open,
                            });
                        }
                        }catch(Exception ex){Logger.Warning(ex,"无法处理该场录播，继续下一场 {Dir}",titleDir);}
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning(ex, "[合并] 扫描历史分段失败：{Dir}", streamerDir);
                }
            }
            return results;
        }

        private static DateTime? ParseFileOpenTime(string path)
        {
            var match = Regex.Match(Path.GetFileName(path), @"-(\d{8})-(\d{6})-");
            if (!match.Success) return null;
            return DateTime.TryParseExact(match.Groups[1].Value + match.Groups[2].Value,
                "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time
                : null;
        }

        private static double GetFlvDurationSeconds(string path)
        {
            try
            {
                using var stream = File.OpenRead(path);
                var header = new byte[13];
                if (stream.Read(header, 0, 13) != 13) return 0;
                var tag = new byte[11];
                double max = 0;
                while (stream.Position + 11 <= stream.Length)
                {
                    if (stream.Read(tag, 0, 11) != 11) break;
                    var size = (tag[1] << 16) | (tag[2] << 8) | tag[3];
                    if (stream.Position + size + 4 > stream.Length) break;
                    var ts = (tag[4] << 16) | (tag[5] << 8) | tag[6] | (tag[7] << 24);
                    if (ts > max) max = ts;
                    stream.Seek(size + 4, SeekOrigin.Current);
                }
                return max / 1000.0;
            }
            catch { return 0; }
        }

        public static void Enqueue(string flvPath, DateTime open, DateTime close, double duration,
            string groupKey, Func<bool>? isLive, Func<string, Task> process)
        {
            if (!File.Exists(flvPath)) return;
            var directory = Path.GetDirectoryName(flvPath) ?? "";
            lock (Gate)
            {
                if (!Batches.TryGetValue(groupKey, out var batch))
                {
                    batch = new Batch { OutputDirectory = directory };
                    Batches[groupKey] = batch;
                }
                batch.IsLive = isLive;
                batch.Process = process;
                batch.Segments.RemoveAll(s => string.Equals(s.Path, flvPath, StringComparison.OrdinalIgnoreCase));
                batch.Segments.Add(new Segment
                {
                    Path = flvPath,
                    Open = open,
                    Close = close,
                    Duration = duration,
                });
                batch.Delay.Cancel();
                batch.Delay = new CancellationTokenSource();
                var token = batch.Delay.Token;
                Logger.Information("[合并] 已收到分段 {Path}，当前批次 {Count} 段", flvPath, batch.Segments.Count);
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(20), token);
                        // 直播持续时只保留分段，不启动整场压制。
                        while (batch.IsLive?.Invoke() == true)
                        {
                            await Task.Delay(TimeSpan.FromSeconds(5), token);
                            if (batch.IsLive?.Invoke() != true) await Task.Delay(TimeSpan.FromSeconds(20), token);
                        }
                        await FlushAsync(groupKey, process, batch, token);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Logger.Warning(ex, "自动合并录制分段失败"); }
                });
            }
        }

        private static async Task FlushAsync(string groupKey, Func<string, Task>? process = null,Batch? expected=null,CancellationToken token=default)
        {
            await MergeGate.WaitAsync(token).ConfigureAwait(false);
            try{await FlushLocked(groupKey,process,expected,token).ConfigureAwait(false);}
            finally{MergeGate.Release();}
        }
        private static async Task FlushLocked(string groupKey, Func<string,Task>? process,Batch? expected,CancellationToken token)
        {
            List<Segment> segments;
            string directory;
            Func<string, Task>? batchProcess;
            lock (Gate)
            {
                if (!Batches.TryGetValue(groupKey, out var batch)) return;
                if(token.IsCancellationRequested || expected!=null&&expected!=batch)return;
                Batches.Remove(groupKey);
                directory = batch.OutputDirectory;
                batchProcess = batch.Process;
                segments = batch.Segments.OrderBy(s => s.Open).ToList();
            }
            process ??= batchProcess;
            if (process == null) return;
            Logger.Information("[合并] 开始处理 {Count} 个分段", segments.Count);

            foreach (var group in GroupSegments(segments))
            {
                if (group.Count == 1)
                {
                    await process(group[0].Path);
                    continue;
                }

                var merged = Path.Combine(directory,
                    Path.GetFileNameWithoutExtension(group[0].Path) + "-merged-" + DateTime.Now.ToString("HHmmss") + ".flv");
                if (await ConcatAsync(group, merged))
                {
                    await DeleteOriginalSegments(group, merged).ConfigureAwait(false);
                    Logger.Information("录制分段已合并：{Merged}", merged);
                    await process(merged);
                }
                else
                {
                    foreach (var segment in group)
                        UploadHistoryStore.Record(segment.Path,r=>r.Quality="合并未通过，保留原片待检查");
                }
            }
        }

        public static void FlushRoom(int roomId)
        {
            List<string> keys;
            lock (Gate)
            {
                var prefix = "room-" + roomId + "|";
                keys = Batches.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
                foreach (var key in keys)
                {
                    if (Batches.TryGetValue(key, out var batch))
                        batch.Delay.Cancel();
                }
            }
            foreach (var key in keys)
                _ = Task.Run(() => FlushAsync(key));
        }

        internal static void MergeChat(string[] paths,double[] offsets,string target)
        {
            if(paths.Length!=offsets.Length)throw new ArgumentException("分段时间数量不一致");
            XDocument? result=null;
            for(int i=0;i<paths.Length;i++){
                if(!File.Exists(paths[i]))continue;
                var doc=XDocument.Load(paths[i]);
                var root=doc.Root??throw new InvalidDataException("弹幕 XML 不完整");
                bool initial=result==null;
                if(initial)result=doc;
                foreach(var item in root.Elements().ToArray()){
                    bool comment=item.Name.LocalName=="d";
                    var stamp=item.Attribute(comment?"p":"ts");
                    if(stamp==null){
                        if(comment||item.Name.LocalName is "gift" or "sc" or "guard")throw new InvalidDataException("互动记录缺少时间");
                        continue;
                    }
                    var parts=comment?stamp.Value.Split(','):new[]{stamp.Value.Replace(',','.')};
                    if(!double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double time)||double.IsNaN(time)||double.IsInfinity(time))
                        throw new InvalidDataException("互动时间无效");
                    parts[0]=(time+offsets[i]).ToString("0.000",CultureInfo.InvariantCulture);
                    stamp.Value=string.Join(",",parts);
                    if(!initial)result!.Root!.Add(new XElement(item));
                }
            }
            if(result!=null){
                using var file=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                result.Save(file);
            }
        }

        /// <summary>合并结果校验通过后，删除未合并的分段视频和弹幕，避免重复占用空间。</summary>
        private static async Task DeleteOriginalSegments(IReadOnlyList<Segment> segments, string mergedFlv)
        {
            double gap=0;
            for(int i=1;i<segments.Count;i++){
                var previous=segments[i-1];
                if(previous.Duration>0)gap+=Math.Max(0,(segments[i].Open-previous.Open).TotalSeconds-previous.Duration);
            }
            UploadHistoryStore.Record(mergedFlv,r=>r.Quality=$"合并 {segments.Count} 段 · 分段间隔估计 {gap:0.0} 秒（含正常分段）");
            // An active watcher can still be reading the old file for its final detection pass.
            while (segments.Any(s => SongCut.IsFollowing(s.Path)))
                await Task.Delay(500).ConfigureAwait(false);
            var mergedXml = Path.ChangeExtension(mergedFlv, ".xml");
            var hasMergedXml = File.Exists(mergedXml) && new FileInfo(mergedXml).Length > 0;
            foreach (var segment in segments)
            {
                var original=new FileInfo(segment.Path);
                if(!original.Exists||original.Length!=segment.Length||original.LastWriteTimeUtc.Ticks!=segment.Modified)continue;
                // A pre-existing MP4 or manually edited ASS is not a validated merge input.
                foreach (var ext in new[] { ".flv", ".xml" })
                {
                    if (ext == ".xml" && (!hasMergedXml || !segment.ChatUnchanged())) continue;
                    var path = Path.ChangeExtension(segment.Path, ext);
                    if (string.Equals(path, mergedFlv, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(path, mergedXml, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        if (File.Exists(path)) File.Delete(path);
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug(ex, "[合并] 删除旧分段失败：{Path}", path);
                    }
                }
            }
        }

        private static IEnumerable<List<Segment>> GroupSegments(IReadOnlyList<Segment> segments)
        {
            var group = new List<Segment>();
            foreach (var segment in segments)
            {
                if (group.Count > 0 && !SameSession(group.Last().Open,group.Last().Close,group.Last().Duration,segment.Open))
                {
                    yield return group;
                    group = new List<Segment>();
                }
                group.Add(segment);
            }
            if (group.Count > 0) yield return group;
        }

        private static async Task<bool> ConcatAsync(IReadOnlyList<Segment> segments, string merged)
        {
            var staging=Path.ChangeExtension(merged,"partial."+Guid.NewGuid().ToString("N")+".flv");
            var xml=Path.ChangeExtension(staging,".xml");
            var finalXml=Path.ChangeExtension(merged,".xml");
            bool movedXml=false;
            try
            {
                if(File.Exists(merged)||File.Exists(finalXml))return false;
                foreach(var s in segments){
                    var source=new FileInfo(s.Path);
                    if(source.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
                    s.Length=source.Length;s.Modified=source.LastWriteTimeUtc.Ticks;
                    var chat=new FileInfo(s.DanmakuPath);
                    if(chat.Exists){s.ChatLength=chat.Length;s.ChatModified=chat.LastWriteTimeUtc.Ticks;}
                }
                if(!WorkCapacity.Available(staging,segments.Sum(x=>x.Length)))throw new IOException("合并空间不足，原片已保留");
                await Task.Run(()=>ConcatFlv(segments,staging)).ConfigureAwait(false);
                MergeChat(segments.Select(x=>x.DanmakuPath).ToArray(),segments.Select(x=>x.Offset).ToArray(),xml);
                var expected=segments.Sum(x=>x.Duration);
                if(expected<=0 || Math.Abs(GetFlvDurationSeconds(staging)-expected)>Math.Max(.5,segments.Count*.1))
                    throw new InvalidDataException("合并时长不符");
                var probe=await MediaCommand.Create(new[]{"-nostdin","-v","error","-xerror","-i",staging,"-map","0:v:0","-map","0:a?","-c","copy","-f","null","-"})
                    .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync().ConfigureAwait(false);
                if(probe.ExitCode!=0||!string.IsNullOrWhiteSpace(probe.StandardError))throw new InvalidDataException("音视频流检查失败"+probe.StandardError);
                foreach(var s in segments){
                    var info=new FileInfo(s.Path);
                    if(info.Length!=s.Length||info.LastWriteTimeUtc.Ticks!=s.Modified||!s.ChatUnchanged())throw new IOException("分段仍有变动");
                }
                if(File.Exists(xml)){File.Move(xml,finalXml);movedXml=true;}
                File.Move(staging,merged);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "FLV 分段合并失败，保留原片");
                if(movedXml&&!File.Exists(merged))try{File.Delete(finalXml);}catch(IOException){}
                return false;
            }
            finally{
                foreach(var path in new[]{staging,xml})try{File.Delete(path);}catch(Exception ex){Logger.Debug(ex,"临时分段待清理");}
            }
        }

        private static void ConcatFlv(IReadOnlyList<Segment> segments, string outputPath)
        {
            using var output = new FileStream(outputPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            long offsetMs = 0;
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                using var input = File.OpenRead(segment.Path);
                if (input.Length < 13) throw new InvalidDataException("FLV 文件过短");
                var header = new byte[9];
                if (input.Read(header, 0, header.Length) != header.Length ||
                    header[0] != (byte)'F' || header[1] != (byte)'L' || header[2] != (byte)'V')
                    throw new InvalidDataException("不是有效的 FLV 文件");

                if (index == 0)
                {
                    output.Write(header, 0, header.Length);
                    var previous0 = new byte[4];
                    if (input.Read(previous0, 0, 4) != 4) throw new InvalidDataException("FLV 头不完整");
                    output.Write(previous0, 0, 4);
                }
                else
                {
                    // 跳过 header + PreviousTagSize0。
                    input.Seek(13, SeekOrigin.Begin);
                }

                var tagHeader = new byte[11];
                var dataBuffer = new byte[64 * 1024];
                segment.Offset=offsetMs/1000d;
                long maxTimestamp=0;
                bool video=false;
                var previous=new byte[4];
                while (input.Position + 11 <= input.Length)
                {
                    if (input.Read(tagHeader, 0, 11) != 11) throw new EndOfStreamException();
                    var tagType = tagHeader[0];
                    var dataSize = (tagHeader[1] << 16) | (tagHeader[2] << 8) | tagHeader[3];
                    if (input.Position + dataSize + 4 > input.Length)throw new EndOfStreamException("分段尾部不完整");
                    if(tagType==9&&dataSize>0)video=true;

                    long timestamp = (uint)((tagHeader[4] << 16) | (tagHeader[5] << 8) | tagHeader[6] |
                                    (tagHeader[7] << 24));
                    maxTimestamp = Math.Max(maxTimestamp, timestamp);

                    // 后续分段重复的脚本元数据会覆盖时长，跳过。
                    if (!(index > 0 && tagType == 18))
                    {
                        var adjusted = (long)Math.Round((double)(timestamp + offsetMs));
                        adjusted = Math.Max(0, Math.Min(0xFFFFFFFFL, adjusted));
                        tagHeader[4] = (byte)((adjusted >> 16) & 0xFF);
                        tagHeader[5] = (byte)((adjusted >> 8) & 0xFF);
                        tagHeader[6] = (byte)(adjusted & 0xFF);
                        tagHeader[7] = (byte)((adjusted >> 24) & 0xFF);
                        output.Write(tagHeader, 0, 11);

                        var remaining = dataSize;
                        while (remaining > 0)
                        {
                            var read = input.Read(dataBuffer, 0, Math.Min(dataBuffer.Length, remaining));
                            if (read <= 0) throw new EndOfStreamException("FLV tag 数据不完整");
                            output.Write(dataBuffer, 0, read);
                            remaining -= read;
                        }
                    }
                    else
                    {
                        input.Seek(dataSize, SeekOrigin.Current);
                    }

                    if (input.Read(previous, 0, 4) != 4 || ((previous[0]<<24)|(previous[1]<<16)|(previous[2]<<8)|previous[3])!=dataSize+11)
                        throw new InvalidDataException("分段标签长度异常");
                    if (!(index > 0 && tagType == 18))
                        output.Write(previous, 0, 4);
                }

                if(!video||maxTimestamp<1||input.Position!=input.Length)throw new InvalidDataException("分段缺少画面或尾部不完整");
                if(segment.Duration>0&&Math.Abs(segment.Duration-maxTimestamp/1000d)>Math.Max(2,segment.Duration*.02))
                    throw new InvalidDataException("分段时长与录制记录不符");
                segment.Duration=maxTimestamp/1000d;
                offsetMs+=maxTimestamp+1;
            }
        }
    }
}
