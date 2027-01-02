using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace kirakira.WPF.Services
{
    internal static class ModelDepot
    {
        internal static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"kirakira","Models");
        internal static readonly string Runtime=Path.Combine(Home,"python310-cpu-v1");
        internal static string Python=>Path.Combine(Runtime,"python.exe");
        internal static string Resolve(string folder,string name)
        {
            var local=Path.Combine(Home,name);
            return File.Exists(local)?local:Path.Combine(AppContext.BaseDirectory,"lib",folder,name);
        }
        internal static readonly string[] Names={"ggml-small-q5_1.bin","ggml-large-v3-turbo-q5_0.bin","story.gguf","demucs.pt"};
        static readonly string[] Hashes={"AE85E4A935D7A567BD102FE55AFC16BB595BDB618E11B2FC7591BC08120411BB","394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2","B139949C5BD74937AD8ED8C8CF3D9FFB1E99C866C823204DC42C0D91FA181897","A004B2790D73FFEAA535DB458A1A79B539DFDBAFBCCC31F275D07E632EBD7816"};
        internal static string Existing(int i)=>i==4?Python:Resolve(i==2?"Story":i==3?"perform":"whisper",Names[i]);
        internal static bool Installed(int i)=>File.Exists(Existing(i));
        internal static readonly string[] Titles={"增强转写 · 181 MiB","精细复听 · 547 MiB","智能摘要 · 1.03 GiB","人声分离 · 319 MiB","独立 Python 3.10 环境 · CPU 版"};
        static readonly HttpClient Client=new HttpClient{Timeout=Timeout.InfiniteTimeSpan};
        internal static string[] Sources(string url)
        {
            var mirror=url.Replace("https://huggingface.co/","https://hf-mirror.com/");
            return mirror==url?new[]{url}:new[]{url,mirror};
        }

        internal static async Task Download(string url,string expected,string file,Action<string> show,CancellationToken token)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var partial=file+".partial";
            Exception error=null;
            foreach(var source in Sources(url))
            {
                for(int attempt=0;attempt<2;attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        long offset=File.Exists(partial)?new FileInfo(partial).Length:0;
                        using var request=new HttpRequestMessage(HttpMethod.Get,source);
                        request.Headers.UserAgent.ParseAdd("kirakira/"+kirakiraVersion.FullSemVer);
                        if(offset>0)request.Headers.Range=new RangeHeaderValue(offset,null);
                        var host=new Uri(source).Host;
                        show("连接 "+host);
                        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(18000);
                        using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
                        if((int)response.StatusCode==416){File.Delete(partial);continue;}
                        response.EnsureSuccessStatusCode();
                        if((int)response.StatusCode!=206)offset=0;
                        else if(response.Content.Headers.ContentRange?.From!=offset)throw new InvalidDataException("续传位置不符");
                        long size=offset+(response.Content.Headers.ContentLength??0);
                        using(var stream=await response.Content.ReadAsStreamAsync())
                        using(var output=new FileStream(partial,offset>0?FileMode.Append:FileMode.Create,FileAccess.Write,FileShare.None,81920,true))
                        {
                            var buffer=new byte[81920];
                            var watch=Stopwatch.StartNew();
                            while(true)
                            {
                                timeout.CancelAfter(25000);
                                int read=await stream.ReadAsync(buffer,0,buffer.Length,timeout.Token);
                                if(read==0)break;
                                offset+=read;
                                if(offset>1500000000L)throw new InvalidDataException("下载超出限制");
                                await output.WriteAsync(buffer,0,read,token);
                                if(watch.ElapsedMilliseconds>250){
                                    show(host+"  "+(offset>>20)+" MiB"+(size>0?"  "+Math.Min(100,offset*100/size)+"%":""));
                                    watch.Restart();
                                }
                            }
                        }
                        token.ThrowIfCancellationRequested();
                        show("校验文件…");
                        if(!await Valid(partial,expected))
                        {
                            File.Delete(partial);
                            if(attempt==0)continue;
                            throw new InvalidDataException("文件校验未通过");
                        }
                        if(File.Exists(file))File.Replace(partial,file,null);
                        else File.Move(partial,file);
                        return;
                    }
                    catch(Exception ex){token.ThrowIfCancellationRequested();error=ex;break;}
                }
            }
            throw new IOException(error?.Message??"下载失败，请继续重试");
        }

        static Task<bool> Valid(string file,string sha)=>Task.Run(()=>{
            using var h=SHA256.Create();
            using var f=File.OpenRead(file);
            return BitConverter.ToString(h.ComputeHash(f)).Replace("-","").Equals(sha,StringComparison.OrdinalIgnoreCase);
        });

        internal static async Task<string> Repair()
        {
            if(!await Gate.WaitAsync(0))return "请先等待组件下载完成。";
            int fixedCount=0;
            try{
                for(int i=0;i<4;i++){
                    if(!Installed(i)||await Valid(Existing(i),Hashes[i]))continue;
                    if(VideoCompressService.Recognizing)throw new IOException("有新识别任务，请稍后重试");
                    await Install(i,_=>{},CancellationToken.None,true);
                    fixedCount++;
                }
                if(RecordingModeSettings.AutoRecordEnabled && (!Installed(4)||!File.Exists(Path.Combine(Runtime,"python310.zip")))){
                    await InstallRuntime(_=>{},CancellationToken.None);
                    fixedCount++;
                }
                return $"已检查已安装的可选模型及录制环境，修复 {fixedCount} 项。"+
                    (File.Exists(VideoCompressService.FfmpegPath)?"":"缺少内置编码器，请重新安装客户端。");
            }finally{Gate.Release();}
        }
        internal static async Task Install(int i,Action<string> show,CancellationToken token,bool repair=false)
        {
            if(i>=3 && !Installed(4))await InstallRuntime(show,token);
            if(i==4 || (!repair && Installed(i)))return;
            var url=i==3?"https://download.pytorch.org/torchaudio/models/hdemucs_high_trained.pt":
                i==2?"https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/main/Qwen3-1.7B-Q4_K_M.gguf":
                "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/"+Names[i];
            await Download(url,Hashes[i],Path.Combine(Home,Names[i]),show,token);
        }
        internal static async Task DeleteAsync(int i)
        {
            if(!Gate.Wait(0))throw new IOException("请先暂停下载");
            try{
                if(i==4 && RecordingModeSettings.AutoRecordEnabled)throw new IOException("请先切换至观看模式");
                await Task.Run(()=>Remove(i));
                State[i]=null;
            }finally{Gate.Release();}
        }
        static void Remove(int i)
        {
            if(i==4){if(Directory.Exists(Runtime))Directory.Delete(Runtime,true);}
            else{
                var path=Existing(i);
                if(File.Exists(path))File.Delete(path);
                File.Delete(Path.Combine(Home,Names[i]+".partial"));
            }
        }

        internal static readonly string[] State=new string[5];
        static readonly CancellationTokenSource[] Jobs=new CancellationTokenSource[5];
        internal static bool Running(int i)=>Jobs[i]!=null;
        static readonly SemaphoreSlim Gate=new SemaphoreSlim(1);
        internal static void Pause(int i)=>Jobs[i]?.Cancel();
        internal static async Task Start(int i)
        {
            if(Running(i))return;
            if(i>=3&&!RecordingModeSettings.AutoRecordEnabled){State[i]="切换至录制模式后可用";return;}
            using var cancel=new CancellationTokenSource();
            Jobs[i]=cancel;
            State[i]="排队中";
            try{
                await Gate.WaitAsync(cancel.Token);
                try{await Install(i,s=>State[i]=s,cancel.Token);}
                finally{Gate.Release();}
                State[i]="已就绪";
            }
            catch(OperationCanceledException){State[i]=i==4?"准备已取消":"已暂停 · 可继续";}
            catch(Exception ex){State[i]="准备失败 · "+ex.Message;Serilog.Log.Warning(ex,"组件准备失败");}
            finally{Jobs[i]=null;}
        }
        internal static void OnMode(bool enabled)
        {
            if(!enabled){Pause(3);Pause(4);return;}
            if(!Installed(4))_=Start(4);
            else try{
                var file=Path.Combine(Runtime,"python310._pth");
                var lib=Path.Combine(AppContext.BaseDirectory,"lib","perform");
                if(!File.Exists(file)||!File.ReadAllLines(file).Contains(lib))
                    File.WriteAllLines(file,new[]{"python310.zip",".","site",lib},new System.Text.UTF8Encoding(false));
            }catch(IOException ex){State[4]=ex.Message;}
        }
        internal static async Task InstallRuntime(Action<string> show,CancellationToken token)
        {
            var archive=Path.Combine(AppContext.BaseDirectory,"lib","record-runtime.zip");
            show("检查离线环境包");
            if(!await Valid(archive,"B280F2D2727A3361E6D30B3A86DDEF17F2422196F0EC455FE1EFC03A6552E0D1"))
                throw new InvalidDataException("运行环境校验失败，请重新安装客户端");
            Directory.CreateDirectory(Home);
            var stage=Runtime+".new";
            if(Directory.Exists(stage))await Task.Run(()=>Directory.Delete(stage,true));
            try{
                var count=0;
                var extract=Task.Run(()=>{
                    using var z=ZipFile.OpenRead(archive);
                    foreach(var entry in z.Entries){
                        token.ThrowIfCancellationRequested();
                        var dest=Path.GetFullPath(Path.Combine(stage,entry.FullName));
                        if(!dest.StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        entry.ExtractToFile(dest);
                        if(++count%100==0)show("解压运行环境 "+count*100/z.Entries.Count+"%");
                    }
                });
                await extract;
                var lib=Path.Combine(AppContext.BaseDirectory,"lib","perform");
                File.WriteAllLines(Path.Combine(stage,"python310._pth"),new[]{"python310.zip",".","site",lib},new System.Text.UTF8Encoding(false));
                show("检查 Python 和音频组件…");
                await Task.Run(()=>{
                    using var p=Process.Start(new ProcessStartInfo(Path.Combine(stage,"python.exe"),
                        "-B -c \"import numpy,torch,torchaudio,onnxruntime,cv2,reading,shazamio_core\""){
                        WorkingDirectory=stage,UseShellExecute=false,CreateNoWindow=true});
                    if(!p.WaitForExit(90000)){p.Kill();throw new TimeoutException();}
                    if(p.ExitCode!=0)throw new IOException("环境自检失败，请检查 Windows x64 和 VC++ 运行库");
                });
                token.ThrowIfCancellationRequested();
                var old=Runtime+".previous-"+Guid.NewGuid().ToString("N");
                if(Directory.Exists(Runtime))Directory.Move(Runtime,old);
                try{Directory.Move(stage,Runtime);}
                catch{if(Directory.Exists(old)&&!Directory.Exists(Runtime))Directory.Move(old,Runtime);throw;}

            }
            finally{if(Directory.Exists(stage))await Task.Run(()=>Directory.Delete(stage,true));}
        }
    }
}

