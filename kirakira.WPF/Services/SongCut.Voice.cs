using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        public static string VoiceRoot => Path.Combine(Library,"声纹");
        public string VoiceReport="";
        internal bool ReviewVoice;
        static readonly SemaphoreSlim VoiceGate=new SemaphoreSlim(1,1);
        static string Python()
        {
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs","Python","Python310","python.exe");
            if(File.Exists(path)) return path;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Python310","python.exe");
        }
        public static void PrepareLibrary()
        {
            Directory.CreateDirectory(Path.Combine(Library,"原唱"));
            Directory.CreateDirectory(Path.Combine(Library,"歌词"));
            foreach(var room in Themes.Keys) Directory.CreateDirectory(Path.Combine(VoiceRoot,room));
        }
        internal void DecideVoice(JObject data)
        {
            double? host=(double?)data["host"], original=(double?)data["original"], motion=(double?)data["motion"];
            bool singing=Kind=="演唱" || Kind=="翻唱" || Kind=="唱跳";
            bool dancing=Kind=="舞蹈" || Kind=="翻跳" || Kind=="唱跳";
            bool moves=motion>=.12;
            bool same=original>=.65, different=original<=.25;
            bool speaker=host>=.56;
            string hint="";
            if(Conflicting || (same && (singing || speaker)) || (different && Kind=="翻跳"))
            { Kind="待确认"; ReviewVoice=true; hint="人声与表演线索冲突，可能有垫音"; }
            else if(same && moves && dancing && !singing)
            { Kind="翻跳"; }
            else if((different || speaker) && singing && !same)
            {
                if(different && speaker) Kind=dancing && moves?"唱跳":"翻唱";
                else if(Kind=="演唱") {hint="暂定翻唱，需确认";ReviewVoice=true;}
            }
            else if(different && !singing) {hint="与原唱差异大，待核对";ReviewVoice=true;}
            if(Kind=="翻跳" && !(same && moves)) ReviewVoice=true;
            if((int?)data["windows"]<2) ReviewVoice=true;
            if(Kind=="待确认")ReviewVoice=true;
            string Value(double? v)=>v.HasValue?v.Value.ToString("0.00"):"无参考";
            VoiceReport=$"主播 {Value(host)} · 原唱 {Value(original)} · 运动 {Value(motion)}  {hint}";
        }
        public async Task AnalyzeVoice(string file,CancellationToken token)
        {
            var room=Room(file);
            if(room=="") { VoiceReport="未识别房间"; ReviewVoice=true; return; }
            await VoiceGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ReviewVoice=false;
                PrepareLibrary();
                var matches=Directory.EnumerateFiles(Path.Combine(Library,"原唱"))
                    .Where(p=>new[]{".mp3",".wav",".flac",".mp4",".m4a",".aac",".ogg"}.Contains(Path.GetExtension(p).ToLowerInvariant())
                        && Clean(Track)!="" && Clean(Path.GetFileNameWithoutExtension(p).Split(new[]{" - "},2,StringSplitOptions.None).Last())==Clean(Track)).Take(2).ToList();
                string reference=matches.Count==1?matches[0]:null;
                double duration=reference==null?0:MediaProbe.Probe(reference)?.DurationSec??0;
                string folder=Path.Combine(AppContext.BaseDirectory,"lib","perform");
                var startInfo=new ProcessStartInfo(Python(),"-B -s analyze.py"){
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                startInfo.EnvironmentVariables.Remove("PYTHONPATH");
                using(var proc=Process.Start(startInfo))
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
                using(timeout.Token.Register(()=>{try{proc.Kill();}catch(InvalidOperationException){}}))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(4));
                    var output=proc.StandardOutput.ReadToEndAsync();
                    var error=proc.StandardError.ReadToEndAsync();
                    var job=new {file,ff=VideoCompressService.FfmpegPath,start=Start,length=End-Start,
                        room,db=VoiceRoot,reference,duration};
                    var buffer=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(job));
                    proc.StandardInput.BaseStream.Write(buffer,0,buffer.Length);
                    proc.StandardInput.Close();
                    await Task.Run(()=>proc.WaitForExit()).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(proc.ExitCode!=0) throw new IOException("声纹组件未能运行");
                    DecideVoice(JObject.Parse(await output.ConfigureAwait(false)));
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception ex)
            {
                ReviewVoice=true;
                VoiceReport="声纹分析未完成，请核对 Python 3.10、Torch 和模型 ("+ex.GetType().Name+")";
                Serilog.Log.Warning(ex,"声纹分析不可用");
            }
            finally { VoiceGate.Release(); }
        }
    }
}
