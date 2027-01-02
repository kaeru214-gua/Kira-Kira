using CliWrap;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace kirakira.WPF.Services
{
    // Shared, non-interactive commands for local analysis and export.
    internal static class MediaCommand
    {
        internal static Command Create(IEnumerable<string> args)
            => Cli.Wrap(VideoCompressService.FfmpegPath).WithArguments(args);

        // Full-file scans and preview batches share a low priority slot, never
        // wait inside a lock, and yield to active recognition between files.
        internal static bool DeferScan(bool recording,bool recognizing,bool foreground)
            => recognizing || (recording && foreground);
        static readonly SemaphoreSlim slot=new SemaphoreSlim(1);
        internal static async Task<T> Background<T>(System.Func<Task<T>> body,CancellationToken token){
            await slot.WaitAsync(token).ConfigureAwait(false);
            try{
                int waits=0;
                while(DeferScan(LocalInference.Recording,VideoCompressService.Recognizing,waits++<5&&BiliUploadService.Viewing))
                    await Task.Delay(300,token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return await body().ConfigureAwait(false);
            }finally{slot.Release();}
        }
    }
}
