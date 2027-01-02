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
    internal sealed partial class TimelineClip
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
            if(Path.GetFileName(file)=="直播录像.mp4")
            {
                var retained=Path.Combine(Path.GetDirectoryName(file)!,"直播弹幕.ass");
                if(File.Exists(retained))return retained;
            }
            if(!File.Exists(xml))throw new FileNotFoundException("没有找到这场录播的同名 ASS 或 XML，可关闭弹幕导出。");
            Directory.CreateDirectory(folder);
            var path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".ass");
            if(DanmakuConverter.Convert(xml,path)!=0 || !File.Exists(path))throw new InvalidDataException("XML 弹幕转换失败");
            return path;
        }

        internal static IEnumerable<string> SessionFolders(string anchor){
            foreach(var dir in Directory.EnumerateDirectories(anchor)){
                if(!RecordingArchive.Session(dir))continue;
                var year=Path.GetFileName(dir);
                if(year.Length!=4||!int.TryParse(year,out _)){yield return dir;continue;}
                foreach(var m in Directory.EnumerateDirectories(dir)){
                    if(!int.TryParse(Path.GetFileName(m),out var month)||month<1||month>12||!RecordingArchive.Session(m))continue;
                    foreach(var folder in Directory.EnumerateDirectories(m))if(RecordingArchive.Session(folder))yield return folder;
                }
            }
        }

        internal static IEnumerable<TimelineClip> Archived(string? root, string? roomName, int? room)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
            foreach (var anchor in Directory.GetDirectories(root!))
            {
                var name = Path.GetFileName(anchor);
                if ((room.HasValue && name!=roomName) || (File.GetAttributes(anchor)&FileAttributes.ReparsePoint)!=0) continue;
                foreach (var dir in SessionFolders(anchor))
                {
                    var session = Path.GetFileName(dir);
                    var file = Path.Combine(dir,"直播录像.mp4");
                    if (session.Length < 21 || !RecordingArchive.Session(dir) || !File.Exists(file) ||
                        !DateTime.TryParseExact(session.Substring(0,19),"yyyy-MM-dd HH-mm-ss",CultureInfo.InvariantCulture,
                            DateTimeStyles.None,out var date)) continue;
                    yield return new TimelineClip { PathName=file, Room=room?.ToString()??"", Anchor=name,
                        Title=session.Substring(20), Date=date };
                }
            }
        }

        // An active recording's XML is still open. Consume complete messages only.
        internal static List<ClipMessage> RecordedChat(string file,CancellationToken ct)
        {
            var messages=new List<ClipMessage>();
            var xml=Path.ChangeExtension(file,".xml");
            if (!File.Exists(xml)) return messages;
            using var stream=File.Open(xml,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=System.Xml.XmlReader.Create(stream,new System.Xml.XmlReaderSettings{
                DtdProcessing=System.Xml.DtdProcessing.Prohibit, XmlResolver=null });
            try
            {
                while(reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if(reader.NodeType!=System.Xml.XmlNodeType.Element || (reader.Name!="d"&&reader.Name!="sc"))continue;
                    bool sc=reader.Name=="sc";
                    var value=sc?reader.GetAttribute("ts")?.Replace(',','.'):reader.GetAttribute("p")?.Split(',')[0];
                    double.TryParse(reader.GetAttribute("price")?.Replace(',','.'),NumberStyles.Float,Inv,out double price);
                    if(!double.TryParse(value,NumberStyles.Float,Inv,out double t) || !(t>=0 && t<86400))continue;
                    var text=reader.ReadString();
                    if(reader.NodeType==System.Xml.XmlNodeType.EndElement && !string.IsNullOrWhiteSpace(text))
                        messages.Add(new ClipMessage(t,text,sc,price));
                }
            }
            catch(System.Xml.XmlException) when(stream.Position==stream.Length) { /* Open document or incomplete last tag. */ }
            return messages;
        }

        static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        static string Stamp(double s)=>TimeSpan.FromMilliseconds(Math.Round(s*100)*10).ToString(@"h\:mm\:ss\.ff");

        // Recompute the visible part of a moving comment, including one already on screen at the cut.
        static string CropMotion(string text,double from,double to,double duration)
        {
            return System.Text.RegularExpressions.Regex.Replace(text,@"\\move\(([^()]*)\)",m=>{
                var raw=m.Groups[1].Value.Split(',');
                if(raw.Length!=4 && raw.Length!=6)return m.Value;
                var v=new double[raw.Length];
                for(int i=0;i<v.Length;i++)if(!double.TryParse(raw[i],NumberStyles.Float,Inv,out v[i]))return m.Value;
                double first=v.Length==6?v[4]:0, last=v.Length==6?v[5]:duration;
                if(last<=first){first=0;last=duration;}
                string At(int axis,double time) => (v[axis]+(v[axis+2]-v[axis])*Math.Min(1,Math.Max(0,(time-first)/(last-first)))).ToString("0.###",Inv);
                string Point(double time)=>At(0,time)+","+At(1,time);
                if(to<=first || from>=last)return @"\pos("+Point(from)+")";
                return @"\move("+Point(from)+","+Point(to)+","+
                    Math.Round(Math.Max(0,first-from)).ToString(Inv)+","+Math.Round(Math.Min(to,last)-from).ToString(Inv)+")";
            });
        }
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
                if(b.TotalSeconds<=start || a.TotalSeconds>=end || b<=a)continue;
                double visibleStart=Math.Max(a.TotalSeconds,start), visibleEnd=Math.Min(b.TotalSeconds,end);
                f[1]=Stamp(visibleStart-start);
                f[2]=Stamp(visibleEnd-start);
                if(f[1]==f[2])continue;
                if(a.TotalSeconds<start || b.TotalSeconds>end)
                    f[9]=CropMotion(f[9],(visibleStart-a.TotalSeconds)*1000,(visibleEnd-a.TotalSeconds)*1000,(b-a).TotalMilliseconds);
                writer.WriteLine(string.Join(",",f));count++;
            }
            return count;
        }

        internal static Task<string> Export(string input,string folder,string title,double start,double end,
            IEnumerable<string>? comments,CancellationToken ct,IProgress<double>? progress=null,bool exact=false)
            => ExportLayers(input,folder,title,start,end,comments,ct,progress,exact,Array.Empty<ClipLayer>());

        internal static async Task<string> ExportLayers(string input,string folder,string title,double start,double end,
            IEnumerable<string>? comments,CancellationToken ct,IProgress<double>? progress,bool exact,ClipLayer[] layers)
        {
            return await Encode(input,folder,title,start,end,comments,ct,progress,exact,layers,false,false,false).ConfigureAwait(false);
        }
        static async Task<string> Encode(string input,string folder,string title,double start,double end,
            IEnumerable<string>? comments,CancellationToken ct,IProgress<double>? progress,bool exact,ClipLayer[] layers,
            bool join,bool fadeIn,bool fadeOut)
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
            var cleanup=new List<string>{video,ass};
            try{
                bool hasChat=comments!=null && Slice(comments,ass,start,end,ct)>0;
                if(comments!=null && !hasChat && !join)
                    throw new InvalidOperationException("选段内没有弹幕，请调整范围或关闭弹幕。");
                var args=new List<string>{"-nostdin","-hide_banner","-loglevel","error","-progress","pipe:1","-nostats","-n","-ss",start.ToString("0.000",Inv),
                    "-i",input};
                var fade=Fade(start,end,fadeIn,fadeOut,false);
                var original=layers.Any(l=>l.Sound||l.Processing||l.Zoom||l.Mask||l.Transform)?MediaProbe.Probe(input)??throw new InvalidDataException("无法读取源视频参数"):null;
                var portrait=Array.FindIndex(layers,l=>l.Vertical&&l.Follow);
                if(portrait>=0&&layers[portrait].Camera==null&&!layers.Any(l=>l.PathX!=null&&l.PathX.Length>0&&l.End>start&&l.Start<end)){
                    layers=(ClipLayer[])layers.Clone();
                    layers[portrait]=layers[portrait].Copy();
                    layers[portrait].CropCenters=ClipSync.AutoCrop(input,start,end,ct);
                }
                bool mix=ClipLayer.NeedsMix(layers,original);
                if(layers.Length>0||fade.Length>0)ClipLayer.Compose(args,layers,hasChat?ass:null,start,end,tmp,cleanup,fade,original,Fade(start,end,fadeIn,fadeOut,true));
                else {
                    args.AddRange(new[]{"-map","0:v:0"});
                    if(hasChat)args.AddRange(new[]{"-vf","setpts=PTS-STARTPTS,ass="+Path.GetFileName(ass)});
                }
                args.AddRange(new[]{"-t",(end-start).ToString("0.000",Inv),"-map",mix?"[mixed]":"0:a:0?","-sn"});
                if(!mix&&fade.Length>0)args.AddRange(new[]{"-af",Fade(start,end,fadeIn,fadeOut,true).TrimStart(',')});
                if(join)args.AddRange(new[]{"-pix_fmt","yuv420p","-video_track_timescale","90000"});
                if(layers.Length>0||comments!=null||exact)args.AddRange(new[]{"-c:v","libx264","-threads","4","-preset","veryfast","-crf","18","-c:a","aac","-b:a","192k"});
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
                foreach(var p in cleanup)try{File.Delete(p);}catch(IOException){}
            }
        }
    }
}
