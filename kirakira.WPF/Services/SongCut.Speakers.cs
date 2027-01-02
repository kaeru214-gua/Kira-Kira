using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.IO;
using System.Text;
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static readonly Dictionary<string,Dictionary<int,string>> LabelCache=new Dictionary<string,Dictionary<int,string>>();
        internal static Dictionary<int,string> Speakers(string file,int start,int duration,List<double[]> spans,CancellationToken token,bool centiseconds=false)
        {
            var labels=new Dictionary<int,string>();
            string db=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"kirakira","Speakers","trio.npz");
            string folder=Path.Combine(AppContext.BaseDirectory,"lib","perform");
            if((centiseconds&&!File.Exists(db))||!File.Exists(Python())||!File.Exists(Path.Combine(folder,"speakers.py"))||!spans.Any(x=>x[1]-x[0]>=2))return labels;
            try{
                string key=JsonConvert.SerializeObject(new{file,start,duration,spans,centiseconds,source=File.GetLastWriteTimeUtc(file),profile=File.GetLastWriteTimeUtc(db),library=SpeakerLibrary.Revision});
                lock(LabelCache)if(LabelCache.TryGetValue(key,out var cached))return cached;
                if(!centiseconds){
                    var lines=spans.Select(x=>new CaptionBook.Cue{Start=x[0],End=x[1]}).ToArray();
                    SpeakerLibrary.Identify(file,start,lines,false,token);
                    token.ThrowIfCancellationRequested();
                    foreach(var line in lines.Where(c=>c.Speaker.Length>0))labels[start+(int)Math.Floor(line.Start)]=line.Speaker;
                }else using(var limit=CancellationTokenSource.CreateLinkedTokenSource(token)){
                    limit.CancelAfter(TimeSpan.FromSeconds(60));
                    using(var p=Process.Start(new ProcessStartInfo(Python(),"-B -s speakers.py"){
                        WorkingDirectory=folder,CreateNoWindow=true,UseShellExecute=false,
                        RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                    using(limit.Token.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}})){
                        var output=p.StandardOutput.ReadToEndAsync();
                        var err=p.StandardError.ReadToEndAsync();
                        var data=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new{db,file,start,singing=centiseconds,length=duration,segments=spans,ff=VideoCompressService.FfmpegPath}));
                        p.StandardInput.BaseStream.Write(data,0,data.Length);p.StandardInput.Close();
                        p.WaitForExit();token.ThrowIfCancellationRequested();
                        if(p.ExitCode!=0){Serilog.Log.Debug("声纹分析不可用 {Reason}",err.GetAwaiter().GetResult());return labels;}
                        foreach(var item in JArray.Parse(output.GetAwaiter().GetResult())){
                            var name=(string)item[1];
                            if(name=="合唱"||name=="乃琳"||name=="嘉然"||name=="贝拉")labels[centiseconds?100*start+(int)Math.Round(100*(double)item[0]):start+(int)Math.Floor((double)item[0])]=name;
                        }
                    }
                }
                lock(LabelCache){
                    if(LabelCache.Count>=64)LabelCache.Remove(LabelCache.Keys.First());
                    LabelCache[key]=labels;
                }
            }catch(Exception ex)when(!token.IsCancellationRequested){Serilog.Log.Debug(ex,"声纹识别未完成");}
            return labels;
        }
    }
}
