#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using CliWrap;
using CliWrap.Buffered;

namespace kirakira.WPF.Services
{
    internal static class Mixdown
    {
        internal static async Task Export(string[] files,double[] start,double[] end,int transition,bool level,string output,CancellationToken ct)
        {
            int n=files.Length;
            if(n<2||n>12||n!=start.Length||n!=end.Length||transition<0||transition>3)throw new InvalidDataException("请选择 2 至 12 段。");
            var args=new List<string>{"-nostdin","-hide_banner","-v","error","-n","-filter_complex_threads","2"};
            var filters=new List<string>();
            string N(double time)=>ClipLayer.N(time);
            double duration=0;
            bool cross=transition>=2;
            for(int i=0;i<n;i++){
                ct.ThrowIfCancellationRequested();
                var meta=MediaProbe.Probe(files[i]);
                double len=end[i]-start[i];
                if(meta==null||meta.Width<=0||!(start[i]>=0&&len>=.5&&end[i]<=meta.DurationSec+.001))throw new InvalidDataException($"第 {i+1} 段时间不正确，最短 0.5 秒。");
                args.AddRange(new[]{"-threads","1","-ss",N(start[i]),"-t",N(len),"-i",files[i]});
                string video=$"[{i}:v:0]scale=1280:720:force_original_aspect_ratio=decrease:force_divisible_by=2,pad=1280:720:(ow-iw)/2:(oh-ih)/2,setsar=1,fps=30,format=yuv420p,settb=AVTB,setpts=PTS-STARTPTS";
                string audio=string.IsNullOrEmpty(meta.AudioCodec)?"anullsrc=r=48000:cl=stereo":$"[{i}:a:0]asetpts=PTS-STARTPTS"+(level?",loudnorm=I=-16:TP=-1.5:LRA=11":"");
                audio+=",aformat=sample_rates=48000:channel_layouts=stereo:sample_fmts=fltp,apad,atrim=duration="+N(len)+",asetpts=PTS-STARTPTS";
                if(transition==1){
                    if(i>0){video+=",fade=in:d=0.2";audio+=",afade=in:d=0.2";}
                    if(i+1<n){video+=",fade=out:d=0.2:st="+N(len-.2);audio+=",afade=out:d=0.2:st="+N(len-.2);}
                }
                filters.Add(video+"[v"+i+"]");filters.Add(audio+"[a"+i+"]");
                if(i>0&&cross){
                    string prior=i==1?"0":"x"+(i-1);
                    filters.Add($"[v{prior}][v{i}]xfade=transition="+(transition==2?"fade":"hblur")+":duration=0.2:offset="+N(duration-.2)+$"[vx{i}]");
                    filters.Add($"[a{prior}][a{i}]acrossfade=d=0.2[ax{i}]");
                    duration-=.2;
                }
                duration+=len;
            }
            if(!cross)filters.Add(string.Concat(Enumerable.Range(0,n).Select(i=>$"[v{i}][a{i}]"))+$"concat=n={n}:v=1:a=1[vx{n-1}][ax{n-1}]");
            var temp=Path.Combine(Path.GetDirectoryName(output)!,"mix-"+Guid.NewGuid().ToString("N")+".mp4");
            args.AddRange(new[]{"-filter_complex",string.Join(";",filters),"-map",$"[vx{n-1}]","-map",$"[ax{n-1}]","-c:v","libx264","-threads","3","-preset","veryfast","-crf","18","-pix_fmt","yuv420p","-c:a","aac","-b:a","192k","-movflags","+faststart",temp});
            try{
                var run=await Cli.Wrap(VideoCompressService.FfmpegPath).WithArguments(args).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var result=MediaProbe.Probe(temp);
                if(run.ExitCode!=0||result==null||result.Width!=1280||string.IsNullOrEmpty(result.AudioCodec)||Math.Abs(result.DurationSec-duration)>.5)
                    throw new IOException("混剪未通过时长或音视频检查。"+run.StandardError.Substring(0,Math.Min(200,run.StandardError.Length)));
                File.Move(temp,output);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
