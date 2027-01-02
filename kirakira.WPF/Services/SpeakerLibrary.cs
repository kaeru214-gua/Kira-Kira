#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    internal sealed class SpeakerProfile
    {
        public string Name="",Rgb="FFFFFF";
        public string Room="",Words="",Title="",Tags="";
        public CoverPlan? Template;
        public string RecordingTitle(string anchor,string title,DateTimeOffset date){
            var result=Title.Replace("{主播}",anchor).Replace("{日期}",date.ToString("yyyy年MM月dd日")).Replace("{标题}",title);
            if(result.Length>80)throw new InvalidDataException("主播投稿模板生成的标题超过 80 字，请缩短。");
            return result;
        }
        public int Effect;
        public float[] Voice=Array.Empty<float>();
        public override string ToString()=>Name+(Voice.Length>0?" · 有声纹":" · 仅样式");
        internal void Validate(){
            if(string.IsNullOrWhiteSpace(Name)||Name.Length>32||Name.Trim()!=Name||
                Regex.IsMatch(Name,@"[<>{}\\,\p{Cc}]|^说话人\s*\d+$"))
                throw new InvalidDataException("请填写 1～32 个字的名字，不要用临时编号、英文逗号或特殊符号。");
            if(!Regex.IsMatch(Rgb??"",@"\A[0-9A-F]{6}\z")||Effect<0||Effect>2)
                throw new InvalidDataException("请检查字幕样式和应援色，例如 #56C4DF。");
            if(Room==null||Room!=""&&!Regex.IsMatch(Room,@"\A[1-9][0-9]{0,11}\z")||Words==null||Words.Length>4096||
                Title==null||Title.Length>80||Title.Any(char.IsControl)||Tags==null||Tags.Length>512||Tags.Any(char.IsControl))
                throw new InvalidDataException("请核对房间号、标题和标签。");
            if(Words!="")CaptionBook.DictionaryRule(Words);
            if(Voice==null||Voice.Length!=0&&(Voice.Length!=192||!(Math.Abs(Voice.Sum(x=>x*x)-1)<.02)))
                throw new InvalidDataException("声纹数据不完整，请重新选取样本。");
        }
        internal void Apply(CaptionBook.Cue cue){
            cue.Speaker=Name;cue.Color=0;cue.Ink=Rgb;cue.Effect=Effect;
        }
    }

    internal static class SpeakerLibrary
    {
        static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"kirakira","Speakers");
        static string Store=>Path.Combine(Folder,"profiles-v1.dat");
        static string Legacy=>Path.Combine(Folder,"trio.npz");
        internal static long Revision=>File.GetLastWriteTimeUtc(Store).Ticks;
        static readonly string Tools=Path.Combine(AppContext.BaseDirectory,"lib","perform");
        static readonly object Sync=new object();
        static readonly SemaphoreSlim Worker=new SemaphoreSlim(1,1);

        internal static SpeakerProfile[] Read(){
            lock(Sync){
                if(!File.Exists(Store))return Array.Empty<SpeakerProfile>();
                var bytes=ProtectedData.Unprotect(File.ReadAllBytes(Store),null,DataProtectionScope.CurrentUser);
                var rows=JsonConvert.DeserializeObject<SpeakerProfile[]>(Encoding.UTF8.GetString(bytes))??throw new InvalidDataException("资料库无法读取");
                foreach(var row in rows)row.Validate();
                return rows;
            }
        }
        internal static SpeakerProfile? InRoom(string room){
            if(string.IsNullOrWhiteSpace(room))return null;
            return Read().FirstOrDefault(row=>row.Room==room);
        }
        internal static void Edit(string? previous,SpeakerProfile? profile){
            lock(Sync){
                var rows=Read().ToList();
                if(previous!=null&&rows.RemoveAll(x=>x.Name==previous)!=1)throw new InvalidDataException("资料已变化，请重新选择。");
                if(profile!=null){
                    profile.Validate();
                    if(profile.Room!=""&&rows.Any(x=>x.Room==profile.Room))throw new InvalidDataException("该房间已有投稿资料，请编辑原资料。");
                    if(rows.Any(x=>x.Name.Equals(profile.Name,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("已有同名资料，请从列表里选择后编辑。");
                    rows.Add(profile);
                }
                var data=ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(rows.OrderBy(x=>x.Name))),null,DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Folder);
                var temp=Store+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.WriteAllBytes(temp,data);
                    if(File.Exists(Store))File.Replace(temp,Store,null);
                    else File.Move(temp,Store);
                }finally{File.Delete(temp);}
            }
        }
        static JToken Run(object request,int minutes,CancellationToken token){
            if(!RecordingModeSettings.AutoRecordEnabled)throw new InvalidOperationException("请切换到录制模式后使用声纹。");
            if(!File.Exists(ModelDepot.Python)||!File.Exists(Path.Combine(Tools,"speakers.py"))||!File.Exists(Path.Combine(Tools,"voice.onnx")))
                throw new FileNotFoundException("请在模型管理中检查录制环境和声纹模型。");
            Worker.Wait(token);
            try{
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromMinutes(minutes));
                using var proc=Process.Start(new ProcessStartInfo(ModelDepot.Python,"-B -s speakers.py"){
                    UseShellExecute=false,WorkingDirectory=Tools,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true});
                using var kill=limit.Token.Register(()=>{
                    try{if(!proc.HasExited)proc.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
                });
                var output=proc.StandardOutput.ReadToEndAsync();
                var errors=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
                var bytes=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(request));
                using(var input=proc.StandardInput.BaseStream)input.Write(bytes,0,bytes.Length);
                proc.WaitForExit();
                token.ThrowIfCancellationRequested();
                errors.GetAwaiter().GetResult();
                if(limit.IsCancellationRequested)throw new TimeoutException("声纹分析超时，请缩短选区。");
                if(proc.ExitCode!=0)throw new IOException("声纹分析失败，请检查录制环境和音频。");
                return JToken.Parse(output.GetAwaiter().GetResult());
            }finally{Worker.Release();}
        }
        internal static float[] Sample(string file,CancellationToken token){
            var data=Run(new{reference=true,file,ff=VideoCompressService.FfmpegPath},2,token);
            return data["voice"]?.ToObject<float[]>()??throw new InvalidDataException("样本太短或声音混杂，请选择开头有 8～32 秒单人清晰说话的文件。");
        }

        // Anonymous labels are local to a single subtitle track. Never use them as verified names in summaries.
        internal static string Identify(string file,double offset,CaptionBook.Cue[] lines,bool anonymous,CancellationToken token,bool singing=false){
            try{
                var profiles=Read();
                if(!anonymous&&!profiles.Any(x=>x.Voice.Length>0)&&!File.Exists(Legacy))return "";
                if(!lines.Any(c=>c.End-c.Start>=2))return "没有足够长的单句，可手动标注。";
                var data=Run(new{db=Legacy,file,anonymous,singing,ff=VideoCompressService.FfmpegPath,
                    profiles=profiles.Where(x=>x.Voice.Length>0).Select(x=>new{name=x.Name,voice=x.Voice}),
                    segments=lines.Select(c=>new[]{offset+c.Start,offset+c.End}),end=offset+lines.Max(c=>c.End)},
                    2+lines.Length/30,token);
                foreach(var pair in data){
                    int i=(int?)pair[0]??-1;
                    var name=(string?)pair[1];
                    if(i<0||i>=lines.Length||string.IsNullOrWhiteSpace(name)||name!.Length>32||name.Any(char.IsControl))continue;
                    lines[i].Speaker=name;
                    profiles.FirstOrDefault(x=>x.Name==name)?.Apply(lines[i]);
                }
                return lines.Any(c=>c.Speaker.Length>0)?"说话人分组仅供参考，请试听核对。":"未能可靠分组，可手动标注。";
            }catch(Exception ex)when(!token.IsCancellationRequested){
                Serilog.Log.Debug("声纹处理未完成 {Reason}",ex.GetType().Name);
                return ex is InvalidOperationException||ex is FileNotFoundException||ex is TimeoutException?ex.Message:"声纹分析未完成，已保留字幕。";
            }
        }
    }
}
