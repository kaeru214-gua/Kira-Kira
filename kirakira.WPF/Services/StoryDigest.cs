#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

namespace kirakira.WPF.Services
{
    internal static class StoryDigest
    {
        static readonly string Root=Path.Combine(AppContext.BaseDirectory,"lib","Story");
        internal static readonly SemaphoreSlim Gate=new SemaphoreSlim(1,1);
        static readonly string Cli=Path.Combine(Root,"llama-completion.exe");
        static string Model=>ModelDepot.Existing(2);
        internal static bool Ready=>File.Exists(Cli)&&File.Exists(Model);
        static readonly Regex Noise=new Regex(@"哈{2,}|呵{2,}|(哎呀){2,}|(.)\2{2,}|^(嗯|啊|就是|那个)+");
        static readonly Regex Detail=new Regex("突然|原来|没想到|居然|因为|所以|发现|结果|后来|最后|然后|拿到|抢|送给|以为|跑到|变成|但是|有一次|小时候|原來|結果|後來|發現|搶");
        static readonly Regex Empty=new Regex(@"^(主播|她|他|我|你|大家|正在|讲了|讲|说了|一个|故事|聊天|分享|的|自己|事情|有趣|经历|。|，|了|是|这个|那个)+$");
        internal static string Extract(KeyValuePair<int,string>[] lines,int second){
            var candidates=lines.Select(x=>new{time=x.Key,text=Noise.Replace(x.Value,"").Trim(' ','啊','呀','哎','，','。')})
                .Where(x=>x.text.Length>=4&&x.text.Distinct().Count()>=3&&!Empty.IsMatch(x.text))
                .OrderByDescending(x=>Math.Min(14,x.text.Length)+(Detail.IsMatch(x.text)?9:0)-Math.Abs(second-x.time)*.47).ToArray();
            if(!candidates.Any(x=>Math.Abs(second-x.time)<=15))return "";
            var chosen=new SortedDictionary<int,string>();
            var focus=candidates.First(x=>Math.Abs(second-x.time)<=15);
            chosen[focus.time]=focus.text;
            var context=candidates.FirstOrDefault(x=>x.time<focus.time&&x.text.Length>=8&&!focus.text.Contains(x.text)&&!x.text.Contains(focus.text));
            if(context!=null)chosen[context.time]=context.text;
            foreach(var x in candidates){
                if(chosen.Values.Any(y=>y.Contains(x.text)||x.text.Contains(y)))continue;
                if(Math.Abs(x.time-focus.time)>25||x.text.Length<6)continue;
                if(x.text.Length<9&&!Detail.IsMatch(x.text)&&!x.text.Any(c=>focus.text.Contains(c)))continue;
                chosen[x.time]=x.text;
                if(chosen.Count==3)break;
            }
            return string.Join(" … ",chosen.Values);
        }

        internal static string Fallback(KeyValuePair<int,string>[] lines,int second,string excerpt){
            var nearby=lines.Where(x=>Math.Abs(x.Key-second)<15).Select(x=>x.Value).ToArray();
            string text=string.Join("，",nearby);
            string context=string.Join("，",lines.Select(x=>x.Value));
            if(Regex.IsMatch(text,"再来一次|重来|再试|再來一次")&&Regex.IsMatch(context,"再唱|唱一遍|再唱一遍|唱歌")&&Regex.IsMatch(context,"断句|口齿不清|发音|咬字"))
                return "语音线索 · 提到唱歌时的"+(context.Contains("断句")?"断句":"发音")+"有困难，决定再试一次。";
            var obj=Regex.Match(text,@"(?:^|，|哈)([\u4e00-\u9fff]{2,5})你都[抢搶]");
            if(obj.Success&&Regex.IsMatch(text,"被抢|被搶")){
                var noun=Regex.Replace(obj.Groups[1].Value,@"^(.)\1","$1");
                return "语音线索 · 连"+noun+"都被抢了"+(text.Contains("哈哈哈")?"，现场传来笑声。":"。");
            }
            return "原话摘录 · "+excerpt;
        }

        internal static bool Supported(string answer,string transcript){
            if(answer.Contains("《")||answer.Length<10||answer.Length>65||Regex.IsMatch(answer,@"[?？*<>【】\[\]\r\n\x1b]|未知|剪辑师|星号|语音转写|无法判断|^用户|^我|^你|提及|同时提到|直播中有人|^主播讲了一个故事")||Empty.IsMatch(answer))return false;
            transcript=SongCut.Clean(transcript);
            answer=SongCut.Clean(answer);
            if(answer.Length<9)return false;
            var pairs=Enumerable.Range(0,answer.Length-1).Select(i=>answer.Substring(i,2)).Where(x=>char.IsLetterOrDigit(x[0])&&char.IsLetterOrDigit(x[1])).Distinct().ToArray();
            if(pairs.Count(transcript.Contains)<Math.Max(4,pairs.Length*.40))return false;
            if(Regex.Matches(answer,@"[a-z0-9]+|霸凌|诈骗|受伤|去世|生病|分手|结婚|道歉|承认|透露|爆料|贝拉|嘉然|乃琳|心宜|思诺").Cast<Match>().Any(m=>!transcript.Contains(m.Value)))return false;
            return true;
        }

        internal static bool CanSummarize(KeyValuePair<int,string>[] lines,int second)=>
            lines.Length>=3&&lines.Any(x=>Math.Abs(x.Key-second)<14)&&Extract(lines,second).Length>0;

        static string RunModel(string model,string file,CancellationToken token){
            var threads=LocalInference.Threads;
            var info=new ProcessStartInfo(Cli,$"-m \"{Path.GetFileName(model)}\" -ngl 0 -t {threads} -c 1024 -n 70 --temp 0 --no-warmup -tb {threads} --no-display-prompt -no-cnv --simple-io -f \"{file}\""){
                WorkingDirectory=Path.GetDirectoryName(model),UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8};
            token.ThrowIfCancellationRequested();
            using(var proc=Process.Start(info))
            using(token.Register(()=>{try{if(!proc.HasExited)proc.Kill();}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}})){
                var stdout=proc.StandardOutput.ReadToEndAsync();
                var stderr=proc.StandardError.BaseStream.CopyToAsync(Stream.Null);
                proc.WaitForExit();token.ThrowIfCancellationRequested();
                stderr.GetAwaiter().GetResult();
                return proc.ExitCode==0?stdout.GetAwaiter().GetResult().Replace("[end of text]","").Trim():"";
            }
        }

        internal static async Task<string?> Generate(KeyValuePair<int,string>[] lines,int second,CancellationToken token,Dictionary<int,string>? speakers=null){
            if(!Ready)return null;
            var focus=lines.Where(x=>Math.Abs(x.Key-second)<=18&&x.Value.Distinct().Count()>2).ToArray();
            var named=speakers??new Dictionary<int,string>();
            var nearby=named.Where(x=>Math.Abs(x.Key-second)<=12).GroupBy(x=>x.Value).OrderByDescending(x=>x.Count()).ToArray();
            if(nearby.Length==1&&nearby[0].Count()<2)return null;
            string subject=nearby.Length==1?nearby[0].Key:"";
            var transcript=string.Join("，",(focus.Length>=5?focus:lines).OrderBy(x=>Math.Abs(x.Key-second)).Take(20).OrderBy(x=>x.Key)
                .Select(x=>(named.TryGetValue(x.Key,out var who)?who+"：":"")+(x.Value.Length>32?x.Value.Substring(0,32):x.Value).Replace("<","＜").Replace(">","＞")).Distinct());
            var instruction=nearby.Length==0?"用第三人称，不写姓名。":"保留冒号前的发言人原名，区分不同发言人。";
            var prompt="<|im_start|>system\n用一句简短的中文概括转写中最具体的一件事，保留动作、对象和结果。不要虚构，不要列举，没有明确情节只写未知。"+instruction+"<|im_end|>\n<|im_start|>user\n"+transcript+"<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n"+subject;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            await Gate.WaitAsync(token).ConfigureAwait(false);
            timeout.CancelAfter(100000);
            string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".txt");
            try{
                var model=Model;
                var id=RecognitionCache.Version(model);
                var cacheKey=RecognitionCache.Key("qwen-v1|"+id+"|"+prompt);
                if(RecognitionCache.TryRead(cacheKey,out var saved))return saved;
                var answer=await LocalInference.Complete(model,id,prompt,timeout.Token).ConfigureAwait(false);
                if(answer==null){
                    File.WriteAllText(file,prompt,new System.Text.UTF8Encoding(false));
                    answer=await Task.Run(()=>RunModel(model,file,timeout.Token),timeout.Token).ConfigureAwait(false);
                }
                if(subject.Length==0&&nearby.Length==0&&answer.StartsWith("我")&&!answer.StartsWith("我们")&&transcript.Contains("我"))
                    answer="说话人"+answer.Substring(1);
                if(!Supported(answer,transcript))return null;
                if(nearby.Length>1){
                    if(!nearby.Any(g=>answer.StartsWith(g.Key)))return null;
                    if(Regex.IsMatch(answer,"回应|回答|对.+说|问了|反驳")&&nearby.Count(g=>answer.Contains(g.Key))<2)return null;
                }
                if(!answer.StartsWith(subject))answer=subject+answer;
                token.ThrowIfCancellationRequested();
                RecognitionCache.Save(cacheKey,answer);
                return answer;
            }catch(Exception)when(!token.IsCancellationRequested){return null;}
            finally{Gate.Release();try{File.Delete(file);}catch(IOException){}}
        }
    }
}
