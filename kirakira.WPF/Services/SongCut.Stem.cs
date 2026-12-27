using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        double[] singingPitch;
        bool[] singingActivity;
        string stemSource;
        int stemStart, stemEnd;
        int screenChecks;
        static readonly SemaphoreSlim StemGate=new SemaphoreSlim(1,1);
        string Separate(string file,CancellationToken ct)
        {
            var dir=Path.Combine(AppContext.BaseDirectory,"lib","perform");
            if(End-Start>1800 || End<=Start || !File.Exists(Python()) ||
                !File.Exists(ModelDepot.Existing(3)) || !File.Exists(Path.Combine(dir,"stem.py")))return null;
            string mix=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".wav"), vocal=mix+".voice.wav";
            bool keep=false;
            StemGate.Wait(ct);
            try{
                Run(Path.GetDirectoryName(file), $@"-ss {Start} -i ""{file}"" -t {End-Start} -vn -ar 44100 -ac 2 -c:a pcm_s16le ""{mix}""",s=>s.CopyTo(Stream.Null),ct);
                using(var p=Process.Start(new ProcessStartInfo(Python(), $@"stem.py ""{mix}"" ""{vocal}"" ""{ModelDepot.Existing(3)}"""){
                    WorkingDirectory=dir,CreateNoWindow=true,UseShellExecute=false,RedirectStandardError=true}))
                using(ct.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}})){
                    var drain=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
                    p.WaitForExit();ct.ThrowIfCancellationRequested();
                    if(p.ExitCode!=0 || !File.Exists(vocal))return null;
                }
                var slice=new SongCut{End=End-Start};
                var contour=slice.Contour(vocal,ct,out var activity);
                if(activity.Count(x=>x)<12 || activity.Length<(End-Start-1)*25)return null;
                singingPitch=contour;singingActivity=activity;stemSource=file;stemStart=Start;stemEnd=End;
                keep=true;
                return vocal;
            }catch(Exception e) when(!ct.IsCancellationRequested){Serilog.Log.Warning(e,"分离失败，回退混音");return null;}
            finally{StemGate.Release();File.Delete(mix);if(!keep)File.Delete(vocal);}
        }

        // Voiced candidates. Gap fills require manual review before upload.
        readonly System.Collections.Generic.List<(int begin,int end,string text)> draftRows=
            new System.Collections.Generic.List<(int,int,string)>();
        void DraftTimeline(string[] candidate,int originMs)
        {
            if(singingActivity==null || draftRows.Count!=0)return;
            var rows=candidate.SelectMany(row=>Stamp.Matches(row).Cast<System.Text.RegularExpressions.Match>()
                .Select(m=>(tick:(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*100+
                    (int.Parse(m.Groups[3].Value.PadRight(3,'0'))+originMs)/10,text:LyricText(row))))
                .OrderBy(x=>x.tick).Take(1000).ToArray();
            for(int i=0;i<rows.Length;i++){
                var row=rows[i];
                if(row.text=="" || row.tick<0)continue;
                int end=Math.Min(row.tick+1200,i+1<rows.Length?rows[i+1].tick:row.tick+600);
                int a=row.tick/4,b=Math.Min(singingActivity.Length,end/4);
                if(b-a<8)continue;
                int first=-1,last=-1,voiced=0;
                for(int j=a;j<b;j++){
                    if(!singingActivity[j] || singingPitch[j]<=0)continue;
                    if(first<0)first=j;
                    last=j;voiced++;
                }
                if(voiced<Math.Max(6,(b-a)/6))continue;
                draftRows.Add((Math.Max(row.tick,first*4-12),Math.Min(end,last*4+20),row.text));
            }
        }
        string DraftAss(string source,CancellationToken ct)
            =>StaffLyrics(Room(source),draftRows,source,ct);

        string CheckSinging(string aligned,out int count)
        {
            var rows=aligned.Split('\n');
            var kept=new System.Collections.Generic.List<string>();
            int Tick(string line){
                var g=Stamp.Match(line).Groups;
                return ((int.Parse(g[1].Value)*60+int.Parse(g[2].Value)-Start)*100+
                    int.Parse(g[3].Value.PadRight(3,'0'))/10)/4;
            }
            for(int i=0;i+1<rows.Length;i+=2){
                int a=Math.Max(0,Tick(rows[i])),b=Math.Min(singingActivity.Length,Tick(rows[i+1]));
                int active=0;
                for(int j=a;j<b;j++)if(singingActivity[j])active++;
                if(active<Math.Max(5,(b-a)/8))continue;
                kept.Add(rows[i]);kept.Add(rows[i+1]);
            }
            count=kept.Count/2;
            return string.Join("\n",kept);
        }

        internal bool SourceLyrics { get; private set; }
        // Stable position, different words over time. Never turn OCR fragments into subtitles.
        internal async Task<bool> HasScreenLyrics(string file,CancellationToken ct){
            if(End-Start<15)return false;
            try{
                var engine=OcrEngine.TryCreateFromUserProfileLanguages();
                if(engine==null)return false;
                var rows=new System.Collections.Generic.List<(int frame,double x,double y,double h,string text)>();
                for(int frame=0;frame<7;frame++){
                    ct.ThrowIfCancellationRequested();
                    int at=Start+(int)((End-Start)*(.12+.123*frame));
                    using(var bytes=new MemoryStream())
                    using(var stream=new InMemoryRandomAccessStream()){
                        Run(Path.GetDirectoryName(file),$@"-ss {at} -i ""{file}"" -frames:v 1 -vf ""scale=1920:-2,crop=iw:ih*0.32:0:ih*0.68"" -c:v png -f image2pipe -",s=>s.CopyTo(bytes),ct);
                        if(bytes.Length==0)continue;
                        bytes.Position=0;
                        var sink=stream.AsStreamForWrite();await bytes.CopyToAsync(sink,81920,ct).ConfigureAwait(false);await sink.FlushAsync(ct).ConfigureAwait(false);
                        stream.Seek(0);
                        var decoder=await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                        using(var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false)){
                            var result=await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                            foreach(var line in result.Lines){
                                var text=Clean(line.Text);
                                if(text.Length<4||text.Length>56||text.Count(char.IsLetter)<4||line.Words.Count==0||
                                    System.Text.RegularExpressions.Regex.IsMatch(line.Text,@"[:：@]|关注|直播间|弹幕|粉丝|房间号|感谢|赠送|bilibili",System.Text.RegularExpressions.RegexOptions.IgnoreCase))continue;
                                var x=line.Words.Min(w=>w.BoundingRect.Left);
                                var y=line.Words.Average(w=>w.BoundingRect.Top);
                                var h=line.Words.Average(w=>w.BoundingRect.Height);
                                if(x>1280||h<18||h>100||y<6)continue;
                                rows.Add((frame,x,y,h,text));
                            }
                        }
                    }
                }
                foreach(var anchor in rows){
                    var band=rows.Where(r=>(Math.Abs(r.x-anchor.x)<48 || (r.x>400 && anchor.x>400))&&Math.Abs(r.y-anchor.y)<14&&Math.Abs(r.h-anchor.h)<anchor.h*.38).ToArray();
                    if(band.Select(r=>r.frame).Distinct().Count()<4||band.Select(r=>r.text).Distinct().Count()<4)continue;
                    if(band.Max(r=>r.frame)-band.Min(r=>r.frame)<4)continue;
                    if(band.Any(r=>rows.Count(other=>other.frame==r.frame&&Math.Abs(other.x-r.x)<35)>=4))continue;
                    return true;
                }
            }catch(Exception ex)when(!ct.IsCancellationRequested){Serilog.Log.Debug(ex,"画面歌词检测不可用");}
            return false;
        }

        // OCR can corroborate a weak voice match, never supply lyrics by itself.
        async Task<bool> ScreenMatch(string file,double at,string line,CancellationToken ct)
        {
            if(screenChecks>=16 || Clean(line).Length<4)return false;
            screenChecks++;
            try{
                var tag=System.Text.RegularExpressions.Regex.IsMatch(line,@"[\u3040-\u30ff]")?"ja":
                    System.Text.RegularExpressions.Regex.IsMatch(line,@"[\uac00-\ud7af]")?"ko":
                    System.Text.RegularExpressions.Regex.IsMatch(line,@"[\u4e00-\u9fff]")?"zh":"en";
                var language=OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(x=>x.LanguageTag.StartsWith(tag,StringComparison.OrdinalIgnoreCase));
                var engine=language==null?OcrEngine.TryCreateFromUserProfileLanguages():OcrEngine.TryCreateFromLanguage(language);
                if(engine==null)return false;
                using(var bytes=new MemoryStream())
                using(var stream=new InMemoryRandomAccessStream()){
                    Run(Path.GetDirectoryName(file), $@"-ss {(int)at} -i ""{file}"" -frames:v 1 -vf scale=1600:-2 -c:v png -f image2pipe -",s=>s.CopyTo(bytes),ct);
                    bytes.Position=0;
                    var sink=stream.AsStreamForWrite();await bytes.CopyToAsync(sink,81920,ct).ConfigureAwait(false);await sink.FlushAsync(ct).ConfigureAwait(false);
                    stream.Seek(0);
                    var decoder=await BitmapDecoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
                    using(var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied).AsTask(ct).ConfigureAwait(false)){
                        var result=await engine.RecognizeAsync(bitmap).AsTask(ct).ConfigureAwait(false);
                        return result.Lines.Any(x=>Clean(x.Text).Contains(Clean(line)));
                    }
                }
            }catch(Exception) when(!ct.IsCancellationRequested){return false;}
        }
    }
}
