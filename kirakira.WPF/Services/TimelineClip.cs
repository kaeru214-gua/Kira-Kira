#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using CliWrap.Buffered;

namespace kirakira.WPF.Services
{
    internal sealed class TimelineClip
    {
        internal string PathName="", Room="", Anchor="", Title="";
        internal DateTime Date;
        public override string ToString() => $"{Date:yyyy-MM-dd HH:mm}  ·  {Anchor}  ·  {Title}";

        internal static List<TimelineClip> Sessions(string root,int? room)
        {
            var list=new List<TimelineClip>();
            if(!Directory.Exists(root))return list;
            foreach(var dir in Directory.GetDirectories(root)){
                var parts=Path.GetFileName(dir).Split(new[]{'-'},2);
                if(parts.Length!=2 || !int.TryParse(parts[0],out int id) || (room.HasValue && id!=room))continue;
                try{
                    foreach(var folder in Directory.GetDirectories(dir).Concat(new[]{dir})){
                        string title=Path.GetFileName(folder);
                        if(title=="歌舞切片"||title=="时间轴切片")continue;
                        foreach(var group in Directory.GetFiles(folder).Where(CompressRecoveryService.IsRecording)
                            .Where(p=>!Path.GetFileName(p).Contains("-clip-")).GroupBy(p=>Path.GetFileNameWithoutExtension(p),StringComparer.OrdinalIgnoreCase)){
                            var file=group.OrderByDescending(p=>p.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)).First();
                            if(new FileInfo(file).Length==0)continue;
                            var match=System.Text.RegularExpressions.Regex.Match(group.Key,@"(?<!\d)20\d{6}-\d{6}(?!\d)");
                            if(!DateTime.TryParseExact(match.Value,"yyyyMMdd-HHmmss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var stamp))
                                stamp=File.GetLastWriteTime(file);
                            list.Add(new TimelineClip{PathName=file,Room=parts[0],Anchor=parts[1],Title=folder==dir?group.Key:title,Date=stamp});
                        }
                    }
                }catch(Exception ex){Serilog.Log.Warning(ex,"读取录播场次失败 {Folder}",dir);}
            }
            return list.OrderByDescending(c=>c.Date).ToList();
        }

        internal static string LoadComments(string file,string folder,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string ass=Path.ChangeExtension(file,".ass"),xml=Path.ChangeExtension(file,".xml");
            if(File.Exists(ass) && new FileInfo(ass).Length>0)return ass;
            if(!File.Exists(xml))throw new FileNotFoundException("没有找到这场录播的同名 ASS 或 XML，可关闭弹幕导出。");
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".ass");
            if(DanmakuConverter.Convert(xml,path)!=0 || !File.Exists(path))throw new InvalidDataException("XML 弹幕转换失败");
            return path;
        }

        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string Stamp(double s)=>TimeSpan.FromMilliseconds(Math.Round(s*100)*10).ToString(@"h\:mm\:ss\.ff");
        internal static int Slice(IEnumerable<string> rows,string output,double start,double end,CancellationToken ct)
        {
            using var writer=new StreamWriter(output,false,new UTF8Encoding(true));
            int count=0;
            foreach(var row in rows){
                ct.ThrowIfCancellationRequested();
                if(!row.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase)){
                    if(!row.StartsWith("Comment:",StringComparison.OrdinalIgnoreCase))writer.WriteLine(row);
                    continue;
                }
                var f=row.Split(new[]{','},10);
                if(f.Length!=10 || !TimeSpan.TryParse(f[1],Inv,out var a)|| !TimeSpan.TryParse(f[2],Inv,out var b))continue;
                if(a.TotalSeconds<start||a.TotalSeconds>=end||b<=a)continue;
                f[1]=Stamp(a.TotalSeconds-start);
                f[2]=Stamp(Math.Min(end,b.TotalSeconds)-start);
                if(f[1]==f[2])continue;
                // Preserve the original scrolling speed when the clip ends mid-flight.
                if(b.TotalSeconds>end)
                    f[9]=System.Text.RegularExpressions.Regex.Replace(f[9],@"\\move\(([^,()]+,[^,()]+,[^,()]+,[^,()]+)\)",
                        m=>@"\move("+m.Groups[1].Value+",0,"+(long)(b-a).TotalMilliseconds+")");
                writer.WriteLine(string.Join(",",f));count++;
            }
            return count;
        }

        internal static async Task<string> Export(string input,string folder,string title,double start,double end,
            IEnumerable<string>? comments,CancellationToken ct,IProgress<double>? progress=null,bool exact=false)
        {
            Directory.CreateDirectory(folder);
            foreach(char c in Path.GetInvalidFileNameChars())title=title.Replace(c,'_');
            title=title.Trim().Trim('.');
            var basename=Path.Combine(folder,title.Substring(0,Math.Min(65,title.Length))+
                "-clip-"+TimeSpan.FromSeconds(start).ToString(@"hhmmss")+"-"+TimeSpan.FromSeconds(end).ToString(@"hhmmss")+
                (comments!=null?"【弹幕版】":""));
            string stem=basename;
            for(int n=2;File.Exists(stem+".mp4")||File.Exists(stem+".ass");n++)stem=basename+"-"+n;
            string tmp=Path.Combine(folder,"clip-"+Guid.NewGuid().ToString("N")+".partial");
            string video=tmp+".mp4",ass=tmp+".ass";
            try{
                if(comments!=null && Slice(comments,ass,start,end,ct)==0)
                    throw new InvalidOperationException("选段内没有弹幕，请调整范围或关闭弹幕。");
                var args=new List<string>{"-nostdin","-hide_banner","-loglevel","error","-progress","pipe:1","-nostats","-n","-ss",start.ToString("0.000",Inv),
                    "-i",input,"-t",(end-start).ToString("0.000",Inv),"-map","0:v:0","-map","0:a:0?","-sn"};
                if(comments!=null)args.AddRange(new[]{"-vf","ass="+Path.GetFileName(ass)});
                if(comments!=null||exact)args.AddRange(new[]{"-c:v","libx264","-threads","4","-preset","veryfast","-crf","18","-c:a","aac","-b:a","192k"});
                else args.AddRange(new[]{"-c","copy"});
                args.AddRange(new[]{"-movflags","+faststart",video});
                var r=await Cli.Wrap(VideoCompressService.FfmpegPath).WithWorkingDirectory(folder).WithArguments(args)
                    .WithStandardOutputPipe(PipeTarget.ToDelegate(line=>{
                        if(line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12),out var us))
                            progress?.Report(Math.Max(0,Math.Min(1,us/1000000d/(end-start))));
                    })).WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var check=MediaProbe.Probe(video);
                if(r.ExitCode!=0 || check==null || string.IsNullOrEmpty(check.VideoCodec)||Math.Abs(check.DurationSec-(end-start))>.5)
                    throw new InvalidDataException("切片失败或时长不符，请调整选段。"+r.StandardError.Substring(0,Math.Min(160,r.StandardError.Length)));
                if(comments!=null)File.Move(ass,stem+".ass");
                File.Move(video,stem+".mp4");
                return stem+".mp4";
            }finally{
                foreach(var p in new[]{video,ass})try{File.Delete(p);}catch(IOException){}
            }
        }
    }
}
