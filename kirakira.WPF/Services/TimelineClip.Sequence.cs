#nullable enable
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;

namespace kirakira.WPF.Services
{
    internal sealed partial class TimelineClip
    {
        static string Fade(double start,double end,bool enter,bool exit,bool audio)
        {
            var duration=Math.Min(.25,(end-start)/3);
            string Filter(string mode,double t)=>","+(audio?"afade":"fade")+"=t="+mode+":st="+ClipLayer.N(t)+":d="+ClipLayer.N(duration);
            return (enter?Filter("in",0):"")+(exit?Filter("out",end-start-duration):"");
        }

        // Use generated ASCII names in the manifest; paths supplied by the editor never become concat directives.
        internal static async Task<string> ExportSequence(string input,string folder,string title,
            (double Start,double End)[] ranges,IEnumerable<string>? comments,CancellationToken ct,
            IProgress<double>? progress,ClipLayer[] layers,bool fade)
        {
            if(ranges.Length<2 || ranges.Any(r=>!(r.Start>=0 && r.End-r.Start>=.499999)))
                throw new InvalidOperationException("拼接需要两个或更多有效片段。");
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            var scratch=Path.Combine(folder,"join-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            var total=ranges.Sum(r=>r.End-r.Start);
            double elapsed=0;
            string part=Path.Combine(scratch,"finished.mp4"),script=Path.Combine(scratch,"finished.ass");
            try{
                var manifest=new List<string>();
                bool any=false;
                using(var chat=comments!=null?new StreamWriter(script,false,new UTF8Encoding(true)):null){
                    for(int i=0;i<ranges.Length;i++){
                        ct.ThrowIfCancellationRequested();
                        var r=ranges[i];
                        double length=r.End-r.Start,baseTime=elapsed;
                        var meter=new ClipReport<double>(p=>progress?.Report(.97*(baseTime+p*length)/total));
                        var file=await Encode(input,scratch,"part"+i,r.Start,r.End,comments,ct,meter,true,layers,
                            true,fade&&i>0,fade&&i+1<ranges.Length).ConfigureAwait(false);
                        var local="p"+i+".mp4";
                        File.Move(file,Path.Combine(scratch,local));
                        manifest.Add("file "+local);
                        manifest.Add("duration "+ClipLayer.N(length));
                        if(chat!=null){
                            foreach(var line in File.ReadLines(Path.ChangeExtension(file,".ass"))){
                                ct.ThrowIfCancellationRequested();
                                if(!line.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)){
                                    if(i==0)chat.WriteLine(line);
                                    continue;
                                }
                                var fields=line.Split(new[]{','},10);
                                fields[1]=Stamp(elapsed+TimeSpan.Parse(fields[1],Inv).TotalSeconds);
                                fields[2]=Stamp(elapsed+TimeSpan.Parse(fields[2],Inv).TotalSeconds);
                                chat.WriteLine(string.Join(",",fields));any=true;
                            }
                        }
                        elapsed+=length;
                    }
                }
                if(comments!=null&&!any)throw new InvalidOperationException("所有选段都没有弹幕，请调整范围或关闭弹幕。");
                File.WriteAllLines(Path.Combine(scratch,"parts.txt"),manifest,new UTF8Encoding(false));
                var result=await Cli.Wrap(VideoCompressService.FfmpegPath).WithWorkingDirectory(scratch)
                    .WithArguments(new[]{"-nostdin","-hide_banner","-loglevel","error","-n","-f","concat","-safe","1","-i","parts.txt",
                        "-map","0:v:0","-map","0:a:0?","-c","copy","-movflags","+faststart","finished.mp4"})
                    .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var check=result.ExitCode==0?MediaProbe.Probe(part):null;
                if(check==null||string.IsNullOrEmpty(check.VideoCodec)||Math.Abs(check.DurationSec-total)>.5)
                    throw new InvalidDataException("拼接失败或成片时长异常。"+result.StandardError.Substring(0,Math.Min(150,result.StandardError.Length)));
                foreach(char c in Path.GetInvalidFileNameChars())title=title.Replace(c,'_');
                title=title.Trim().Trim('.');
                string stem=Path.Combine(folder,title.Substring(0,Math.Min(65,title.Length))+"-拼接"+ranges.Length+"段"+(comments==null?"":"【弹幕版】"));
                string target=stem;
                for(int i=2;File.Exists(target+".mp4")||File.Exists(target+".ass");i++)target=stem+"-"+i;
                ct.ThrowIfCancellationRequested();
                if(comments!=null)File.Move(script,target+".ass");
                try{File.Move(part,target+".mp4");}
                catch{if(comments!=null)File.Delete(target+".ass");throw;}
                progress?.Report(1);
                return target+".mp4";
            }finally{
                try{
                    foreach(var path in Directory.EnumerateFiles(scratch))File.Delete(path);
                    Directory.Delete(scratch,false);
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
