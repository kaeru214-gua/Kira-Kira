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
                    a=Math.Max(a,0);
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
        List<Suggestion> Chapters(){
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
            return entries;
        }
        void BrowseSections(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||source.Duration<=0)return;
            ShowFindings(Chapters(),"请先分析精华标签或识别字幕。","内容目录 · 仅列有分析结果的时段");
        }
        void CopySections(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||source.Duration<=0)return;
            var entries=Chapters();
            if(entries.Count==0){FindStatus.Text="请先添加标记、分析精华标签或识别字幕。";return;}
            var title=string.Join(Environment.NewLine,entries.Select(x=>Stamp(x.From)+"  "+x.Kind+"  "+
                x.Reason.Replace('\n',' ').Replace('\r',' ').Trim()));
            try{Clipboard.SetText(title);FindStatus.Text=$"已复制 {entries.Count} 个章节，按原视频时间排列。";}
            catch(System.Runtime.InteropServices.ExternalException){FindStatus.Text="剪贴板忙，请稍后重试。";}
        }
        CancellationTokenSource? scanningQr;
        async void CheckFrames(){
            if(scanningQr!=null){scanningQr.Cancel();return;}
            if(editSession==null||source.Dvr||exporting||!ValidRange()||!CommitOpenCue())return;
            var session=editSession;var id=revision;double a=left,b=right;string video=source.Path;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            scanningQr=job;
            var board=new TaskBoard("识别","二维码检查",Guid.NewGuid().ToString());
            board.OnStop(job.Cancel);
            try{
                ClipHint.Text="正在抽查选段，每秒两帧。可在工程菜单取消。";
                var masks=await Task.Run(()=>PrivacyScan.Locate(video,a,b,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();
                if(session!=editSession||id!=revision||a!=left||b!=right||projectBusy||exporting){
                    board.End("选段已变更，请重新检查");if(session==editSession)ClipHint.Text="选段已变更，请重新检查。";return;
                }
                board.End("完成 · "+masks.Length+" 处疑似二维码");
                if(masks.Length==0){ClipHint.Text="抽查未发现二维码，短暂或模糊的画面可能漏检。";return;}
                previewPlayer?.SetPause(true);Seek(Math.Min(b,masks[0].Start+.55));
                var panel=new StackPanel();
                panel.Children.Add(new TextBlock{Text="已定位到首处附近。仅检测位置，不读取内容。选择需要遮挡的位置，添加后可逐层调整或撤销。抽查可能遗漏，请逐段复核。",TextWrapping=TextWrapping.Wrap});
                var boxes=masks.Select(m=>new CheckBox{Margin=new Thickness(0,6,0,0),IsChecked=true,
                    Content=$"{Stamp(m.Start)} – {Stamp(m.End)}   左 {m.X:P0}   上 {m.Y:P0}"}).ToArray();
                foreach(var item in boxes)panel.Children.Add(item);
                if(!EditorDialog("疑似二维码",panel,"添加马赛克")||session!=editSession||id!=revision||a!=left||b!=right||projectBusy||exporting)return;
                var chosen=masks.Where((m,i)=>boxes[i].IsChecked==true).ToArray();
                if(chosen.Length==0)return;
                if(chosen.Length+LayerList.Items.Count>200){ClipHint.Text="图层数量将超过 200，请分段检查。";return;}
                Checkpoint();
                foreach(var m in chosen){Layers.Add(m);LayerList.Items.Add(m);}
                LayerList.SelectedItem=chosen[0];Seek(Math.Min(b,chosen[0].Start+.55));Checkpoint();
                ClipHint.Text=$"已添加 {chosen.Length} 层马赛克，请核对范围和时长。";
            }catch(Exception ex){
                var reason=job.IsCancellationRequested?"已取消二维码检查":ex is InvalidOperationException||ex is System.IO.InvalidDataException?
                    ex.Message:"二维码检查未完成，请检查本地运行环境和视频。";
                board.End(reason);
                if(session==editSession)ClipHint.Text=reason;
            }finally{scanningQr=null;}
        }
        void PrivacyCheck(){
            if(!CommitOpenCue()||source.Duration<=0)return;
            var hits=Transcript(false).Select(row=>(row.time,row.end,kind:TimelineInput.Privacy(row.line)))
                .Where(row=>row.kind!="").ToArray();
            if(hits.Length==0){ClipHint.Text="已有字幕和对白中未发现明显号码或邮箱。请另行检查画面和弹幕。";return;}
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text=$"发现 {hits.Length} 处疑似信息，选择后定位到原片核对。仅检查已有字幕和对白，不扫描画面或弹幕。遮挡原画请添加马赛克，新增字幕请直接修改文字。",TextWrapping=TextWrapping.Wrap});
            var list=new ListBox{ItemsSource=hits.Select(x=>Stamp(x.time)+"    "+x.kind).ToArray(),SelectedIndex=0,MaxHeight=260};
            list.SetResourceReference(BackgroundProperty,"MacCardBrush");list.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            panel.Children.Add(list);var session=editSession;
            if(EditorDialog("字幕隐私检查",panel,"定位核对")&&list.SelectedIndex>=0&&session==editSession){
                previewPlayer?.SetPause(true);Seek(hits[list.SelectedIndex].time);
            }
        }
        void CutByLines(object sender,RoutedEventArgs e)=>SelectLines();
        void SelectLines(){
            if(exporting||projectBusy||!CommitOpenCue()||editSession==null)return;
            if(songEdit!=null){ClipHint.Text="请在普通时间轴内使用对白剪辑。";return;}
            var rows=Transcript();
            if(rows.Count==0){ClipHint.Text="先生成或导入对白字幕。";return;}
            var session=editSession;var id=revision;
            var panel=new DockPanel{Margin=new Thickness(15)};
            var w=Sheet("按台词剪辑 · Ctrl 多选，Shift 连选",panel);
            var buttons=new WrapPanel();DockPanel.SetDock(buttons,Dock.Bottom);panel.Children.Add(buttons);
            var search=new TextBox{ToolTip="输入关键词，按回车跳到下一句",MinHeight=28,Margin=new Thickness(0,4,0,6)};
            DockPanel.SetDock(search,Dock.Top);panel.Children.Add(search);
            var list=new ListBox{SelectionMode=SelectionMode.Extended,ItemsSource=rows.Select(r=>FineTime(r.time)+"    "+r.line).ToArray()};
            list.SetResourceReference(BackgroundProperty,"MacControlBrush");list.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            panel.Children.Add(list);
            var info=new TextBlock{VerticalAlignment=VerticalAlignment.Center};
            int index=-1;
            search.KeyDown+=(_,e)=>{
                if(e.Key!=System.Windows.Input.Key.Enter)return;
                e.Handled=true;
                for(int n=1;n<=rows.Count;n++){
                    int i=(index+n)%rows.Count;
                    if(rows[i].line.IndexOf(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)<0)continue;
                    index=i;list.ScrollIntoView(list.Items[i]);
                    if(!list.SelectedItems.Contains(list.Items[i]))list.SelectedItems.Add(list.Items[i]);
                    return;
                }
                info.Text="没有找到这句";
            };
            var result=new List<Segment>();
            list.SelectionChanged+=(_,__)=>{
                var set=new HashSet<object>(list.SelectedItems.Cast<object>());
                var pairs=rows.Where((r,i)=>set.Contains(list.Items[i])).SelectMany(r=>new[]{r.time,r.end}).ToArray();
                double[] merged=HighlightSelection.MergeSpeech(pairs,source.Duration,.35);
                result.Clear();
                var existing=Segments.Items.Cast<Segment>().ToArray();
                for(int i=0;i<merged.Length;i+=2){
                    if(existing.Any(x=>x.Start<merged[i+1]&&x.End>merged[i]))continue;
                    result.Add(new Segment{Start=merged[i],End=merged[i+1]});
                }
                info.Text=$"已选 {set.Count} 句，跳过重叠后 {result.Count} 段 · {Stamp(result.Sum(x=>x.End-x.Start))}";
            };
            SheetButton(buttons,"加入片段",()=>{if(result.Count>0&&result.Count+Segments.Items.Count<=500)w.DialogResult=true;else info.Text="请选择新台词，列表最多 500 段。";});
            SheetButton(buttons,"清空选择",()=>list.UnselectAll());buttons.Children.Add(info);
            if(w.ShowDialog()!=true||id!=revision||session!=editSession||exporting)return;
            AppendRanges(result);ClipHint.Text="每句前后保留 0.35 秒，连续对白已合并。可连播检查或 Ctrl+Z 撤销。";
        }
        void SelectSpeakerCuts(){
            if(exporting||projectBusy||!CommitOpenCue()||editSession==null)return;
            var session=editSession;var id=revision;
            var voices=new Dictionary<string,List<double>>();
            foreach(ClipLayer layer in LayerList.Items){
                if(layer.Book==null)continue;
                foreach(var cue in layer.Book.Lines){
                    var name=cue.Speaker?.Trim();
                    if(string.IsNullOrEmpty(name))continue;
                    if(!voices.TryGetValue(name!,out var pair))voices.Add(name!,pair=new List<double>());
                    pair.Add(layer.Start+cue.Start);
                    pair.Add(Math.Min(layer.End>0?layer.End:source.Duration,layer.Start+cue.End));
                }
            }
            if(voices.Count==0){ClipHint.Text="请先导入或识别带说话人的字幕，也可以在字幕表里填写说话人。";return;}
            var panel=new StackPanel();
            var picker=new ComboBox{ItemsSource=voices.Keys.OrderBy(k=>k).ToArray(),SelectedIndex=0};
            var margin=new Slider{Minimum=.25,Maximum=3,Value=.5,TickFrequency=.25,IsSnapToTickEnabled=true,Margin=new Thickness(0,12,0,8)};
            var summary=new TextBlock{TextWrapping=TextWrapping.Wrap};
            panel.Children.Add(picker);panel.Children.Add(margin);panel.Children.Add(summary);
            var existing=Segments.Items.Cast<Segment>().ToArray();
            var result=new List<Segment>();
            void Update(){
                result.Clear();
                if(!(picker.SelectedItem is string key))return;
                var ranges=HighlightSelection.MergeSpeech(voices[key].ToArray(),source.Duration,margin.Value);
                for(int k=0;k<ranges.Length;k+=2){
                    var part=new Segment{Start=ranges[k],End=ranges[k+1]};
                    if(!existing.Any(old=>old.Start<part.End&&part.Start<old.End))result.Add(part);
                }
                summary.Text=$"每侧保留 {margin.Value:0.##} 秒。合并连续发言后可加入 {result.Count} 段，约 {Stamp(result.Sum(s=>s.End-s.Start))}。已跳过与原列表重叠的片段。请连播核对说话人和切点。";
            }
            picker.SelectionChanged+=(_,__)=>Update();margin.ValueChanged+=(_,__)=>Update();Update();
            if(!EditorDialog("按说话人选段",panel,"加入片段")||session!=editSession||id!=revision||exporting)return;
            if(result.Count==0||result.Count+existing.Length>500){ClipHint.Text=result.Count==0?"没有可追加的发言。":"超过 500 段，请增加前后留白合并连续发言。";return;}
            AppendRanges(result);ClipHint.Text=$"已加入 {result.Count} 段，可连播检查，Ctrl+Z 撤销。";
        }

        void BuildHighlights(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||!CommitOpenCue()||editSession==null)return;
            var session=editSession;var id=revision;
            var entries=Highlights().Take(30).ToArray();
            if(entries.Length==0){FindStatus.Text="没有符合当前分类的精华。请先加标记或识别对白。";return;}
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text="按推荐顺序列出。加入时按时间排序，合并重叠部分。保留已有片段。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
            var skip=entries.Select(x=>HighlightSelection.Intermission(x.Reason)).ToArray();
            int count=0;
            var choices=entries.Select((x,i)=>new CheckBox{IsChecked=!skip[i]&&count++<5,Margin=new Thickness(0,4,0,4),
                Content=new TextBlock{Text=(skip[i]?"疑似等待 · ":"")+x.Title+"\n"+x.Detail,TextWrapping=TextWrapping.Wrap,MaxWidth=324}}).ToArray();
            if(skip.Any(v=>v)){
                var show=new CheckBox{Content="显示疑似等待或离开片段（默认不选）"};
                panel.Children.Add(show);
                void Filter(){
                    for(int i=0;i<choices.Length;i++)if(skip[i]){
                        choices[i].Visibility=show.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
                        if(show.IsChecked!=true)choices[i].IsChecked=false;
                    }
                }
                show.Click+=(_,__)=>Filter();Filter();
            }
            foreach(var item in choices)panel.Children.Add(item);
            if(!EditorDialog("挑选精华片段",panel,"加入片段")||editSession!=session||revision!=id||exporting)return;
            var existing=Segments.Items.Cast<Segment>().ToArray();
            var result=new List<Segment>();int skipped=0;
            foreach(var x in entries.Where((entry,i)=>choices[i].IsChecked==true).OrderBy(x=>x.From)){
                if(existing.Any(old=>x.From<old.End&&x.Until>old.Start)){skipped++;continue;}
                if(result.Count>0&&result.Last().End>=x.From)result.Last().End=Math.Max(result.Last().End,x.Until);
                else result.Add(new Segment{Start=x.From,End=x.Until});
            }
            if(result.Count+existing.Length>500){FindStatus.Text="加入后会超过 500 段，请减少勾选。";return;}
            if(result.Count>0)AppendRanges(result);
            FindStatus.Text=$"加入 {result.Count} 段，跳过与已有片段重叠的 {skipped} 项。";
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
