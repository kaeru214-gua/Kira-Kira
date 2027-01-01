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
        internal static bool HasWords(string line){
            int label=line.IndexOf("  ",StringComparison.Ordinal);
            if(label>=0&&label<20)line=line.Substring(label+2);
            string text=Noise.Replace(line,"").Trim(' ','啊','呀','哎','，','。');
            return text.Where(char.IsLetterOrDigit).Distinct().Take(3).Count()==3&&!Empty.IsMatch(text);
        }

        internal static string Extract(KeyValuePair<int,string>[] lines,int second){
            var candidates=lines.Select(x=>new{time=x.Key,text=Noise.Replace(x.Value,"").Trim(' ','啊','呀','哎','，','。')})
                .Where(x=>x.text.Length>=4&&x.text.Distinct().Count()>=3&&!Empty.IsMatch(x.text))
                .OrderByDescending(x=>Math.Min(14,x.text.Length)+(Detail.IsMatch(x.text)?9:0)-Math.Abs(second-x.time)*.47).ToArray();
            if(!candidates.Any(x=>Math.Abs(second-x.time)<=15))return "";
            var chosen=new SortedDictionary<int,string>();
            var focus=candidates.First(x=>Math.Abs(second-x.time)<=15);
            chosen[focus.time]=focus.text;
            var context=candidates.FirstOrDefault(x=>x.time<focus.time&&focus.time-x.time<=25&&x.text.Length>=8&&!focus.text.Contains(x.text)&&!x.text.Contains(focus.text));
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
            lines.Length>=3 && lines.Any(x=>Math.Abs(x.Key-second)<14&&HasWords(x.Value)) &&
            lines.Where(x=>Math.Abs(x.Key-second)<=18&&HasWords(x.Value)).Select(x=>x.Value.Trim())
                .Distinct().Take(2).Count()==2 && Extract(lines,second).Length>0;

        static string RunModel(string model,string file,CancellationToken token){
            var threads=LocalInference.Threads;
            var info=new ProcessStartInfo(Cli,$"-m \"{Path.GetFileName(model)}\" -ngl 0 --device none -t {threads} -c 1024 -n 70 --temp 0 --no-warmup -tb {threads} --no-display-prompt -no-cnv --simple-io -f \"{file}\""){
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
            if(!Ready||!CanSummarize(lines,second))return null;
            var focus=lines.Where(x=>Math.Abs(x.Key-second)<=18&&HasWords(x.Value)).ToArray();
            var named=speakers??new Dictionary<int,string>();
            var nearby=named.Where(x=>Math.Abs(x.Key-second)<=12&&focus.Any(line=>line.Key==x.Key)).GroupBy(x=>x.Value).OrderByDescending(x=>x.Count()).ToArray();
            if(nearby.Length==1&&nearby[0].Count()<2)return null;
            string subject=nearby.Length==1?nearby[0].Key:"";
            var transcript=string.Join("\n",focus.OrderBy(x=>Math.Abs(x.Key-second)).Take(14).OrderBy(x=>x.Key)
                .Select(x=>(named.TryGetValue(x.Key,out var who)?who+"：":"")+(x.Value.Length>40?x.Value.Substring(0,40):x.Value)).Distinct())
                .Replace("<","＜").Replace(">","＞");
            var instruction=nearby.Length==0?"省略主语，不写人名。":"用发言人原名作主语，只写主要事件，不抄对话。";
            var task=nearby.Length>1
                ?"概括对话中最具体的一件事。用原名和原句中的动词、名词，写清谁遇到什么问题，另一人如何回应。示例：小明忘记带雨伞，小丽建议一起去借雨伞。不要解释，不要照抄示例。不超过35字。"
                :"把以下口语转写压缩成一句中文短句，约15到30字。保留原文中的具体动作、对象和结果。只输出这一句，不写冒号、引号或解释。不推测，没有具体事件就写未知。"+instruction;
            var prompt="<|im_start|>system\n"+task+"<|im_end|>\n<|im_start|>user\n"+transcript+"<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n"+subject;
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            await Gate.WaitAsync(token).ConfigureAwait(false);
            timeout.CancelAfter(100000);
            string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".txt");
            try{
                var model=Model;
                var id=RecognitionCache.Version(model);
                var cacheKey=RecognitionCache.Key("qwen-v3|"+id+"|"+prompt);
                if(RecognitionCache.TryRead(cacheKey,out var saved))return saved;
                using var priority=VideoCompressService.Recognition(token);
                var answer=await LocalInference.Complete(model,id,prompt,timeout.Token).ConfigureAwait(false);
                if(answer==null){
                    File.WriteAllText(file,prompt,new System.Text.UTF8Encoding(false));
                    answer=await Task.Run(()=>RunModel(model,file,timeout.Token),timeout.Token).ConfigureAwait(false);
                }
                answer=answer.Trim();
                if(nearby.Length==0&&transcript.Contains("我"))
                    answer=Regex.Replace(answer,@"(^|[，。])我(?!们|的)","$1说话人");
                if(!string.IsNullOrEmpty(subject)&&!answer.StartsWith(subject))answer=subject+answer;
                if(answer.Length>42||Regex.IsMatch(answer,@"[：:]|(^|[，。])[我你]")||!Supported(answer,transcript))return null;
                if(nearby.Length>1){
                    if(new[]{"小明","小丽","雨伞"}.Any(word=>answer.Contains(word)&&!transcript.Contains(word)))return null;
                    if(!nearby.Any(g=>answer.StartsWith(g.Key)))return null;
                    // For attributed clauses require some evidence from that speaker's own lines.
                    foreach(var clause in Regex.Split(answer,"[，。；,]")){
                        var speaker=nearby.OrderByDescending(g=>g.Key.Length).FirstOrDefault(g=>clause.StartsWith(g.Key));
                        if(speaker==null)continue;
                        string action=SongCut.Clean(clause.Substring(speaker.Key.Length));
                        string own=SongCut.Clean(string.Join(" ",focus.Where(x=>named.TryGetValue(x.Key,out var name)&&name==speaker.Key).Select(x=>x.Value)));
                        if(action.Length<2||!Enumerable.Range(0,action.Length-1).Any(i=>own.Contains(action.Substring(i,2))))return null;
                    }
                    if(Regex.IsMatch(answer,"回应|回答|对.+说|问了|反驳")&&nearby.Count(g=>answer.Contains(g.Key))<2)return null;
                }
                token.ThrowIfCancellationRequested();
                RecognitionCache.Save(cacheKey,answer);
                return answer;
            }catch(Exception)when(!token.IsCancellationRequested){return null;}
            finally{Gate.Release();if(VideoCompressService.IsRunning)LocalInference.YieldIdleGpu();try{File.Delete(file);}catch(IOException){}}
        }
    }
}
