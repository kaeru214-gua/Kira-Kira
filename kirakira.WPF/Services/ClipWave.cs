#nullable enable
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace kirakira.WPF.Services
{
    internal static class ClipWave
    {
        // Small, immutable copies for revisiting a timeline or reopening one lyric.
        // Bypass live inputs and recently written files. Never cache file contents on disk.
        static readonly Dictionary<(string,long,long,double,double,int),int[]> recent=new();
        static readonly Queue<(string,long,long,double,double,int)> order=new();
        static readonly SemaphoreSlim slots=new SemaphoreSlim(2);
        internal static void ClearCache(){lock(recent){order.Clear();recent.Clear();}}
        internal static int[] Peaks(string path,double start,double span,int count,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(!(start>=0&&span>0&&span<double.MaxValue&&start<double.MaxValue&&count>0))throw new ArgumentOutOfRangeException();
            slots.Wait(token);
            try{
                var file=new FileInfo(path);
                if(count>4096||!file.Exists||DateTime.UtcNow-file.LastWriteTimeUtc<TimeSpan.FromSeconds(5))return Decode(path,start,span,count,token);
                var key=(file.FullName,file.Length,file.LastWriteTimeUtc.Ticks,start,span,count);
                lock(recent)if(recent.TryGetValue(key,out var hit))return (int[])hit.Clone();
                var result=Decode(path,start,span,count,token);
                file.Refresh();
                token.ThrowIfCancellationRequested();
                if(file.Exists&&file.Length==key.Length&&file.LastWriteTimeUtc.Ticks==key.Ticks){
                    lock(recent){
                        if(!recent.ContainsKey(key)){
                            while(order.Count>=48)recent.Remove(order.Dequeue());
                            order.Enqueue(key);recent.Add(key,(int[])result.Clone());
                        }
                    }
                }
                return result;
            }finally{slots.Release();}
        }
        // One peak per bucket, bounded memory even on an hours-long recording.
        internal static double[] Onsets(int[] peaks,double start,double span){
            var hits=new List<double>();
            if(peaks.Length<6||span<=0)return hits.ToArray();
            double dt=span/peaks.Length;
            for(int i=4;i<peaks.Length-1;i++){
                double before=(peaks[i-1]+peaks[i-2]+peaks[i-3]+peaks[i-4])*.25;
                if(peaks[i]<Math.Max(1,before*1.55)||peaks[i]<=peaks[i-1]||peaks[i]<peaks[i+1])continue;
                var at=start+dt*i;
                if(hits.Count==0||at-hits[hits.Count-1]>=.22)hits.Add(at);
            }
            return hits.ToArray();
        }
        static int[] Decode(string path,double start,double span,int count,CancellationToken token)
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
