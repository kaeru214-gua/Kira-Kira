#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        sealed class Suggestion
        {
            internal double From,Until,Rank;
            internal string Kind="",Reason="";
            public string Title=>Stamp(From)+" – "+Stamp(Until)+"   "+Kind;
            public string Detail=>Reason;
        }
        CancellationTokenSource? quietJob;
        void ClearFindings(){
            quietJob?.Cancel();
            assistJob?.Cancel();
            AssistHint.Text="";
            Picks.ItemsSource=null;FindText.Clear();FindType.SelectedIndex=0;
            FindStatus.Text="可先识别选段，或点「精华标签」分析全片。";
        }
        static string Category(string s){
            if(new[]{"笑死","哈哈","搞笑","绷不住","整活","🤣","😂"}.Any(s.Contains))return "搞笑";
            if(new[]{"跳舞","演唱","唱歌","好听","舞蹈","新歌","歌声"}.Any(s.Contains))return "歌舞";
            if(new[]{"谢谢","感谢","提问","回答","弹幕","互动","SC"}.Any(s.Contains))return "互动";
            if(new[]{"泪目","感动","哭了","加油","抱抱"}.Any(s.Contains))return "温情";
            return "其他";
        }
        // A converted or edited subtitle wins over the rough transcript at the same time.
        List<(double time,double end,string line)> Transcript(){
            var rows=new List<(double time,double end,string line)>();
            var occupied=new int[(int)Math.Min(86400,Math.Ceiling(source.Duration))+1];
            foreach(ClipLayer l in LayerList.Items){
                if(l.Book==null)continue;
                foreach(var c in l.Book.Lines){
                    double a=l.Start+c.Start,b=Math.Min(l.End>0?l.End:source.Duration,l.Start+c.End);
                    if(b<=a||a>=source.Duration)continue;
                    rows.Add((a,b,(c.Speaker.Length>0?c.Speaker+"  ":"")+c.Text));
                    occupied[Math.Min((int)a,occupied.Length-1)]++;
                    occupied[Math.Min((int)Math.Ceiling(b),occupied.Length-1)]--;
                }
            }
            for(int i=1;i<occupied.Length;i++)occupied[i]+=occupied[i-1];
            foreach(var pair in speech)
                if(pair.Key>=0&&pair.Key<source.Duration&&(pair.Key>=occupied.Length||occupied[pair.Key]==0))rows.Add((pair.Key,Math.Min(source.Duration,pair.Key+3),pair.Value));
            return rows.OrderBy(r=>r.time).ToList();
        }
        IEnumerable<Suggestion> Highlights(){
            var pool=new List<Suggestion>();
            foreach(var m in moments){
                var sample=string.Join(" ",m.Samples.Take(3));
                var excerpt=ContextFor(m.Second).OrderBy(k=>Math.Abs(k.Key-m.Second)).FirstOrDefault().Value;
                var label=m.Manual?"手动标记":m.Topic+(m.Count>0?" · "+m.Count+" 条弹幕":"");
                var reason=label+"  "+(m.ModelText??excerpt??sample);
                pool.Add(new Suggestion{From=Math.Max(0,m.Second-15),Until=Math.Min(source.Duration,m.Second+20),
                    Rank=m.Manual?100:m.Score+m.Reactions*2+(excerpt!=null?3:0),Kind=Category(reason+sample),Reason=reason});
            }
            foreach(var c in scTrack)
                pool.Add(new Suggestion{From=Math.Max(0,c.Time-10),Until=Math.Min(source.Duration,c.Time+20),
                    Kind="互动",Rank=12+Math.Log(1+c.Price),Reason=c.Display});
            foreach(var r in Transcript()){
                var kind=Category(r.line);
                if(kind=="其他")continue;
                pool.Add(new Suggestion{From=Math.Max(0,r.time-6),Until=Math.Min(source.Duration,r.end+10),
                    Rank=2,Kind=kind,Reason="对白  "+r.line});
            }
            var result=new List<Suggestion>();
            string filter=(FindType.SelectedItem as ComboBoxItem)?.Content as string??"全部";
            foreach(var item in pool.OrderByDescending(i=>i.Rank).ThenBy(i=>i.From)){
                if(item.Until-item.From<.5||filter!="全部"&&filter!=item.Kind)continue;
                if(result.Any(r=>Overlap(r.From,r.Until,item.From,item.Until)>=.65))continue;
                result.Add(item);
                if(result.Count==80)break;
            }
            return result;
        }
        static double Overlap(double a,double b,double c,double d)=>
            Math.Max(0,Math.Min(b,d)-Math.Max(a,c))/Math.Max(.001,Math.Min(b-a,d-c));

        static HashSet<string> Pairs(string line){
            var s=new string(line.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).Take(2048).ToArray());
            var result=new HashSet<string>();
            for(int i=1;i<s.Length;i++)result.Add(s.Substring(i-1,2));
            return result;
        }
        IEnumerable<Suggestion> Repeats(List<Segment> parts){
            var lines=Transcript();
            var sets=parts.Select(p=>Pairs(string.Concat(lines.Where(r=>r.time<p.End&&r.end>p.Start).Select(r=>r.line).Take(100)))).ToArray();
            for(int i=1;i<parts.Count;i++){
                var p=parts[i];
                for(int j=0;j<i;j++){
                    var q=parts[j];
                    double shared=Overlap(p.Start,p.End,q.Start,q.End);
                    bool timed=shared>=.6;
                    if(!timed){
                        int small=Math.Min(sets[i].Count,sets[j].Count),large=Math.Max(sets[i].Count,sets[j].Count);
                        if(small<8||small<.7*large)continue;
                        int same=sets[i].Count(sets[j].Contains);
                        shared=(double)same/(small+large-same);
                        if(shared<.7)continue;
                    }
                    yield return new Suggestion{Kind="第 "+(i+1)+" 段",From=p.Start,Until=p.End,
                        Reason="与第 "+(j+1)+" 段"+(timed?"时间重叠 ":"对白相似 ")+shared.ToString("P0")};
                }
            }
        }
        void ShowFindings(IEnumerable<Suggestion> items,string empty,string label){
            var result=items.Take(81).ToList();
            Picks.ItemsSource=result.Take(80).ToArray();
            FindStatus.Text=result.Count==0?empty:label+" · "+(result.Count>80?"仅列前 80 条":result.Count+" 条")+"，点选定位。";
        }
        void Recommend(object sender,RoutedEventArgs e){
            if(!CommitOpenCue())return;
            ShowFindings(Highlights(),"此分类暂无推荐。可先点「精华标签」或加标记。","按标记、弹幕反应和对白推荐");
        }
        void FindRepeated(object sender,RoutedEventArgs e){
            if(!CommitOpenCue())return;
            var parts=Segments.Items.Cast<Segment>().ToList();
            ShowFindings(Repeats(parts),parts.Count<2?"请先加入至少两段。":"未发现明显重叠或相似对白。","检查时间和已有对白");
        }
        void SpeechKey(object sender,System.Windows.Input.KeyEventArgs e){
            if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;FindSpeech(sender,e);}
        }
        void FindSpeech(object sender,RoutedEventArgs e){
            if(!CommitOpenCue())return;
            var q=FindText.Text.Trim();
            var lines=Transcript();
            if(q.Length==0){FindStatus.Text="请输入想找的台词。";return;}
            var plain=SongCut.Clean(q);
            ShowFindings(lines.Where(r=>r.line.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0||
                plain.Length>0&&SongCut.Clean(r.line).Contains(plain))
                .Select(r=>new Suggestion{From=r.time,Until=Math.Min(source.Duration,Math.Max(r.end,r.time+.5)),Kind=Category(r.line),Reason=r.line}),
                lines.Count==0?"请先识别选段或分析精华标签，再搜台词。":"已识别内容中没找到这句话。","已识别的对白");
        }
        void ChoosePick(object sender,SelectionChangedEventArgs e){
            if(Picks.SelectedItem is not Suggestion pick)return;
            previewPlayer?.SetPause(true);Seek(pick.From);CenterOn(cursor);Layers.ShowTime(cursor);
        }
        void TakePick(object sender,RoutedEventArgs e){
            if(Picks.SelectedItem is not Suggestion pick||pick.Until-pick.From<.5){FindStatus.Text="请选一条至少半秒的结果。";return;}
            Segments.SelectedIndex=-1;
            left=pick.From;right=pick.Until;Bounds();RangeMessage();Seek(left);CenterOn(left);
            if(sender is Button {Tag:"add"})AddClip(sender,e);
            else FindStatus.Text="已选中范围，可预览和微调。";
        }
        static IEnumerable<Suggestion> QuietRanges(int[] peaks,double duration){
            int i=0;
            while(i<peaks.Length){
                if(peaks[i]>328){i++;continue;}
                int j=i++;
                while(i<peaks.Length&&peaks[i]<=328)i++;
                double a=duration*j/peaks.Length,b=duration*i/peaks.Length;
                if(b-a>=2)yield return new Suggestion{From=a,Until=b,Kind="低音量",Reason=$"连续 {b-a:0.0} 秒接近静音，请试听确认"};
            }
        }
        async void FindQuiet(object sender,RoutedEventArgs e){
            if(quietJob!=null){quietJob.Cancel();return;}
            if(editSession==null||source.Duration<2){FindStatus.Text="请打开至少两秒的视频。";return;}
            var input=source;var server=_playbackServer;int id=revision;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            quietJob=job;ScanQuiet.Content="停止检测";FindStatus.Text="正在检查原片音量…";
            try{
                var result=await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{
                        double span=Math.Min(input.Duration,clip.Duration);
                        var levels=ClipWave.Peaks(clip.Path,0,span,(int)Math.Ceiling(span*5),job.Token);
                        return QuietRanges(levels,span).Take(81).ToArray();
                    }finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },job.Token);
                if(id==revision&&!job.IsCancellationRequested)ShowFindings(result,"没有发现持续两秒的低音量区间。","原片低音量");
            }catch(Exception ex){if(id==revision)FindStatus.Text=job.IsCancellationRequested?"检测已停止。":"未能分析音量，"+ex.Message;}
            finally{quietJob=null;ScanQuiet.Content="检测静音";}
        }
    }
}
