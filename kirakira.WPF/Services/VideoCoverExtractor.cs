using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    public static class VideoCoverExtractor
    {
        private static readonly ILogger logger = Log.ForContext(typeof(VideoCoverExtractor));

        public static Task<string?> ExtractKeyframeAsync(string videoPath, string? outputDir=null,string? caption=null,string? heading=null,string? room=null,bool clip=false,System.Threading.CancellationToken token=default)
        {
            return Task.Run<string?>(() => {
                try {
                    var dir=Path.GetDirectoryName(videoPath)!;
                    return SongCut.MakeCover(videoPath,outputDir??dir,caption??(SongCut.Anchor(videoPath)+" · "+File.GetCreationTime(videoPath).ToString("yyyy.MM.dd HH:mm")),
                        heading??Path.GetFileName(dir),room??SongCut.Room(videoPath),clip,token);
                }
                catch(OperationCanceledException){throw;}
                catch(Exception ex){logger.Warning(ex,"[封面] 抽帧失败");return null;}
            },token);
        }
    }
}
