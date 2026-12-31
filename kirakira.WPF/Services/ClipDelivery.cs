#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
namespace kirakira.WPF.Services
{
    internal static class ClipDelivery
    {
        internal static string Advice(string status){
            if(status.StartsWith("完成")||!(status.Contains("失败")||status.Contains("异常")||status.Contains("未知")||status.Contains("待核实")||status.Contains("请在原切片页重试")))return "";
            bool Has(params string[] values)=>values.Any(v=>status.IndexOf(v,StringComparison.OrdinalIgnoreCase)>=0);
            if(Has("结果未知","提交结果","核对创作","结果待核实"))return "先查 B 站创作中心，避免重复投稿。";
            if(Has("空间","disk","No space","0x80070070"))return "检查输出盘和临时目录剩余空间，再换目录或缩短选段。";
            if(Has("登录","账号","cookie","403","412","验证码"))return "先到「我的」核对账号和登录状态，再检查创作中心。";
            if(Has("网络","连接","timeout","超时","http"))return "检查网络，若已提交请先查创作中心。";
            if(Has("不存在","找不到","路径","权限","denied","被修改","已变化"))return "检查原文件是否移动、目标文件夹是否可写。";
            if(Has("编码","ffmpeg","解码","nvenc","显卡"))return "先试导出短片，检查原片能否播放和显卡编码是否可用。";
            return "悬停查看完整原因，记下失败时间并在日志中核对对应任务。";
        }
        internal static long Estimate(double seconds,bool join,bool portrait)=>
            (long)(seconds*(portrait?1.8:1.2)*(join?2:1)*1048576)+64*1048576;
        internal static string SpaceWarning(string folder,double seconds,bool join,bool portrait){
            var root=Path.GetPathRoot(Path.GetFullPath(folder));
            if(string.IsNullOrEmpty(root)||root.StartsWith(@"\\"))return "";
            var drive=new DriveInfo(root);
            long free=drive.AvailableFreeSpace,need=Estimate(seconds,join,portrait);
            if(free<64L*1048576)throw new IOException("输出盘 "+root+" 剩余空间不足 64 MB，请换目录或清理空间。");
            return free>=need?"":$"输出盘 {root} 剩余 {free/1048576d:0} MB，预计需要约 {need/1048576d:0} MB。空间可能不足，建议换目录。";
        }
        internal static bool ParseTime(string text,DateTime now,out DateTime at)=>
            DateTime.TryParseExact(text.Trim(),"yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal,out at)&&at>now&&!TimeZoneInfo.Local.IsInvalidTime(at)&&!TimeZoneInfo.Local.IsAmbiguousTime(at);
        internal static async Task WaitForTime(DateTime at,CancellationToken token){
            while(true){
                token.ThrowIfCancellationRequested();
                var delay=at.ToUniversalTime()-DateTime.UtcNow;
                if(delay<TimeSpan.FromMinutes(-5))throw new InvalidOperationException("已错过定时时间超过 5 分钟，请重新核对后投稿。");
                if(delay<=TimeSpan.Zero)return;
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(15000,Math.Max(50,delay.TotalMilliseconds))),token);
            }
        }
        internal static Func<bool> WatchFiles(string[] files){
            var original=files.Select(path=>new FileInfo(path)).Select(f=>(f.FullName,f.Length,f.LastWriteTimeUtc)).ToArray();
            return ()=>original.All(s=>{
                var file=new FileInfo(s.FullName);
                return file.Exists&&file.Length==s.Length&&file.LastWriteTimeUtc==s.LastWriteTimeUtc;
            });
        }
    }
}
