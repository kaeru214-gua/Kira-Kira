#nullable disable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Services
{
    // A single local model slot. All changes to the worker are serialized by StoryDigest.Gate.
    internal static class LocalInference
    {
        static readonly string Folder=Path.Combine(AppContext.BaseDirectory,"lib","Story");
        static readonly string Server=Path.Combine(Folder,"llama-server.exe");
        static readonly HttpClient Client=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false});
        static readonly Timer Idle=new Timer(Release,null,Timeout.Infinite,Timeout.Infinite);
        static Process worker;
        static SafeFileHandle job;
        static Uri endpoint;
        static string key,loaded;
        static DateTime idleSince,retryAfter;
        internal static volatile string Status="按需加载千问";
        internal static int Threads=>Math.Max(1,Math.Min(4,Environment.ProcessorCount/2));
        internal sealed class Plan
        {
            public string Device="none",Name="处理器";
            public int Layers,Free;
            public override string ToString()=>Layers==0?Name+" · 处理器模式":Name+" · 可用显存 "+Free+" MiB · "+(Layers==99?"整模型加速":"部分加速");
        }
        internal static Plan Select(string listing)
        {
            // Prefer dedicated adapters. Never assume Vulkan0 is the discrete GPU.
            var plans=Regex.Matches(listing,@"(?m)^\s*(Vulkan\d+): ([^\r\n]+?) \((\d+) MiB, (\d+) MiB free\)").Cast<Match>()
                .Where(m=>!Regex.IsMatch(m.Groups[2].Value,@"Intel.*(UHD|HD Graphics|Iris)|llvmpipe|software",RegexOptions.IgnoreCase))
                .Select(m=>new Plan {Device=m.Groups[1].Value,Name=m.Groups[2].Value,Free=Math.Min(int.Parse(m.Groups[3].Value),int.Parse(m.Groups[4].Value))})
                .OrderByDescending(p=>p.Free);
            var plan=plans.FirstOrDefault();
            if(plan==null)return new Plan();
            // Qwen3 1.7B Q4_K_M. Leave room for the KV cache, renderer and other applications.
            if(plan.Free<900)return new Plan{Name=plan.Name+" · 显存紧张"};
            plan.Layers=plan.Free>=1650?99:Math.Min(23,(plan.Free-620)/39);
            return plan;
        }
        internal static Plan Detect()
        {
            try{
                var info=Info(Path.Combine(Folder,"llama-completion.exe"),"--list-devices",Folder);
                using(var p=Process.Start(info)){
                    var output=p.StandardOutput.ReadToEndAsync();
                    var errors=p.StandardError.ReadToEndAsync();
                    if(!p.WaitForExit(8000)){p.Kill();return new Plan();}
                    return Select(output.Result+"\n"+errors.Result);
                }
            }catch(Exception ex){Serilog.Log.Debug(ex,"模型设备检测失败");return new Plan();}
        }
        static ProcessStartInfo Info(string exe,string args,string dir)=>new ProcessStartInfo(exe,args){
            WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        // Use a Windows job so a crash of the editor cannot leave the GPU worker behind.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
        [DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(SafeFileHandle handle,int type,byte[] buffer,int length);
        [DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(SafeFileHandle handle,IntPtr process);
        static void KeepChild(Process p)
        {
            job=CreateJobObject(IntPtr.Zero,null);
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION.BasicLimitInformation.LimitFlags
            var limits=new byte[IntPtr.Size==8?144:112];
            BitConverter.GetBytes(0x2000).CopyTo(limits,16); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if(job.IsInvalid||!SetInformationJobObject(job,9,limits,limits.Length)||!AssignProcessToJobObject(job,p.Handle))
                throw new InvalidOperationException("无法托管本地摘要进程");
        }
        static void Stop()
        {
            job?.Dispose();job=null;
            try{if(worker!=null&&!worker.HasExited)worker.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            worker?.Dispose();worker=null;loaded=null;endpoint=null;key=null;
        }
        static void Release(object state)
        {
            if(!StoryDigest.Gate.Wait(0)){Idle.Change(5000,Timeout.Infinite);return;}
            try{
                if(worker==null)return;
                if(DateTime.UtcNow-idleSince<TimeSpan.FromSeconds(29)){Idle.Change(5000,Timeout.Infinite);return;}
                Stop();Status="空闲已释放模型";
            }finally{StoryDigest.Gate.Release();}
        }
        static async Task Start(string model,string id,CancellationToken token)
        {
            Stop();
            var plan=await Task.Run(Detect,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var args=$@"-m ""{Path.GetFileName(model)}"" -ngl {plan.Layers} --device {plan.Device} -fit off -t {Threads} -tb {Threads} -c 1024 -np 1 --no-warmup --offline --no-webui --no-slots --host 127.0.0.1 --port 0";
            var info=Info(Server,args,Path.GetDirectoryName(model));
            key=Guid.NewGuid().ToString("N");
            info.EnvironmentVariables["LLAMA_API_KEY"]=key;
            var ready=new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
            worker=new Process{StartInfo=info,EnableRaisingEvents=true};
            worker.Exited+=(s,e)=>ready.TrySetException(new IOException("千问运行器已退出"));
            int offloaded=0;
            DataReceivedEventHandler read=(s,e)=>{
                if(e.Data==null)return;
                var layers=Regex.Match(e.Data,@"offloaded (\d+)/\d+ layers to GPU");
                if(layers.Success)Interlocked.Exchange(ref offloaded,int.Parse(layers.Groups[1].Value));
                var port=Regex.Match(e.Data,@"server is listening on (http://127\.0\.0\.1:\d{1,5})\s*$");
                if(port.Success)ready.TrySetResult(new Uri(port.Groups[1].Value+"/completion"));
            };
            worker.OutputDataReceived+=read;worker.ErrorDataReceived+=read;
            worker.Start();KeepChild(worker);worker.BeginOutputReadLine();worker.BeginErrorReadLine();
            using(token.Register(()=>ready.TrySetCanceled()))endpoint=await ready.Task.ConfigureAwait(false);
            loaded=id;
            Status=offloaded>0?plan.Name+" · 已加载 "+offloaded+" 层到显卡":"千问 · 处理器模式";
        }
        internal static async Task<string> Complete(string model,string id,string prompt,CancellationToken token)
        {
            if(!File.Exists(Server)||DateTime.UtcNow<retryAfter)return null;
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(50));
            try{
                if(loaded!=id||worker==null||worker.HasExited)await Start(model,id,limit.Token).ConfigureAwait(false);
                using var request=new HttpRequestMessage(HttpMethod.Post,endpoint);
                request.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",key);
                request.Content=new StringContent(JsonConvert.SerializeObject(new{prompt,temperature=0,n_predict=70,cache_prompt=true,stop=new[]{"<|im_end|>","\n"}}),Encoding.UTF8,"application/json");
                using var response=await Client.SendAsync(request,limit.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                string json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var result=JObject.Parse(json);
                idleSince=DateTime.UtcNow;Idle.Change(30000,Timeout.Infinite);
                if((bool?)result["truncated"]==true)return "";
                return ((string)result["content"]??"").Trim();
            }catch(Exception ex){
                Stop();Status="已释放模型";token.ThrowIfCancellationRequested();
                Serilog.Log.Debug(ex,"切换到单次摘要模式");
                retryAfter=DateTime.UtcNow.AddMinutes(2);Status="运行器暂不可用 · 改用单次处理器模式";
                return null;
            }
        }
    }
}
