using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    public sealed partial class SongCut
    {
        static string LanguageOf(string[] lyrics){
            string s=string.Join(" ",lyrics.Select(LyricText)).Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            // Prefer strong script evidence. A translation or a guest line should not force the whole track.
            var scripts=new Dictionary<string,string>{
                {"ja",@"[\u3040-\u30ff]"},{"ko",@"[\uac00-\ud7af]"},{"th",@"[\u0e00-\u0e7f]"},
                {"el",@"[\u0370-\u03ff]"},{"he",@"[\u0590-\u05ff]"},{"ta",@"[\u0b80-\u0bff]"},
                {"te",@"[\u0c00-\u0c7f]"},{"kn",@"[\u0c80-\u0cff]"},{"ml",@"[\u0d00-\u0d7f]"},
                {"gu",@"[\u0a80-\u0aff]"},{"pa",@"[\u0a00-\u0a7f]"},{"ka",@"[\u10a0-\u10ff]"},
                {"hy",@"[\u0530-\u058f]"},{"km",@"[\u1780-\u17ff]"},{"lo",@"[\u0e80-\u0eff]"},
                {"my",@"[\u1000-\u109f]"},{"si",@"[\u0d80-\u0dff]"}};
            int letters=s.Count(char.IsLetter);
            foreach(var script in scripts){
                int count=Regex.Matches(s,script.Value).Count;
                if(count>=2 && count*5>=letters)return script.Key;
            }
            if(Regex.IsMatch(s,@"[іїєґ]"))return "uk";
            if(Regex.IsMatch(s,@"[а-яё]") && Regex.IsMatch(s,@"\b(я|ты|не|что|это|мы|меня|тебя|как|мне|мой|моя|но|где|люблю|всё)\b"))return "ru";
            if(Regex.Matches(s,@"[\u4e00-\u9fff]").Count*2>letters&&!Regex.IsMatch(s,@"[\u3040-\u30ff]"))return "zh";
            var hints=new Dictionary<string,string>{
                {"de","ich|du|und|ist|das|nicht|mein|bin|die|der|wir|mit|für|dich|eine|auf"},
                {"nl","het|een|jij|ben|mijn|zijn|niet|van|voor|wij|naar|dit|met"},
                {"pl","jest|nie|dla|się|jesteś|moje|jak|już|tylko|mam|mnie"},
                {"tr","bir|ben|sen|bu|çok|için|değil|gibi|seni|ama|nasıl|benim"},
                {"vi","không|em|anh|tôi|và|một|trong|của|yêu|này|bạn"},
                {"id","saya|aku|kamu|dengan|tidak|dan|yang|ini|untuk|adalah|ingin"},
                {"sv","jag|du|är|inte|och|att|det|som|min|har|vi"},
                {"ar","من|على|أنا|هذا|مع|إلى|في|كان|لا|منذ|الذي"},
                {"fa","من|از|که|این|است|در|برای|یک|به"},
                {"hi","है|मैं|एक|और|मुझे|को|में|नहीं|का|हम"},
                {"es","hola|hay|está|es|un|una|muy|buenos|días|cómo|gracias|que|pero|como|cuando|eres|estoy|donde|quiero|para|porque|corazón|también|tengo|una|los|las|conmigo|siempre|por|sin|tú"},
                {"it","ciao|grazie|come|una|molto|oggi|buongiorno|sono|non|perché|perche|della|delle|quello|quella|degli|ancora|sempre|voglio|cuore|anche|senza|gli|nella|quando|che|per|tuo"},
                {"en","the|you|your|my|this|that|with|will|when|me|love|like|was|it|and|have|can|don|know|here|for|from"},
                {"fr","je|suis|vous|pour|pas|dans|une|avec|mon|est|ton|comme|cette"},
                {"pt","não|você|para|uma|que|meu|minha|sem|com|também|estou|seu|sua"}};
            var scores=hints.Select(h=>new{lang=h.Key,n=Regex.Matches(s,@"\b(?:"+h.Value+@")\b").Cast<Match>().Select(x=>x.Value).Distinct().Count()}).OrderByDescending(x=>x.n).ToArray();
            return scores[0].n>=3 && scores[0].n>scores[1].n?scores[0].lang:"auto";
        }
        static string[] Readings(string[] text,string lang,CancellationToken ct,bool roman=false){
            if(lang=="ja" && File.Exists(Python())){
                try{
                    using(var p=Process.Start(new ProcessStartInfo(Python(),roman?"-B reading.py --romaji":"-B reading.py"){
                        WorkingDirectory=Path.Combine(AppContext.BaseDirectory,"lib","perform"),
                        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true}))
                    using(var timer=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using(timer.Token.Register(()=>{try{p.Kill();}catch(InvalidOperationException){}})){
                        timer.CancelAfter(30000);
                        var read=p.StandardOutput.ReadToEndAsync();
                        var errors=p.StandardError.ReadToEndAsync();
                        var bytes=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(text));
                        p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
                        p.StandardInput.Close();p.WaitForExit();ct.ThrowIfCancellationRequested();
                        var keys=JsonConvert.DeserializeObject<string[]>(read.GetAwaiter().GetResult());
                        if(keys?.Length==text.Length)return keys;
                    }
                }catch(Exception) when(!ct.IsCancellationRequested){}
            }
            return text.Select(x=>Clean(Regex.Replace(x.Normalize(NormalizationForm.FormD),@"\p{Mn}",""))).ToArray();
        }
        static double Similar(string a,string b){
            if(a.Length<3 || b.Length<3 || a.Length>160 || b.Length>240)return 0;
            // Compare a complete lyric with a contiguous part of the ASR window.
            // Permit dropped syllables, but penalize both omissions and unrelated insertions.
            double best=0;
            int[] d=new int[a.Length+1];
            for(int pos=0;pos<b.Length;pos++){
                Array.Clear(d,0,d.Length);
                for(int n=1;n<=a.Length*1.35 && pos+n<=b.Length;n++){
                    int prev=0;
                    for(int j=1;j<=a.Length;j++){
                        int old=d[j];
                        d[j]=a[j-1]==b[pos+n-1]?prev+1:Math.Max(old,d[j-1]);
                        prev=old;
                    }
                    if(n>=a.Length*.68 && d[a.Length]>=Math.Min(4,a.Length))
                        best=Math.Max(best,2.0*d[a.Length]/(a.Length+n));
                }
            }
            return best;
        }
        static int? InferOrigin(string aligned,string[] candidate,int start){
            int Ms(Match m)=>(int.Parse(m.Groups[1].Value)*60+int.Parse(m.Groups[2].Value))*1000+
                int.Parse(m.Groups[3].Value.PadRight(3,'0'));
            var lyrics=candidate.Where(x=>Stamp.Matches(x).Count==1 && Clean(LyricText(x)).Length>=4)
                .GroupBy(x=>Clean(LyricText(x))).Where(x=>x.Count()==1)
                .ToDictionary(g=>g.Key,g=>Ms(Stamp.Match(g.First())));
            var shifts=new Dictionary<string,int>();
            foreach(var row in aligned.Split('\n')){
                string key=Clean(LyricText(row));
                if(lyrics.TryGetValue(key,out int at) && Stamp.IsMatch(row))
                    shifts[key]=Ms(Stamp.Match(row))-start*1000-at;
            }
            if(shifts.Count<3){
                // One vote per observed cue, even when a chorus is repeated.
                var times=candidate.SelectMany(row=>Stamp.Matches(row).Cast<Match>()
                    .Select(m=>(key:Clean(LyricText(row)),at:Ms(m))))
                    .Where(x=>x.key.Length>=4).GroupBy(x=>x.key)
                    .ToDictionary(g=>g.Key,g=>g.Select(x=>x.at).Distinct().Take(24).ToArray());
                var votes=new List<(string key,int[] shifts)>();
                foreach(var line in aligned.Split('\n')){
                    var key=Clean(LyricText(line));
                    if(!times.TryGetValue(key,out var ticks) || !Stamp.IsMatch(line))continue;
                    int at=Ms(Stamp.Match(line))-start*1000;
                    votes.Add((key,ticks.Select(t=>at-t).ToArray()));
                }
                if(votes.Count<5)return null;
                var ranked=votes.SelectMany(v=>v.shifts).Select(t=>(int)Math.Round(t/200d)*200).Distinct()
                    .Select(t=>(t,n:votes.Count(v=>v.shifts.Any(d=>Math.Abs(d-t)<=1400))))
                    .OrderByDescending(v=>v.n).ToArray();
                var best=ranked[0];
                if(best.n<Math.Max(5,votes.Count*.65) ||
                    ranked.Any(v=>Math.Abs(v.t-best.t)>3000 && v.n>=best.n-1))return null;
                var near=votes.Where(v=>v.shifts.Any(d=>Math.Abs(d-best.t)<=1400)).ToArray();
                if(near.Select(v=>v.key).Distinct().Count()<3)return null;
                return near.Select(v=>v.shifts.OrderBy(d=>Math.Abs(d-best.t)).First()).OrderBy(d=>d).ElementAt(near.Length/2);
            }
            int median=shifts.Values.OrderBy(x=>x).ElementAt(shifts.Count/2);
            return shifts.Values.Count(x=>Math.Abs(x-median)<=1400)>=Math.Max(3,shifts.Count*.75)?(int?)median:null;
        }
        int supportedLines;
        readonly List<int> assistedAt=new List<int>();
        string DualTrack(string voice,string mix,string lang,CancellationToken ct,out int strong,out int assisted){
            strong=assisted=0;assistedAt.Clear();
            var parts=new List<(int track,int a,int b,string text)>();
            int Cs(string t)=>(int)Math.Round(TimeSpan.Parse(t.Replace(',','.'),System.Globalization.CultureInfo.InvariantCulture).TotalMilliseconds/10);
            foreach(var s in new[]{(id:0,data:voice),(id:1,data:mix)})
                foreach(Match m in Regex.Matches(s.data.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d{3}) --> (\d\d:\d\d:\d\d,\d{3})\n([^\n]+)"))
                    parts.Add((s.id,Cs(m.Groups[1].Value),Cs(m.Groups[2].Value),m.Groups[3].Value));
            var keys=Readings(parts.Select(x=>x.text).Concat(draftRows.Select(x=>x.text)).ToArray(),lang,ct);
            var lines=new List<string>();
            string Tag(int t)=>$"[{(t+Start*100)/6000:00}:{(t+Start*100)/100%60:00}.{t%100:00}]";
            for(int i=0;i<draftRows.Count;i++){
                ct.ThrowIfCancellationRequested();
                var cue=draftRows[i];string key=keys[parts.Count+i];
                double Score(int track){
                    var chunk=new StringBuilder();
                    for(int j=0;j<parts.Count;j++){
                        var p=parts[j];
                        if(p.track!=track || p.b<=cue.begin-45 || p.a>=cue.end+45 || p.b<=p.a || p.b-p.a>1800)continue;
                        int n=keys[j].Length;
                        int lo=Math.Max(0,(cue.begin-120-p.a)*n/(p.b-p.a));
                        int hi=Math.Min(n,(cue.end+100-p.a)*n/(p.b-p.a)+1);
                        if(hi>lo)chunk.Append(keys[j],lo,hi-lo);
                    }
                    return Similar(key,chunk.ToString());
                }
                double a=Score(0),b=Score(1);
                if(Math.Max(a,b)>=(key.Length<6?1:.80))strong++;
                else if(key.Length>=7 && Math.Min(a,b)>=.62){assisted++;assistedAt.Add(cue.begin);}
                else continue;
                lines.Add(Tag(cue.begin)+cue.text);lines.Add(Tag(cue.end));
            }
            return string.Join("\n",lines);
        }
    }
}
