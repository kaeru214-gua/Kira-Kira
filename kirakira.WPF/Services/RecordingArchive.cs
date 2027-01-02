#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Serilog;

namespace kirakira.WPF.Services
{
    internal static class RecordingArchive
    {
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
        internal static bool Room(string dir, out long id)
        {
            var parts = Path.GetFileName(dir).Split(new[] {'-'}, 2);
            return long.TryParse(parts[0],out id) && id > 0 && parts.Length == 2 && parts[1].Trim(' ','.').Length > 0 && Plain(dir);
        }
        internal static bool Session(string dir)
        {
            var name = Path.GetFileName(dir);
            return name != "时间轴切片" && name != "歌舞切片" && !name.StartsWith(".") && Plain(dir);
        }
        // An older upload can finish while the same room is recording a different show.
        // If no active path is known, wait until we can positively distinguish the sessions.
        internal static bool ProtectActiveSession(string input,string? active)
        {
            if(string.IsNullOrWhiteSpace(active) || !Path.IsPathRooted(active))return true;
            var a=Path.GetDirectoryName(Path.GetFullPath(input));
            var b=Path.GetDirectoryName(Path.GetFullPath(active));
            if(string.IsNullOrEmpty(a)||string.IsNullOrEmpty(b)||!File.Exists(active))return true;
            if(string.Equals(a,b,StringComparison.OrdinalIgnoreCase))return true;
            return !string.Equals(Path.GetDirectoryName(a),Path.GetDirectoryName(b),StringComparison.OrdinalIgnoreCase)
                || !Session(b);
        }
        internal static bool IsComplete(string source)
        {
            var dir = Path.GetDirectoryName(source)!;
            var stem = Path.GetFileNameWithoutExtension(source);
            return CompressRecoveryService.HasVariant(source, dir, stem, "【纯净版】") &&
                (!File.Exists(Path.ChangeExtension(source,".ass")) ||
                    CompressRecoveryService.HasVariant(source,dir,stem,"【弹幕版】"));
        }
        // Never overwrite a pre-existing archive or expose a partially copied session.
        static bool Same(string a, string b)
        {
            if (!File.Exists(b) || !Plain(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
            using var hash = SHA256.Create();
            using var x = File.OpenRead(a);
            using var y = File.OpenRead(b);
            return hash.ComputeHash(x).SequenceEqual(hash.ComputeHash(y));
        }

        private static string Store(string root, string anchor, string title, string video, string ass)
        {
            var parent = Directory.CreateDirectory(Path.Combine(root,anchor)).FullName;
            if (!Plain(parent)) throw new IOException("素材目录包含链接");
            var date = UploadPendingService.RecordingStart(video,video).LocalDateTime;
            if(MaterialSettings.ByMonth){
                foreach(var part in new[]{date.ToString("yyyy",System.Globalization.CultureInfo.InvariantCulture),date.ToString("MM",System.Globalization.CultureInfo.InvariantCulture)}){
                    parent=Directory.CreateDirectory(Path.Combine(parent,part)).FullName;
                    if(!Plain(parent))throw new IOException("素材目录包含链接");
                }
            }
            var name = date.ToString("yyyy-MM-dd HH-mm-ss",System.Globalization.CultureInfo.InvariantCulture)+" "+title;
            var target = Path.Combine(parent,name);
            bool Matches(string dir) => Plain(dir) && Same(ass,Path.Combine(dir,"直播弹幕.ass")) &&
                Same(video,Path.Combine(dir,"直播录像.mp4"));
            for(int n=2; Directory.Exists(target); ++n)
            {
                if (Matches(target)) return target;
                target = Path.Combine(parent,name+" ("+n+")");
            }
            if(!WorkCapacity.Available(target,new FileInfo(video).Length+new FileInfo(ass).Length))throw new IOException("素材盘空间不足，原片已保留");
            var stage = Path.Combine(parent,".saving-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                File.Copy(video,Path.Combine(stage,"直播录像.mp4"));
                File.Copy(ass,Path.Combine(stage,"直播弹幕.ass"));
                if (!Matches(stage)) throw new IOException("素材副本校验失败");
                Directory.Move(stage,target);
                Log.Information("[素材] 归档完成 {Folder}",target);
                return target;
            }
            finally
            {
                if (Directory.Exists(stage) && Plain(stage))
                {
                    File.Delete(Path.Combine(stage,"直播录像.mp4"));
                    File.Delete(Path.Combine(stage,"直播弹幕.ass"));
                    Directory.Delete(stage,false);
                }
            }
        }

        internal static async Task Finish(string work, string input, Func<long,bool> busy)
        {
            if(string.IsNullOrWhiteSpace(work)||!File.Exists(input))return;
            try{
            var parent=new FileInfo(input).Directory;
            if(parent?.Parent==null||!Room(parent.Parent.FullName,out var roomId))return;
            bool marked=UploadHistoryStore.Contains(roomId,parent.FullName,Path.GetFileNameWithoutExtension(input));
            if(!await UploadHistoryStore.Verify(input,marked).ConfigureAwait(false))return;
            }catch(Exception ex){Log.Warning(ex,"场次复核失败，保留源文件");return;}
            using var claim=UploadHistoryStore.Reserve(input);
            if(claim==null)return;
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(() => {
                    if (string.IsNullOrWhiteSpace(work) || !File.Exists(input) || !CompressRecoveryService.IsRecording(input)) return;
                    var folder = new FileInfo(input).Directory!;
                    var room = folder.Parent;
                    if (room?.Parent == null || !string.Equals(room.Parent.FullName,Path.GetFullPath(work).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) ||
                        !Room(room.FullName,out var id) || !Session(folder.FullName) || !Plain(work)) return;
                    var stem = Path.GetFileNameWithoutExtension(input);
                    if (!Regex.IsMatch(stem,@"(?<!\d)20\d{6}[-_]\d{6}(?!\d)")) return;
                    var dir = folder.FullName;
                    var flv = Path.ChangeExtension(input,".flv");
                    var video = Path.ChangeExtension(input,".mp4");
                    var ass = Path.ChangeExtension(input,".ass");
                    var xml = Path.ChangeExtension(input,".xml");
                    var source = File.Exists(video) ? video : flv;
                    var keep = MaterialSettings.Enabled;
                    var root = MaterialSettings.ArchiveRoot;
                    var uploaded = UploadHistoryStore.Contains(id,dir,stem);
                    bool Blocked() => !UploadHistoryStore.Allowed(input,uploaded) || SongCut.IsFollowing(flv) || busy(id) || (BiliUploadSettings.AutoUploadEnabled && !uploaded) ||
                        (!uploaded && !VideoCompressSettings.Current.AutoCompressEnabled) ||
                        MaterialSettings.Enabled != keep || MaterialSettings.ArchiveRoot != root;
                    if (Blocked()) { Log.Debug("[素材] 场次占用或等待投稿，稍后复查 {File}",input); return; }
                    void Hold(string reason)=>UploadHistoryStore.Record(input,r=>r.Archive="待处理 · "+reason);
                    if (!IsComplete(source)) { Hold("请核对压制版本和时长"); Log.Debug("[素材] 版本不全或时长不符，保留原片 {File}",input); return; }
                    if (File.Exists(xml) && !File.Exists(ass)) { Hold("等待弹幕转换"); return; }
                    if (File.Exists(flv) && File.Exists(video) && !CompressRecoveryService.IsFullVideo(flv,video)) { Hold("转封装不完整，请检查 MP4"); return; }
                    var suffixes = new[] {"【纯净版】","【弹幕版】"};
                    var candidates = new[] {flv, video, xml, ass}.Concat(suffixes.SelectMany(s =>
                        new[]{".mp4",".mkv",".ts",".flv"}.Select(ext=>Path.Combine(dir,stem+s+ext))))
                        .ToArray();
                    var paths=candidates.Where(File.Exists).Select(p=>new FileInfo(p)).ToArray();
                    if (paths.Any(f=>!Plain(f.FullName))) return;
                    var snapshot = paths.Select(f=>(f.FullName,f.Length,f.LastWriteTimeUtc)).ToArray();
                    if (keep)
                    {
                        if (!MaterialSettings.Separate(root,work) || !File.Exists(video) || !File.Exists(ass) ||
                            !File.ReadLines(ass).Any(l=>l.Trim()=="[Events]")) { Hold("请核对独立素材目录、MP4 和弹幕文件"); return; }
                        var stored=Store(root!,room.Name.Split(new[]{'-'},2)[1],folder.Name,video,ass);
                        UploadHistoryStore.Record(input,r=>r.ArchiveFolder=stored);
                    }
                    bool Changed() => candidates.Count(File.Exists)!=snapshot.Length || snapshot.Any(f => !File.Exists(f.FullName) || !Plain(f.FullName) ||
                        new FileInfo(f.FullName).Length!=f.Length || File.GetLastWriteTimeUtc(f.FullName)!=f.LastWriteTimeUtc);
                    if(Blocked()||Changed())return;
                    // Check all handles before removing any file. Never recursively delete a shared title folder.
                    foreach(var f in snapshot)
                        using(File.Open(f.FullName,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                    if (Blocked()||Changed()) return;
                    foreach(var f in snapshot) File.Delete(f.FullName);
                    var remaining = Directory.GetFileSystemEntries(dir);
                    if (remaining.Length == 1 && Path.GetFileName(remaining[0])=="group_tag.json" && Plain(remaining[0]))
                        File.Delete(remaining[0]);
                    if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir,false);
                    UploadHistoryStore.Record(input,r=>r.Archive=keep?"素材已归档，源文件已清理":"已按设置清理");
                    Log.Information("[录播] 已清理本场文件 {File}",input);
                }).ConfigureAwait(false);
            }
            catch(Exception ex) { UploadHistoryStore.Record(input,r=>r.Archive="待处理 · 请检查文件占用、目录权限和空间"); Log.Warning(ex,"[素材] 归档或清理未完成，请检查路径和空间 {File}", input); }
            finally { Gate.Release(); }
        }
    }
}
