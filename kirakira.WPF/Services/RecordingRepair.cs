using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;
using Serilog;

namespace kirakira.WPF.Services
{
    internal static class RecordingRepair
    {
        static readonly SemaphoreSlim Gate = new SemaphoreSlim(1,1);
        static bool Present(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

        // Only defer failed automatic scans. A changed input or an explicit
        // repair is eligible immediately. Never move or remove a failed source.
        static readonly Dictionary<string,(string stamp,DateTime until)> failed =
            new Dictionary<string,(string,DateTime)>(StringComparer.OrdinalIgnoreCase);
        static string InputStamp(string path)
        {
            string Stamp(string name){
                var file=new FileInfo(name);
                return file.Exists?file.Length+"-"+file.LastWriteTimeUtc.Ticks:"-";
            }
            return Stamp(path)+"/"+Stamp(Path.ChangeExtension(path,".xml"))+"/"+Stamp(Path.ChangeExtension(path,".mp4"));
        }

        internal static bool IsFixedPart(string path) => System.Text.RegularExpressions.Regex.IsMatch(
            Path.GetFileName(path), @"\.fix_p[0-9]{3,}\.flv$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Completed repairs and merges can exist without a chat XML.
        // Raw fragments must wait for the recorder's segment merger.
        internal static async Task<IReadOnlyList<string>> Scan(string roomDirectory, bool subtitles)
        {
            var ready = new List<string>();
            var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            async Task Repair(string path)
            {
                if (!attempted.Add(path)) return;
                var stamp=InputStamp(path);
                lock(failed){
                    if(failed.TryGetValue(path,out var retry)&&retry.stamp==stamp&&retry.until>DateTime.UtcNow)return;
                    failed.Remove(path);
                }
                var mp4 = Path.ChangeExtension(path, ".mp4");
                var existed = Present(mp4);
                await Prepare(path, subtitles).ConfigureAwait(false);
                if (!Present(mp4) || (subtitles && Present(Path.ChangeExtension(path,".xml")) && !Present(Path.ChangeExtension(path,".ass"))))
                {
                    var after=InputStamp(path);
                    lock(failed){
                        if(failed.Count>=512)failed.Clear();
                        failed[path]=(after,DateTime.UtcNow.AddMinutes(30));
                    }
                    UploadHistoryStore.Record(path,r=>r.Remux=Present(mp4)?"弹幕转换失败，等待重试":"转封装失败，等待重试");
                }
                // Only our own validated, atomically moved MP4 can skip the settling delay.
                if (!existed && Present(mp4)) ready.Add(mp4);
            }
            foreach(var folder in Directory.GetDirectories(roomDirectory))
            {
                try
                {
                    if(!RecordingArchive.Session(folder))continue;
                    var files=Directory.GetFiles(folder,"*.flv").Where(CompressRecoveryService.IsRecording).ToArray();
                    var recordings = files.Where(p=>!IsFixedPart(p)).ToArray();
                    foreach(var path in files)
                    {
                        try
                        {
                            if(recordings.Length!=1 && !IsFixedPart(path) && Path.GetFileName(path).IndexOf("-merged-",StringComparison.OrdinalIgnoreCase)<0)continue;
                            if(!IsFixedPart(path) && !File.Exists(Path.ChangeExtension(path,".xml")) &&
                                Path.GetFileName(path).IndexOf("-merged-",StringComparison.OrdinalIgnoreCase)<0 &&
                                !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),@"20\d{6}-\d{6}"))continue;
                            var stamp=File.GetLastWriteTime(path);
                            if(stamp>DateTime.Now.AddMinutes(-1) || Present(Path.ChangeExtension(path,".mp4")))continue;
                            using(var video=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                                if(video.Length>0)await Repair(path).ConfigureAwait(false);
                        }
                        catch(Exception ex){Log.Warning(ex,"跳过当前录播文件，继续检查其他文件 {File}",path);}
                    }
                    if(recordings.Length>1)continue;
                    foreach(var xml in Directory.GetFiles(folder,"*.xml"))
                    {
                        try
                        {
                            if(CompressRecoveryService.IsTemporary(xml))continue;
                            var flv=Path.ChangeExtension(xml,".flv");
                            var mp4=Path.ChangeExtension(xml,".mp4");
                            if(File.Exists(flv) && !Present(mp4) && (IsFixedPart(flv) || Path.GetFileName(flv).IndexOf("-merged-",StringComparison.OrdinalIgnoreCase)>=0))continue;
                            var source=File.Exists(flv)?flv:mp4;
                            if(!File.Exists(source) || (Present(mp4) && (!subtitles || Present(Path.ChangeExtension(xml,".ass")))))continue;
                            var stamp=File.GetLastWriteTime(source);
                            if(stamp>DateTime.Now.AddMinutes(-1) || File.GetLastWriteTime(xml)>DateTime.Now.AddMinutes(-1))continue;
                            using(var video=File.Open(source,FileMode.Open,FileAccess.Read,FileShare.Read))
                            using(var chat=File.Open(xml,FileMode.Open,FileAccess.Read,FileShare.Read))
                            {
                                if(video.Length==0 || chat.Length==0)continue;
                                await Repair(flv).ConfigureAwait(false);
                            }
                        }
                        catch(Exception ex){Log.Warning(ex,"跳过当前录播文件，继续检查其他文件 {File}",xml);}
                    }
                }
                catch(Exception ex){Log.Warning(ex,"录播补处理失败 {Folder}",folder);}
            }
            return ready;
        }

        internal static async Task Prepare(string flv,bool subtitles,CancellationToken token=default)
        {
            await Gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var mp4=Path.ChangeExtension(flv,".mp4");
                if(Present(flv)||Present(mp4))UploadHistoryStore.Record(flv,r=>r.Recording=IsFixedPart(flv)?"已修复分段":"已有录播");
                if(File.Exists(flv) && !Present(mp4))
                    await Produce(mp4,async temp=>{
                        if(!WorkCapacity.Available(temp,new FileInfo(flv).Length))throw new IOException("转封装空间不足，已保留录像");
                        var mini=Path.Combine(AppContext.BaseDirectory,"lib","miniffmpeg");
                        foreach(var exe in new[]{mini,VideoCompressService.FfmpegPath,mini})
                        {
                            if(!File.Exists(exe))continue;
                            token.ThrowIfCancellationRequested();
                            var r=await Cli.Wrap(exe).WithValidation(CommandResultValidation.None)
                                .WithArguments(new[]{"-nostdin","-hide_banner","-loglevel","error","-y","-i",flv,"-map","0:v:0","-map","0:a?","-c","copy",temp})
                                .ExecuteBufferedAsync(token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            if(r.ExitCode==0 && CompressRecoveryService.IsFullVideo(flv,temp))return;
                            Log.Warning("转封装重试 {Source} {Error}",flv,r.StandardError);
                            await Task.Delay(1000,token).ConfigureAwait(false);
                        }
                        throw new InvalidDataException("MP4 视频轨或时长校验未通过");
                    }).ConfigureAwait(false);
                var xml=Path.ChangeExtension(flv,".xml");
                var ass=Path.ChangeExtension(flv,".ass");
                if(subtitles && Present(xml) && !Present(ass))
                    await Produce(ass,temp=>Task.Run(()=>{
                        if(DanmakuConverter.Convert(xml,temp)!=0 || !File.ReadLines(temp).Any(l=>l.StartsWith("[Events]")))
                            throw new InvalidDataException("弹幕转换结果无效");
                    })).ConfigureAwait(false);
            }
            catch(Exception ex){UploadHistoryStore.Record(flv,r=>r.Remux="转封装或弹幕失败 · "+ex.GetType().Name);throw;}
            finally{Gate.Release();}
            if(Present(Path.ChangeExtension(flv,".mp4")))UploadHistoryStore.Record(flv,r=>r.Remux="MP4 已就绪");
        }

        static async Task Produce(string target,Func<string,Task> generate)
        {
            var temp=Path.ChangeExtension(target,"partial."+Guid.NewGuid().ToString("N")+Path.GetExtension(target));
            try
            {
                await generate(temp).ConfigureAwait(false);
                if(!Present(temp)||Present(target))return;
                if(File.Exists(target))File.Replace(temp,target,null);
                else File.Move(temp,target);
                Log.Information("录播处理完成 {Target}",target);
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex){Log.Warning(ex,"录播处理失败 {Target}",target);}
            finally{try{File.Delete(temp);}catch(IOException){}}
        }
    }
}
