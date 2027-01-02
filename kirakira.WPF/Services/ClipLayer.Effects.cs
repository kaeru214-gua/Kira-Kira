#nullable enable
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    internal sealed partial class ClipLayer
    {
        internal const string ZoomId=":zoom:";
        internal bool Zoom=>FileName==ZoomId;
        internal bool Sound=>SoundLength>0;
        internal double SoundLength;
        [System.ComponentModel.DefaultValue(.65),JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)]
        public double Gain=.65,SoundIn;
        [JsonProperty(DefaultValueHandling=DefaultValueHandling.Ignore)] public bool Soften;
        internal static bool IsSound(string path)=>new[]{".wav",".flac",".mp3",".aac",".ogg",".m4a"}.Contains(Path.GetExtension(path).ToLowerInvariant());
        static ClipLayer ReadSound(string path){
            var probe=MediaProbe.Probe(path);
            if(probe==null || string.IsNullOrWhiteSpace(probe.AudioCodec) || probe.DurationSec<.1)
                throw new InvalidDataException("无法读取音频或时长不足 0.1 秒。");
            return new ClipLayer{FileName=path,SoundLength=probe.DurationSec};
        }
        internal double Limit=>Sound?Math.Min(End>0?End:double.MaxValue,Start+(SoundLength-SoundIn)):End;
        internal void TrimSoundStart(double originalStart,double originalIn,double target){
            Start=Math.Max(0,Math.Max(originalStart-originalIn,target));
            SoundIn=Math.Max(0,originalIn+(Start-originalStart));
        }
        public double FadeSeconds=.4;
        [JsonProperty(NullValueHandling=NullValueHandling.Ignore)] public double? FadeOutSeconds;
        internal double OutRamp=>Math.Min(FadeOutSeconds??FadeSeconds,(Limit-Start)/3);
        internal void DragRamp(bool fadeOut,double seconds){
            double value=Math.Max(.05,Math.Min(5,Math.Min(seconds,(Limit-Start)/3)));
            Soften=true;
            if(fadeOut)FadeOutSeconds=value;
            else{FadeOutSeconds??=FadeSeconds;FadeSeconds=value;}
        }
        internal double Ramp=>Math.Min(FadeSeconds,(Limit-Start)/3);
        internal double Envelope(double clock)=>Gain*(Motion.Length==0?1:ScaleAt(clock))*( !Soften?1:Math.Max(0,Math.Min(1,Math.Min((clock-Start)/Math.Max(.001,Ramp),(Limit-clock)/Math.Max(.001,OutRamp)))));
        internal double ZoomAmount(double clock)=>Math.Max(0,Math.Min(1,Math.Min(clock-Start,End-clock)/Math.Max(.001,Ramp)))*Math.Min(.75,ScaleAt(clock)*(1-Width));
        void AddZoom(StringBuilder graph,double start,double fps){
            if(!(fps>0))throw new InvalidDataException("读不到帧率，无法放大画面。");
            var t="(in/"+N(fps)+"+("+N(start-Start)+"))";
            var k="clip(min("+t+","+N(End-Start)+"-"+t+")/"+N(Math.Max(.001,Ramp))+",0,1)*"+N(1-Width);
            string Curve(double p,Func<MotionKey,double> get)=>Coordinate(p,null,start,null,get).Replace("t+(","in/"+N(fps)+"+(");
            if(Motion.Length>0)k="("+k+"*min("+N(.75/(1-Width))+","+Curve(1,m=>m.Scale)+"))";
            string Side(string dim,double anchor,bool far){
                var position=Motion.Length==0?N(anchor):Curve(anchor,m=>dim=="W"?m.X:m.Y);
                return "'"+dim+"*("+(far?"1-(1-"+position+")":position)+"*"+k+")'";
            }
            graph.Append(",perspective=eval=frame");
            for(int i=0;i<4;i++)
                graph.Append(":x").Append(i).Append("=").Append(Side("W",X,i%2==1))
                     .Append(":y").Append(i).Append("=").Append(Side("H",Y,i>=2));
        }
        internal static bool NeedsMix(ClipLayer[] layers,MediaInfo? original)=>
            layers.Any(l=>l.Sound)||(layers.Any(l=>l.Channel!=0||l.SpeechBoost||l.LevelMix||l.OriginalGain!=1||l.OriginalDelayMs!=0)&&!string.IsNullOrEmpty(original?.AudioCodec));
        // Gate only the sidechain. Keep the original audio continuous.
        internal static string DialogueGate(ClipLayer[] layers,double start,double end,double delay){
            var cues=layers.Where(l=>l.Included && l.Book!=null)
                .SelectMany(l=>l.Book!.Lines.Select(c=>(
                    From:Math.Max(0,l.Start+Math.Max(0,c.Start-.12)+delay-start),
                    To:Math.Min(end,Math.Min(l.End>0?l.End:double.MaxValue,l.Start+c.End+.12)+delay)-start)))
                .Where(c=>c.To>c.From).OrderBy(c=>c.From);
            var ranges=new List<(double From,double To)>();
            foreach(var cue in cues){
                int last=ranges.Count-1;
                if(last>=0 && cue.From<=ranges[last].To+.24)
                    ranges[last]=(ranges[last].From,Math.Max(ranges[last].To,cue.To));
                else ranges.Add(cue);
                // Bound expression size for long recordings on Windows.
                if(ranges.Count>120)return "";
            }
            if(ranges.Count==0)return "";
            return ",volume=0:enable='not("+string.Join("+",ranges.Select(c=>"between(t,"+N(c.From)+","+N(c.To)+")"))+")'";
        }
        internal static void Mix(StringBuilder graph,List<string> args,ref int input,ClipLayer[] layers,MediaInfo? original,double start,double end,string fade){
            string duration=N(end-start);
            bool speech=layers.Any(l=>l.SpeechBoost),level=layers.Any(l=>l.LevelMix);
            graph.Append(";anullsrc=r=48000:cl=stereo,atrim=duration=").Append(duration).Append("[silence]");
            var labels=new List<string>{"[silence]"};
            // Positive delay moves sound to the right. Read beyond the selection on
            // either side, and pad only at the boundary of the actual recording.
            double delay=(layers.FirstOrDefault(l=>l.OriginalDelayMs!=0)?.OriginalDelayMs??0)/1000d;
            if(!string.IsNullOrEmpty(original?.AudioCodec) && end>delay &&
               (delay==0||original!.DurationSec<=0||start-delay<original.DurationSec)){
                int audio=0;
                if(delay!=0){
                    string source=args[args.IndexOf("-i")+1];
                    audio=++input;
                    args.AddRange(new[]{"-ss",N(Math.Max(0,start-delay)),"-t",duration,"-i",source});
                }
                graph.Append(";[").Append(audio).Append(":a:0]aresample=48000,asetpts=PTS-STARTPTS,atrim=duration=").Append(duration);
                if(delay>start)graph.Append(",adelay=").Append(N(Math.Round(1000*(delay-start)))).Append(":all=1");
                int channel=layers.FirstOrDefault(l=>l.Channel!=0)?.Channel??0;
                if(channel>2)graph.Append(",aformat=channel_layouts=stereo,pan=stereo|").Append(channel==3?"c0=c0|c1=0.5*c1":"c0=0.5*c0|c1=c1");
                else if(channel>0)graph.Append(",aformat=channel_layouts=stereo,pan=stereo|c0=c").Append(channel-1).Append("|c1=c").Append(channel-1);
                if(speech)graph.Append(",highpass=f=85,equalizer=f=2600:t=q:w=1:g=3,acompressor=threshold=0.15:ratio=2:attack=12:release=180:makeup=1.35");
                double gain=layers.FirstOrDefault(l=>l.OriginalGain!=1)?.OriginalGain??1;
                if(gain!=1)graph.Append(",volume=").Append(N(gain));
                graph.Append("[original]");
                labels.Add("[original]");
            }
            foreach(var track in layers.Where(x=>x.Sound && x.Start<end && x.Limit>start)){
                string id=(++input).ToString(System.Globalization.CultureInfo.InvariantCulture);
                args.AddRange(new[]{"-i",track.FileName});
                graph.Append(";[").Append(id).Append(":a:0]aresample=48000,asetpts=PTS-STARTPTS");
                if(track.SoundIn>0)graph.Append(",atrim=start=").Append(N(track.SoundIn)).Append(",asetpts=PTS-STARTPTS");
                if(track.Motion.Length==0)graph.Append(",volume=").Append(N(track.Gain));
                else graph.Append(",volume='").Append(N(track.Gain)).Append("*").Append(track.Coordinate(1,null,track.Start,null,m=>m.Scale)).Append("':eval=frame");
                if(track.Soften)graph.Append(",afade=t=in:d=").Append(N(track.Ramp)).Append(",afade=t=out:st=")
                    .Append(N(track.Limit-track.Start-track.OutRamp)).Append(":d=").Append(N(track.OutRamp));
                graph.Append(",atrim=start=").Append(N(Math.Max(0,start-track.Start))).Append(":end=")
                    .Append(N(Math.Min(track.Limit,end)-track.Start)).Append(",asetpts=PTS-STARTPTS,adelay=")
                    .Append(N(Math.Round(Math.Max(0,track.Start-start)*1000))).Append(":all=1[m").Append(id).Append("]");
                labels.Add("[m"+id+"]");
            }
            if(labels.Count>2&&labels[1]=="[original]"&&layers.Any(l=>l.Duck)){
                graph.Append(";[original]asplit=2[voice][trigger];[trigger]highpass=f=120,lowpass=f=3800").Append(DialogueGate(layers,start,end,delay)).Append(",apad,atrim=duration=").Append(duration).Append("[key];");
                graph.Append(string.Concat(labels.Skip(2))).Append("amix=inputs=").Append(labels.Count-2)
                    .Append(":duration=longest:normalize=0[music];[music][key]sidechaincompress=threshold=0.04:ratio=6:attack=20:release=420[quiet]");
                labels.Clear();labels.AddRange(new[]{"[silence]","[voice]","[quiet]"});
            }
            graph.Append(";").Append(string.Concat(labels)).Append("amix=inputs=").Append(labels.Count)
                .Append(":duration=first:normalize=0");
            if(level)graph.Append(",dynaudnorm=f=150:g=9:p=0.93:m=6:r=0.14:b=1");
            graph.Append(",alimiter=limit=0.96:level=0:latency=1").Append(fade).Append("[mixed]");
        }
    }
}
