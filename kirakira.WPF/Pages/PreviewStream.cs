using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using Player=LibVLCSharp.Shared.MediaPlayer;
using Media=LibVLCSharp.Shared.Media;

namespace kirakira.WPF.Pages
{
    internal sealed class PreviewStream : IDisposable
    {
        Player player;
        Process encoder;
        PipeInput pipe;
        string subtitle;
        readonly LibVLCSharp.WPF.VideoView view;
        internal Player Player=>player;
        internal bool Failed=>player.State==VLCState.Error || (encoder.HasExited && encoder.ExitCode!=0);
        static string Num(double t)=>t.ToString("0.######",CultureInfo.InvariantCulture);
        // A bounded pipe supplies low-resolution video on demand. No full-length
        // proxy or temporary recordings are written to disk.
        sealed class PipeInput : MediaInput
        {
            readonly Stream stream;
            readonly byte[] buffer=new byte[32768];
            public PipeInput(Stream source){stream=source;}
            public override bool Open(out ulong size){size=ulong.MaxValue;return true;}
            public override int Read(IntPtr buf,uint len){
                try{
                    int n=stream.Read(buffer,0,(int)Math.Min(len,(uint)buffer.Length));
                    if(n>0)Marshal.Copy(buffer,0,buf,n);
                    return n;
                }catch(IOException){return -1;}catch(ObjectDisposedException){return -1;}
            }
            public override bool Seek(ulong offset)=>false;
            public override void Close(){}
        }
        internal PreviewStream(LibVLCSharp.WPF.VideoView view,string path,double start,bool hd,int rate,
            double fps=24,double length=0,string ass=null,double offset=0)
        {
            this.view=view;
            try{
                string tempo=rate switch {
                    2=>"atempo=2",3=>"atempo=1.5,atempo=2",4=>"atempo=2,atempo=2",
                    5=>"atempo=1.25,atempo=2,atempo=2",_=>"anull"
                };
                int h=!hd?408:720;
                int w=h==408?726:1280;
                string filter=$"settb=AVTB,setpts=PTS/{rate},fps={Num(Math.Min(24,fps))},scale=w='min({w},iw)':h='min({h},ih)':force_original_aspect_ratio=decrease:force_divisible_by=2:flags=fast_bilinear,format=yuv420p";
                if(!string.IsNullOrEmpty(ass)){
                    subtitle=Path.Combine(Path.GetTempPath(),"preview-"+Guid.NewGuid().ToString("N")+".ass");
                    File.Copy(ass,subtitle);
                    filter+=$",settb=AVTB,setpts=PTS*{rate}+{Num(offset)}/TB,ass={Path.GetFileName(subtitle)},setpts=(PTS-STARTPTS)/{rate}";
                }
                string limit=length>0?"-t "+Num(length):"";
                var psi=new ProcessStartInfo(VideoCompressService.FfmpegPath,
                    $"-nostdin -v error -ss {Num(start)} {limit} -threads 2 -i \"{path}\" -map 0:v:0 -map 0:a:0? -vf \"{filter}\" -c:v libx264 -threads 2 -preset ultrafast -tune zerolatency -crf 26 -af {tempo} -c:a aac -ac 2 -b:a 96k -muxdelay 0 -f mpegts pipe:1"){
                    WorkingDirectory=Path.GetTempPath(),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                encoder=Process.Start(psi);
                encoder.BeginErrorReadLine();
                pipe=new PipeInput(encoder.StandardOutput.BaseStream);
                var core=VideoFeedPage.engine.Value;
                player=new Player(core);
                view.MediaPlayer=player;
                using var media=new Media(core,pipe);
                media.AddOption(":demux=ts");
                media.AddOption(":file-caching=250");
                if(!player.Play(media))throw new IOException("无法启动预览");
            }catch{Dispose();throw;}
        }
        public void Dispose(){
            if(encoder!=null){
                try{if(!encoder.HasExited)encoder.Kill();encoder.WaitForExit(1000);}catch(InvalidOperationException){}
            }
            if(player!=null){player.Stop();view.MediaPlayer=null;player.Dispose();player=null;}
            pipe?.Dispose();pipe=null;encoder?.Dispose();encoder=null;
            if(subtitle!=null)try{File.Delete(subtitle);}catch(IOException){}
        }
    }
}
