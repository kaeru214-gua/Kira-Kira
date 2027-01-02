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
        internal static Task Export(string[] files,double[] start,double[] end,int transition,bool level,string output,CancellationToken ct)
            => ExportPlan(files,start,end,transition,level,output,ct,Enumerable.Repeat(1d,files.Length).ToArray(),1,false);

        internal static Task ExportPlan(string[] files,double[] start,double[] end,int transition,bool level,string output,
            CancellationToken ct,double[] rates,int quality,bool denoise)
        {
            return ExportExtended(files,start,end,transition,level,output,ct,rates,quality,denoise,new double[files.Length],files.FirstOrDefault()??"");
        }

        internal static Task ExportExtended(string[] files,double[] start,double[] end,int transition,bool level,string output,
            CancellationToken ct,double[] rates,int quality,bool denoise,double[] hold,string reference)
        {
            return Compose(files,start,end,transition,level,output,ct,rates,quality,denoise,hold,reference,"",0,.28,0,false);
        }
        internal static async Task Compose(string[] files,double[] start,double[] end,int transition,bool level,string output,
            CancellationToken ct,double[] rates,int quality,bool denoise,double[] hold,string reference,
            string inset,double position,double size,int corner,bool preview)
        {
            int n=files.Length;
            if(n==1)transition=0;
            if(hold.Length!=n || hold.Any(x=>!(x>=0&&x<=10)))throw new InvalidDataException("片尾定格范围为 0 到 10 秒。");
            if(n<(inset==""?2:1)||n>12||n!=start.Length||n!=end.Length||transition<0||transition>3)throw new InvalidDataException("请选择 2 至 12 段。");
            if(rates.Length!=n||rates.Any(r=>!(r>=.5&&r<=2))||quality<0||quality>2)
                throw new InvalidDataException("每段的倍速应在 0.5 到 2 之间。");
            ct.ThrowIfCancellationRequested();
            var first=MediaProbe.Probe(reference);
            if(first==null||first.Width<=0||first.Height<=0)throw new InvalidDataException("无法读取首段画面。");
            int width=quality==1?1280:1920,height=quality==1?720:1080;
            if(first.Height>first.Width)(width,height)=(height,width);
            int fps=30;
            if(quality==0){
                double scale=Math.Min(1,Math.Min((double)width/first.Width,(double)height/first.Height));
                width=Math.Max(2,(int)Math.Round(first.Width*scale/2)*2);
                height=Math.Max(2,(int)Math.Round(first.Height*scale/2)*2);
                if(first.Fps>0)fps=(int)Math.Min(60,Math.Max(1,Math.Round(first.Fps)));
            }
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
                var rate=rates[i];
                len/=rate;
                if(len<.5)throw new InvalidDataException($"第 {i+1} 段变速后不足半秒。");
                var soundLength=len;
                len+=hold[i];
                string video=$"[{i}:v:0]settb=AVTB,setpts=(PTS-STARTPTS)/{N(rate)},scale={width}:{height}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fps},tpad=stop_mode=clone:stop_duration={N(1+hold[i])},trim=duration={N(len)},format=yuv420p,settb=AVTB,setpts=PTS-STARTPTS";
                string audio=string.IsNullOrEmpty(meta.AudioCodec)?"anullsrc=r=48000:cl=stereo":$"[{i}:a:0]asetpts=PTS-STARTPTS"+
                    (denoise?",afftdn=nr=10:nf=-38":"")+(rate==1?"":",atempo="+N(rate))+(level?",loudnorm=I=-16:TP=-1.5:LRA=11":"");
                audio+=",atrim=duration="+N(soundLength)+",aformat=sample_rates=48000:channel_layouts=stereo:sample_fmts=fltp,apad,atrim=duration="+N(len)+",asetpts=PTS-STARTPTS";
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
            string videoMap=$"[vx{n-1}]";
            if(inset!=""){
                var probe=MediaProbe.Probe(inset);
                if(probe==null||probe.Width<=0||probe.Height<=0||probe.DurationSec<=0||!(size>=.15&&size<=.6)||corner<0||corner>3)
                    throw new InvalidDataException("画中画视频不可用，请重新选择。");
                if(position>=duration&&!preview)throw new InvalidDataException("画中画开始时间已超过成片。");
                if(position<duration&&position+probe.DurationSec>0){
                    int w=Math.Max(2,(int)(width*size/2)*2),h=Math.Max(2,(int)(height*.72/2)*2);
                    string x=corner%2==0?"W-w-W*0.025":"W*0.025",y=corner<2?"H*0.025":"H-h-H*0.025";
                    args.AddRange(new[]{"-ss",N(Math.Max(0,-position)),"-t",N(duration),"-i",inset});
                    filters.Add($"[{n}:v]scale={w}:{h}:force_original_aspect_ratio=decrease,setsar=1,setpts=PTS-STARTPTS+"+N(Math.Max(0,position))+"/TB[pip]");
                    filters.Add(videoMap+"[pip]overlay=x="+x+":y="+y+":eof_action=pass:repeatlast=0:enable='gte(t,"+N(Math.Max(0,position))+")'[composite]");
                    videoMap="[composite]";
                }
            }
            var temp=Path.Combine(Path.GetDirectoryName(output)!,"mix-"+Guid.NewGuid().ToString("N")+".mp4");
            args.AddRange(new[]{"-filter_complex",string.Join(";",filters),"-map",videoMap,"-map",$"[ax{n-1}]","-c:v","libx264","-threads","3","-preset","veryfast","-crf","18","-pix_fmt","yuv420p","-c:a","aac","-b:a","192k","-movflags","+faststart",temp});
            try{
                var run=await MediaCommand.Create(args).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var result=MediaProbe.Probe(temp);
                if(run.ExitCode!=0||result==null||result.Width!=width||result.Height!=height||string.IsNullOrEmpty(result.AudioCodec)||Math.Abs(result.DurationSec-duration)>.5)
                    throw new IOException("混剪未通过时长或音视频检查。"+run.StandardError.Substring(0,Math.Min(200,run.StandardError.Length)));
                File.Move(temp,output);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
    }
}
