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
            if(new[]{"开局","队友","开团","复活","打野","过关","通关","游戏","排位","对局","副本","抽卡"}.Any(s.Contains))return "游戏";
            if(new[]{"聊天","今天","刚才","昨天","大家好","最近","我觉得","我们聊"}.Any(s.Contains))return "聊天";
            if(new[]{"泪目","感动","哭了","加油","抱抱"}.Any(s.Contains))return "温情";
            return "其他";
        }
        // A converted or edited subtitle wins over the rough transcript at the same time.
        List<(double time,double end,string line)> Transcript(bool withSpeaker=true){
            var rows=new List<(double time,double end,string line)>();
            var occupied=new int[(int)Math.Min(86400,Math.Ceiling(source.Duration))+1];
            foreach(ClipLayer l in LayerList.Items){
                if(l.Book==null)continue;
                foreach(var c in l.Book.Lines){
                    double a=l.Start+c.Start,b=Math.Min(l.End>0?l.End:source.Duration,l.Start+c.End);
                    if(b<=a||a>=source.Duration)continue;
                    rows.Add((a,b,(withSpeaker&&c.Speaker.Length>0?c.Speaker+"  ":"")+c.Text));
                    occupied[Math.Min((int)a,occupied.Length-1)]++;
                    occupied[Math.Min((int)Math.Ceiling(b),occupied.Length-1)]--;
                }
            }
            for(int i=1;i<occupied.Length;i++)occupied[i]+=occupied[i-1];
            foreach(var pair in speech)
                if(pair.Key>=0&&pair.Key<source.Duration&&(pair.Key>=occupied.Length||occupied[pair.Key]==0))rows.Add((pair.Key,Math.Min(source.Duration,pair.Key+3),pair.Value));
            return rows.OrderBy(r=>r.time).ToList();
        }
        static (double start,string? lead) HighlightStart(int second,int reactions,bool manual,
            List<(double time,double end,string line)>? transcript){
            if(!manual && reactions>=2 && transcript!=null){
                // Ignore trailing laughter so it cannot displace the line that triggered it.
                var lead=transcript.LastOrDefault(x=>x.time>=second-17 && x.time<=second-2 &&
                    x.end>=second-10 && StoryDigest.HasWords(x.line));
                if(lead.line!=null)return (Math.Max(0,lead.time-2),lead.line);
            }
            return (Math.Max(0,second-15),null);
        }
        double MomentStart(Moment m)=>HighlightStart(m.Second,m.Reactions,m.Manual,
            m.Manual||m.Reactions<2?null:Transcript()).start;
        IEnumerable<Suggestion> Highlights(){
            var pool=new List<Suggestion>();
            var transcript=Transcript();
            foreach(var m in moments){
                var sample=string.Join(" ",m.Samples.Take(3));
                var excerpt=ContextFor(m.Second).OrderBy(k=>Math.Abs(k.Key-m.Second)).FirstOrDefault().Value;
                var label=m.Manual?"手动标记":m.Topic+(m.Count>0?" · "+m.Count+" 条弹幕":"");
                var reason=label+"  "+(m.ModelText??excerpt??sample);
                var (start,lead)=HighlightStart(m.Second,m.Reactions,m.Manual,transcript);
                if(lead!=null)reason+=" · 前文 "+lead;
                pool.Add(new Suggestion{From=start,Until=Math.Min(source.Duration,m.Second+20),
                    Rank=m.Manual?100:m.Score+m.Reactions*2+(excerpt!=null?3:0)+(lead!=null?4:0),
                    Kind=m.Topic=="笑场"?"搞笑":Category(reason+sample),Reason=reason});
            }
            foreach(var c in scTrack)
                pool.Add(new Suggestion{From=Math.Max(0,c.Time-10),Until=Math.Min(source.Duration,c.Time+20),
                    Kind="互动",Rank=12+Math.Log(1+c.Price),Reason=c.Display});
            foreach(var r in transcript){
                var kind=Category(r.line);
                if(kind=="其他"||kind=="聊天"||kind=="游戏")continue;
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
        internal static (double start,double end)[] WithoutFillers(double from,double until,IEnumerable<(double a,double b)> selected){
            var parts=new List<(double,double)>();double at=from;
            foreach(var gap in selected.Where(g=>g.a>=from&&g.b<=until&&g.b-g.a>=.18&&g.b-g.a<=3).OrderBy(g=>g.a)){
                // A cut must not silently discard the short word before/after it.
                if(gap.a<at||gap.a>at&&gap.a-at<.5||gap.b<until&&until-gap.b<.5)continue;
                if(gap.a>at)parts.Add((at,gap.a));
                at=gap.b;
            }
            if(until-at>=.5)parts.Add((at,until));
            return parts.ToArray();
        }
        void CutFillers(object sender,RoutedEventArgs e){
            if(!ValidRange()||exporting||!CommitOpenCue())return;
            if(Segments.HasItems){FindStatus.Text="请先保存现有片段，在空列表中生成剪除后的片段。";return;}
            var picks=Picks.Items.Cast<Suggestion>().Where(x=>x.Kind=="口头禅候选"&&x.From>=left&&x.Until<=right).ToArray();
            if(picks.Length==0){FindStatus.Text="请先查找口头禅候选，并选中包含候选的范围。";return;}
            var choices=picks.Select(p=>new CheckBox{Content=p.Title+"   "+p.Reason,Margin=new Thickness(4)}).ToArray();
            var box=new StackPanel();box.Children.Add(new TextBlock{Text="只剪除勾选的候选。两侧不足半秒的部分会保留。",TextWrapping=TextWrapping.Wrap});
            foreach(var c in choices)box.Children.Add(c);
            if(!EditorDialog("确认剪除口头禅",new ScrollViewer{Content=box,MaxHeight=320,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},"生成保留片段"))return;
            var selected=picks.Where((p,i)=>choices[i].IsChecked==true).Select(p=>(p.From,p.Until));
            var keep=WithoutFillers(left,right,selected);
            double removed=right-left-keep.Sum(k=>k.end-k.start);
            if(keep.Length==0||removed<.1){FindStatus.Text="没有选中可安全剪除的候选，原片未改动。";return;}
            AppendRanges(keep.Select(k=>new Segment{Start=k.start,End=k.end}).ToList());
            FindStatus.Text=$"已生成 {keep.Length} 个片段，剪除 {removed:0.##} 秒。可列表连播试听，Ctrl+Z 撤销。";
        }
        void FindFillers(object sender,RoutedEventArgs e){
            if(!CommitOpenCue())return;
            var filler=new System.Text.RegularExpressions.Regex(@"^[\s，。！？、…,.!?]*(?:嗯+|呃+|啊+|额+|那个|就是|然后){1,3}[\s，。！？、…,.!?]*$");
            ShowFindings(Transcript(false).Where(r=>r.end-r.time<=3&&r.line.Length<28&&filler.IsMatch(r.line))
                .Select(r=>new Suggestion{From=r.time,Until=r.end,Kind="口头禅候选",Reason=r.line}),
                "没有找到独立的短口头禅。请先识别对白。","先试听，再决定是否删去");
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
        void BrowseSections(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||source.Duration<=0)return;
            var transcript=Transcript();
            var entries=new List<Suggestion>();
            var span=Math.Max(60,60*Math.Ceiling(source.Duration/(60*80)));
            var groups=transcript.GroupBy(t=>(int)(t.time/span)).ToDictionary(g=>g.Key,g=>g.ToList());
            for(int i=0;i*span<source.Duration;i++){
                double start=i*span,until=Math.Min(source.Duration,start+span);
                var marker=moments.Where(m=>m.Second>=start&&m.Second<until).OrderByDescending(m=>m.Manual).ThenByDescending(m=>m.Score).FirstOrDefault();
                groups.TryGetValue(i,out var lines);
                if(marker==null&&lines==null)continue;
                var title=marker?.ModelText;
                if(string.IsNullOrWhiteSpace(title))title=lines?.OrderByDescending(x=>Category(x.line)!="其他").ThenByDescending(x=>x.line.Length).FirstOrDefault().line;
                var topic=lines?.GroupBy(x=>Category(x.line)).Where(g=>g.Key!="其他").OrderByDescending(g=>g.Count()).Select(g=>g.Key).FirstOrDefault();
                entries.Add(new Suggestion{From=start,Until=until,Kind=topic??marker?.Topic??"聊天",Reason=title??marker?.Summary??""});
            }
            ShowFindings(entries,"请先分析精华标签或识别字幕。","内容目录 · 仅列有分析结果的时段");
        }
        static List<Segment> KeepAudible(double from,double to,IEnumerable<Suggestion> gaps){
            var keep=new List<Segment>();
            double at=from;
            foreach(var gap in gaps.OrderBy(g=>g.From)){
                double a=Math.Max(from,gap.From)+.15,b=Math.Min(to,gap.Until)-.15;
                if(b-a<1.7||b<=at)continue;
                if(a-at>=.5)keep.Add(new Segment{Start=at,End=a});
                at=b;
            }
            if(to-at>=.5)keep.Add(new Segment{Start=at,End=to});
            return keep;
        }
        void TrimQuiet(object sender,RoutedEventArgs e){
            if(!ValidRange()||exporting||!CommitOpenCue())return;
            if(Segments.HasItems){FindStatus.Text="为保护已有片段，去静音只在片段列表为空时可用。";return;}
            var gaps=Picks.Items.Cast<Suggestion>().Where(v=>v.Kind=="低音量").ToArray();
            if(gaps.Length==0){FindStatus.Text="请先点「检测静音」，试听结果后再处理。";return;}
            var keep=KeepAudible(left,right,gaps);
            double removed=right-left-keep.Sum(s=>s.End-s.Start);
            if(keep.Count==0||removed<.5){FindStatus.Text="当前选段没有可安全去掉的静音。";return;}
            var text=new TextBlock{Text=$"只处理列表中当前选段内的低音量区间。将去掉约 {removed:0.0} 秒，保留 {keep.Count} 段。低声说话也可能被剪掉，导出前请试听。",TextWrapping=TextWrapping.Wrap};
            if(!EditorDialog("选段去静音",text,"加入片段"))return;
            AppendRanges(keep);
            FindStatus.Text="已生成保留片段，原片未改。按 Ctrl+Z 可撤销。";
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
