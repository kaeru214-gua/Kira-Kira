#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using kirakira.WPF.Pages;
using Serilog;

namespace kirakira.WPF.Services
{
    internal static class Maintenance
    {
        static string? marker;
        static readonly string ScanPath=Path.Combine(RoomLists.Folder,"scan.pending");
        internal static string LastExit="",Recovery="";
        internal static string? ScanFile;
        internal static void Scan(string? file)
        {
            try {
                if(file==null){File.Delete(ScanPath);ScanFile=null;return;}
                Directory.CreateDirectory(RoomLists.Folder);
                File.WriteAllText(ScanPath,file);
                ScanFile=file;
            }catch(Exception ex){Log.Warning(ex,"歌舞扫描进度记录失败");}
        }
        internal static string Advice(string reason)=>reason switch{
            "OutOfMemoryException"=>"内存不足，请关闭其他程序并降低识别档位。",
            "UnauthorizedAccessException"=>"访问被拒绝，请检查录制目录的写入权限。",
            "IOException"=>"文件读写异常，请检查磁盘空间及文件占用。",
            "DllNotFoundException"=>"组件缺失，请运行环境自检，必要时重新安装。",
            "running"=>"上次没有正常退出，可能是断电或强制结束。请检查任务中心。",
            _=>"上次异常退出（"+Path.GetFileName(reason)+"），可从工具箱导出故障报告。"
        };
        internal static void Begin(string profile)
        {
            try{
                marker=Path.Combine(profile,".kirakira-running");
                if(File.Exists(marker))LastExit=Advice(File.ReadAllText(marker));
                File.WriteAllText(marker,"running");
                AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{if(e.IsTerminating)SaveFailure(e.ExceptionObject as Exception);};
                System.Windows.Application.Current.DispatcherUnhandledException+=(_,e)=>SaveFailure(e.Exception);
            }catch(Exception e){Log.Warning(e,"启动检查未完成");}
            _=Task.Run(ReadPending);
        }
        static void SaveFailure(Exception? e){
            try{if(marker!=null)File.WriteAllText(marker,e?.GetBaseException().GetType().Name??"running");}catch{}
        }
        internal static void Finish(){try{if(marker!=null)File.Delete(marker);marker=null;}catch(IOException){}catch(UnauthorizedAccessException){}}
        internal static void ReadPending(){
            try{
                var file=File.Exists(ScanPath)?File.ReadAllText(ScanPath):null;
                ScanFile=File.Exists(file)?file:null;
                var count=UploadPendingService.Find(RecordingModeSettings.RecordingDirectory??"",TimeSpan.FromDays(30)).Count;
                var compression=CompressResumeStore.Load().Count;
                Recovery=count+compression==0?"":$"待检查 · 压制 {compression} 项，近 30 天待投稿 {count} 场。按原设置恢复，可在场次记录中核对。";
            }catch(Exception e){Log.Warning(e,"待恢复任务核对失败");Recovery="待恢复任务未能全部读取，请检查录播目录。";}
        }

        internal static readonly string Parts=Path.Combine(Path.GetTempPath(),"kirakiraUploadParts");
        const string Finished=".split-complete";
        internal static bool Plain(FileSystemInfo item)=>(item.Attributes&FileAttributes.ReparsePoint)==0;
        internal static bool RemoveParts(DirectoryInfo dir,DateTime before)
        {
            try{
                if(!dir.Exists||!Plain(dir)||!Guid.TryParseExact(dir.Name,"N",out _))return false;
                var flag=new FileInfo(Path.Combine(dir.FullName,Finished));
                if(!flag.Exists||!Plain(flag)||flag.LastWriteTimeUtc>before||File.ReadAllText(flag.FullName)!="v1")return false;
                var files=dir.GetFileSystemInfos().Where(f=>f.Name!=Finished).ToArray();
                if(files.Any(f=>!(f is FileInfo)||!Plain(f)||!Regex.IsMatch(f.Name,@"\Apart[1-9][0-9]*\.mp4\z")))return false;
                foreach(var f in files)f.Delete();
                flag.Delete();dir.Delete(false);return true;
            }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
        }
        internal static void CompleteParts(string folder){
            try{
                var dir=new DirectoryInfo(folder);
                if(!Plain(dir))return;
                using(var w=new StreamWriter(new FileStream(Path.Combine(folder,Finished),FileMode.CreateNew,FileAccess.Write)))w.Write("v1");
                RemoveParts(dir,DateTime.MaxValue);
            }catch(Exception e){Log.Warning(e,"分段临时目录待复查");}
        }
        internal static int Sweep()
        {
            var now=DateTime.UtcNow;
            int n=RecognitionCache.ExpireScratch(Path.GetTempPath(),now.AddDays(-7));
            var root=new DirectoryInfo(Parts);
            try{
                if(root.Exists&&Plain(root))
                    foreach(var dir in root.EnumerateDirectories())if(RemoveParts(dir,now.AddDays(-1)))n++;
                var samples=new DirectoryInfo(Path.Combine(Path.GetTempPath(),"kirakiraSamples"));
                if(samples.Exists&&Plain(samples)){
                    foreach(var sample in samples.EnumerateFiles()){
                        if(!Plain(sample)||sample.LastWriteTimeUtc>now.AddDays(-1)||
                           !Regex.IsMatch(sample.Name,@"\A样片-[0-9a-f]{32}[^\\/]*\.(mp4|ass)\z"))continue;
                        try{sample.Delete();n++;}catch(IOException){}
                    }
                }
                RecognitionCache.Expire();
            }catch(Exception ex){Log.Warning(ex,"部分临时文件仍需保留");}
            return n;
        }
        internal static long Size(string? path)
        {
            long n=0;
            if(string.IsNullOrWhiteSpace(path)||!Directory.Exists(path))return 0;
            try{
                var d=new DirectoryInfo(path);
                if(!Plain(d)||d.Parent==null)return 0;
                foreach(var f in d.EnumerateFileSystemInfos())
                    if(Plain(f))n+=f is FileInfo file?file.Length:Size(f.FullName);
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return n;
        }
    }
}
