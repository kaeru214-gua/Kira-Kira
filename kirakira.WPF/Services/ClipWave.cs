#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace kirakira.WPF.Services
{
    internal static class ClipWave
    {
        // One peak per bucket, bounded memory even on an hours-long recording.
        internal static int[] Peaks(string path,double start,double span,int count,CancellationToken token)
        {
            const int rate=4000;
            string Time(double value)=>value.ToString("0.000000",CultureInfo.InvariantCulture);
            using var decoder=new Process {
                StartInfo=new ProcessStartInfo {
                    FileName=File.Exists(VideoCompressService.FfmpegPath)?VideoCompressService.FfmpegPath:"ffmpeg",
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                    Arguments="-hide_banner -nostdin -loglevel error -threads 1 -ss "+Time(start)+" -i \""+path+
                        "\" -t "+Time(span)+" -map 0:a:0 -vn -sn -dn -ac 1 -ar 4000 -f s16le pipe:1"
                }
            };
            token.ThrowIfCancellationRequested();
            decoder.Start();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            using var cancel=timeout.Token.Register(()=>{
                try{if(!decoder.HasExited)decoder.Kill();}
                catch(InvalidOperationException){}
                catch(System.ComponentModel.Win32Exception){}
            });
            decoder.BeginErrorReadLine();
            var peaks=new int[count];
            var stream=decoder.StandardOutput.BaseStream;
            var buffer=new byte[16384];
            int carry=0;
            long samples=0;
            double scale=count/(span*rate);
            for(;;){
                int read=stream.Read(buffer,carry,buffer.Length-carry);
                if(read==0)break;
                int end=read+carry;
                for(int i=0;i+1<end;i+=2){
                    int bin=Math.Min(count-1,(int)(samples++*scale));
                    var amplitude=Math.Abs((int)BitConverter.ToInt16(buffer,i));
                    if(peaks[bin]<amplitude)peaks[bin]=amplitude;
                }
                carry=end%2;
                if(carry!=0)buffer[0]=buffer[end-1];
            }
            decoder.WaitForExit();
            token.ThrowIfCancellationRequested();
            if(samples==0 || decoder.ExitCode!=0)throw new InvalidDataException("未读取到音轨");
            return peaks;
        }
    }
}
