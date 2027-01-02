#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;
using Newtonsoft.Json.Linq;
using Microsoft.WindowsAPICodePack.Dialogs;
using Microsoft.WindowsAPICodePack.Dialogs.Controls;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        sealed class Moment : System.ComponentModel.INotifyPropertyChanged
        {
            public int Second,Count,Reactions;
            public bool Manual;
            public string Note="";
            public string? ModelText;
            string evidence="";
            public string Evidence {get=>evidence;set{if(value==evidence)return;evidence=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Evidence)));}}
            public double Score;
            public string Topic="弹幕激增";
            string summary="等待语音分析";
            public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
            public string Summary {get=>summary;set{if(value==summary)return;summary=value;PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(nameof(Summary)));}}
            public string Caption=>ToString();
            public List<string> Samples=new List<string>();
            public override string ToString()=>Stamp(Second)+(Manual?"   ★ "+(Note==""?"我的标记":Note):$"   {Topic}" + (Count>0?$" · {Count} 条":""));
        }
        readonly List<Moment> moments=new List<Moment>();
        bool sortByHeat;
        void ToggleHeatOrder(object sender,RoutedEventArgs e){sortByHeat=!sortByHeat;((Button)sender).Content=sortByHeat?"按时间排列":"精彩排行";RefreshMoments();}
        int heatVersion;
        void ClearMoments(){
            beatTimes=Array.Empty<double>();ClearFindings();
            StopLiveHeat();StopSpeech();speechThrough=0;speech.Clear();speakers.Clear();SpeechStatus.Text="";frameHold=false;
            heatVersion++;ScanButton.IsEnabled=true;
            moments.Clear();PeakList.Items.Clear();Heat.Children.Clear();
            PeakPanel.Visibility=Visibility.Collapsed;
            HeatHint.Text="开启后本地分析语音和弹幕，选择标签不会改变播放位置。";
        }
        static List<Moment> FindMoments(IEnumerable<string> rows,double duration,CancellationToken token){
            var tags=new System.Text.RegularExpressions.Regex(@"\{[^}]*\}");
            var bins=new Dictionary<int,Moment>();
            var reaction=new System.Text.RegularExpressions.Regex("哈{2,}|好好笑|太好笑|绷不住|生日快乐|生日快樂|恭喜|卧槽|我靠|笑死|救命|绝了|名场面|切片|高能|好听|泪目|好帅|好可爱|[！!？?]{2,}|6{3,}|草草|🤣|😂");
            foreach(var line in rows){
                token.ThrowIfCancellationRequested();
                if(!line.StartsWith("Dialogue:",StringComparison.OrdinalIgnoreCase))continue;
                var f=line.Split(new[]{','},10);
                if(f.Length!=10||!TimeSpan.TryParse(f[1],CultureInfo.InvariantCulture,out var t)||t.TotalSeconds<0||t.TotalSeconds>=duration)continue;
                int k=(int)t.TotalSeconds/5;
                if(!bins.TryGetValue(k,out var b))bins[k]=b=new Moment{Second=k*5};
                b.Count++;
                string message=tags.Replace(f[9],"").Replace(@"\N"," ").Trim();
                if(reaction.IsMatch(message))b.Reactions++;
                if(message.Length>0&&message.Length<=80&&b.Samples.Count<160)b.Samples.Add(message);
            }
            // Compare 10 seconds against the surrounding two minutes, leaving a buffer for lingering reactions.
            var ranked=new List<Moment>();
            foreach(var pair in bins){
                int k=pair.Key;
                bins.TryGetValue(k+1,out var next);
                int n=pair.Value.Count+(next?.Count??0),r=pair.Value.Reactions+(next?.Reactions??0);
                double total=0,reactions=0,samples=0;
                for(int j=k-13;j<=k+14;j++){
                    if(j<0||j*5>=duration||(j>=k-1&&j<=k+2))continue;
                    samples++;if(bins.TryGetValue(j,out var neighbor)){total+=neighbor.Count;reactions+=neighbor.Reactions;}
                }
                double expected=2*total/Math.Max(1,samples);
                double reactionSurge=Math.Max(0,r-2*reactions/Math.Max(1,samples));
                double score=(n-expected+1.6*reactionSurge)/Math.Sqrt(expected+2);
                if(n<4||score<3.8)continue;
                var samplesText=pair.Value.Samples.Concat(next?.Samples??Enumerable.Empty<string>()).ToArray();
                if(r==0 && samplesText.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count()<2)continue;
                var topics=new[]{("笑场","哈哈|笑死|太好笑|好好笑|绷不住|🤣|😂"),("歌舞","好听|唱歌|跳舞|舞蹈|开口跪"),("感动","泪目|哭了|感动|呜呜"),("惊喜","好帅|可爱|厉害|绝了|好美"),("高能","名场面|卧槽|我靠|救命|高能|切片|[？?]{2,}")};
                var best=topics.Select(x=>(Name:x.Item1,Hits:samplesText.Count(y=>System.Text.RegularExpressions.Regex.IsMatch(y,x.Item2)))).OrderByDescending(x=>x.Hits).First();
                var snapshot=new Moment{Second=k*5,Count=n,Reactions=r,Score=score,Topic=best.Hits>=2?best.Name:"热议"};
                snapshot.Samples.AddRange(samplesText.Distinct().Take(10));
                ranked.Add(snapshot);
            }
            var result=new List<Moment>();
            foreach(var m in ranked.OrderByDescending(x=>x.Score)){
                if(result.All(x=>Math.Abs(x.Second-m.Second)>=45))result.Add(m);
            }
            return result;
        }
        kirakira.Core.IRoom? heatRoom;
        DateTime heatOrigin,heatDue;
        bool heatBusy;
        readonly Queue<(double time,string row)> heatBuffer=new Queue<(double,string)>();
        void StopLiveHeat(){
            if(heatRoom!=null)heatRoom.DanmakuReceived-=HeatMessage;
            lock(heatBuffer){heatRoom=null;heatBuffer.Clear();}
            heatBusy=false;ScanButton.Content="精华标签";
        }
        void HeatMessage(object? sender,kirakira.Core.RoomDanmakuEventArgs e){
            lock(heatBuffer){
                if(heatRoom==null||sender!=heatRoom||string.IsNullOrWhiteSpace(e.Text))return;
                var t=DateTime.UtcNow-heatOrigin;
                heatBuffer.Enqueue((t.TotalSeconds,$@"Dialogue: 0,{t:h\:mm\:ss\.ff},,,,,,,,{e.Text}"));
                while(heatBuffer.Count>0&&heatBuffer.Peek().time<t.TotalSeconds-160)heatBuffer.Dequeue();
            }
        }
        async void UpdateLiveHeat(){
            if(heatRoom==null||heatBusy||editSession==null||DateTime.UtcNow<heatDue)return;
            heatDue=DateTime.UtcNow.AddSeconds(5);
            bool ended=!heatRoom.Streaming;
            int version=heatVersion;var token=editSession.Token;var duration=source.Duration;
            string[] rows;lock(heatBuffer)rows=heatBuffer.Select(x=>x.row).ToArray();
            heatBusy=true;
            try{
                var found=await Task.Run(()=>FindMoments(rows,duration,token),token);
                if(version!=heatVersion||token.IsCancellationRequested)return;
                foreach(var item in found.Where(x=>x.Second>=duration-75)){
                    if(moments.Any(x=>!x.Manual&&Math.Abs(x.Second-item.Second)<45))continue;
                    moments.Add(item);Describe(item);PeakList.Items.Add(item);
                    PeakPanel.Visibility=Visibility.Visible;PaintHeat();
                }
                HeatHint.Text=(ended?"直播已结束":"实时更新中")+" · "+moments.Count+" 个标签，仅手动试听";
                if(ended){StopLiveHeat();if(speechJob!=null)ScanButton.Content="停止分析";}
            }catch(OperationCanceledException){}
            catch(Exception ex){if(version==heatVersion)HeatHint.Text=ex.Message;}
            finally{if(version==heatVersion)heatBusy=false;}
        }
        async void ScanHighlights(object sender,RoutedEventArgs e){
            if(editSession==null||source.Duration<=0||previewPlayer==null){HeatHint.Text="请先打开一场录播或回放。";return;}
            if(speechJob!=null||heatRoom!=null){heatVersion++;StopLiveHeat();StopSpeech();SpeechStatus.Text="";HeatHint.Text="已停止更新，已有标签保留。";return;}
            var ct=editSession.Token;var input=source;var folder=EditFolder;
            if(!editingLocal&&_selectedRoom!=null&&_selectedRoom.Streaming){
                heatRoom=_selectedRoom;heatOrigin=DateTime.UtcNow.AddSeconds(-input.Duration);
                heatRoom.DanmakuReceived+=HeatMessage;ScanButton.Content="停止更新";
            }
            int version=++heatVersion;
            ScanButton.Content="停止分析";HeatHint.Text="正在比较各时段的弹幕密度和观众反应…";
            try{
                bool live=heatRoom!=null;
                ClipMessage[]? snapshot=null;
                if(chatReady)lock(liveMessages)snapshot=liveMessages.ToArray();
                var found=await Task.Run(()=>{
                    var raw=snapshot??TimelineClip.RecordedChat(input.Path,ct).ToArray();
                    var rows=raw.Length>0?raw.Select(m=>$@"Dialogue: 0,{TimeSpan.FromSeconds(m.Time):h\:mm\:ss\.ff},,,,,,,,{m.Text}"):
                        File.ReadLines(TimelineClip.LoadComments(input.Path,folder,ct));
                    var result=FindMoments(rows,input.Duration,ct);
                    foreach(var sc in raw.Where(x=>x.Sc&&x.Time>=0&&x.Time<input.Duration)){
                        var near=result.Where(m=>Math.Abs(m.Second-sc.Time)<16).OrderBy(m=>Math.Abs(m.Second-sc.Time)).FirstOrDefault();
                        if(near==null){near=new Moment{Second=(int)sc.Time,Topic="醒目留言"};result.Add(near);}
                        near.Score+=1+Math.Min(3,Math.Log10(1+sc.Price));
                        if(!near.Topic.Contains("醒目留言"))near.Topic+=" · 醒目留言";
                    }
                    return result.OrderByDescending(m=>m.Score).Take(120).ToList();
                },ct);
                if(ct.IsCancellationRequested||version!=heatVersion)return;
                if(live){
                    foreach(var old in moments.Where(x=>!x.Manual))
                        if(found.All(x=>Math.Abs(x.Second-old.Second)>=45))found.Add(old);
                }
                moments.RemoveAll(x=>!x.Manual);
                moments.AddRange(found);RefreshMoments();
                HeatHint.Text=live?"正在分析直播 · 选择标签不跳转":found.Count==0?(input.Dvr?"正在分析缓存语音。":"未发现明显弹幕峰值，继续分析语音。"):
                    $"{found.Count} 个候选 · 每 10 秒统计一次，试听会回看前文，加入后可微调。";
            }catch(Exception ex){if(version==heatVersion)HeatHint.Text=heatRoom!=null?"已开启实时标签 · 从当前弹幕开始分析":ex is FileNotFoundException?"未找到同场弹幕，使用语音分析。":ex.Message;}
            finally{if(version==heatVersion){
                    speechJob=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    _=DescribeRecording(speechJob.Token);
                }}
        }
        readonly Dictionary<int,string> speakers=new Dictionary<int,string>();
        int speechThrough;
        CancellationTokenSource? speechJob;
        readonly SortedDictionary<int,string> speech=new SortedDictionary<int,string>();
        void StopSpeech(){
            speechJob?.Cancel();speechJob?.Dispose();speechJob=null;ScanButton.Content="精华标签";
        }
        KeyValuePair<int,string>[] ContextFor(int second){
            var result=new List<KeyValuePair<int,string>>();
            for(int t=Math.Max(0,second-55);t<=second+35;t++)
                if(speech.TryGetValue(t,out var value))result.Add(new KeyValuePair<int,string>(t,value));
            return result.ToArray();
        }
        void Describe(Moment m){
            var lines=ContextFor(m.Second);
            if(lines.Length==0){
                m.Summary=speechJob!=null&&speechThrough<m.Second+10?"等待语音分析":"语音不清或没有对白 · 待核对";
                return;
            }
            var excerpt=StoryDigest.Extract(lines,m.Second);
            if(string.IsNullOrEmpty(excerpt)){m.Summary="语音不清 · 待核对";return;}
            var named=lines.Where(x=>speakers.ContainsKey(x.Key)&&Math.Abs(x.Key-m.Second)<=12).ToArray();
            m.Evidence=named.Length>0?string.Join(" · ",named.Select(x=>speakers[x.Key]+"："+x.Value)):excerpt;
            if(m.ModelText==null)m.Summary=named.Length>0?"语音摘录 · "+string.Join(" · ",named.OrderBy(x=>Math.Abs(x.Key-m.Second)).Take(3).OrderBy(x=>x.Key).Select(x=>speakers[x.Key]+"："+x.Value)):StoryDigest.Fallback(lines,m.Second,excerpt);
        }
        async Task ImproveMoments(int start,int end,bool final,CancellationToken token,Moment? selected=null){
            if(!StoryDigest.Ready)return;
            var pending=selected!=null?new[]{selected}:moments.Where(m=>m.ModelText==null&&m.Second>=start-36&&m.Second<=(final?end:end-35))
                .OrderByDescending(m=>m.Second).ToArray();
            async Task Summarize(Moment m){
                token.ThrowIfCancellationRequested();
                var lines=ContextFor(m.Second);
                var labels=lines.Where(x=>speakers.ContainsKey(x.Key)).ToDictionary(x=>x.Key,x=>speakers[x.Key]);
                var text=await StoryDigest.Generate(lines,m.Second,token,labels);
                token.ThrowIfCancellationRequested();
                if(text!=null){m.ModelText=text;m.Summary="本地摘要 · "+text;}
            }
            foreach(var moment in pending)await Summarize(moment);
        }
        static (Dictionary<int,string> lines,Dictionary<int,string> names) SpeechChunk(string path,int start,int end,CancellationToken token,bool quick=false,bool detailed=false){
            string raw=new SongCut{Start=start,End=end}.RecognizeVocal(path,token,"auto",detailed,quick);
            var spans=new List<double[]>();
            var lines=new Dictionary<int,string>();
            foreach(System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(raw.Replace("\r",""),@"(?m)^(\d\d:\d\d:\d\d,\d+) --> (\d\d:\d\d:\d\d,\d+)\n([^\n]+)")){
                double a=TimeSpan.Parse(match.Groups[1].Value.Replace(',','.'),CultureInfo.InvariantCulture).TotalSeconds;
                double b=TimeSpan.Parse(match.Groups[2].Value.Replace(',','.'),CultureInfo.InvariantCulture).TotalSeconds;
                spans.Add(new[]{a,b});
                int t=start+(int)a;
                string line=match.Groups[3].Value.Trim();
                if(t<end&&line.Length>1&&!System.Text.RegularExpressions.Regex.IsMatch(line,"字幕|订阅|訂閱|点赞关注|點贊關注|Amara.org"))lines[t]=line;
            }
            return (lines,SongCut.Speakers(path,start,end-start,spans,token));
        }
        async void RefineSpeech(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)||editSession==null||source.Duration<=0)return;
            var token=editSession.Token;
            int version=heatVersion;
            var input=source;
            var server=_playbackServer;
            int start=Math.Max(0,m.Second-17),end=Math.Min((int)input.Duration,m.Second+15);
            if(end-start<3)return;
            RefineButton.IsEnabled=false;
            HeatHint.Text="正在用大模型复听 "+Stamp(m.Second);
            try{
                var result=await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{return SpeechChunk(clip.Path,start,end,token,false,true);}
                    finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },token);
                if(version!=heatVersion||token.IsCancellationRequested||!moments.Contains(m))return;
                if(result.lines.Count==0){HeatHint.Text="未听清，保留原结果";return;}
                for(int t=start;t<end;t++){speech.Remove(t);speakers.Remove(t);}
                foreach(var line in result.lines)speech[line.Key]=line.Value;
                foreach(var name in result.names)speakers[name.Key]=name.Value;
                m.ModelText=null;Describe(m);
                await ImproveMoments(start,end,true,token,m);
                if(version==heatVersion)HeatHint.Text="已复听 "+Stamp(m.Second);
            }catch(Exception ex){if(version==heatVersion)HeatHint.Text="复听未完成 · "+ex.Message;}
            finally{RefineButton.IsEnabled=true;}
        }
        async Task DescribeRecording(CancellationToken token){
            var server=_playbackServer;
            int history=0,limit=(int)Math.Ceiling(source.Duration),tail=limit;
            bool live=heatRoom!=null;
            if(live){limit=Math.Max(0,tail-28);tail=limit;}
            int failures=0;
            try{
                while(!token.IsCancellationRequested){
                    bool running=live&&_selectedRoom?.Streaming==true;
                    int duration=(int)(running?Math.Floor(source.Duration):Math.Ceiling(source.Duration));
                    if(live&&!running&&server!=null){
                        if(source.Dvr)await RefreshDvrLength(revision);
                        token.ThrowIfCancellationRequested();
                        duration=(int)Math.Ceiling(Math.Max(source.Duration,_selectedRoom?.Stats?.FileMaxTimestamp.TotalSeconds??0));
                    }
                    if(running&&duration-tail<24&&history>=limit){await Task.Delay(2000,token);continue;}
                    bool recent=live&&(duration-tail>=24||(!running&&duration>tail));
                    if(!recent&&history>=limit)break;
                    int start=recent?tail:history;
                    int end=recent?Math.Min(duration,tail+28):Math.Min(limit,history+(history==0?18:36));
                    if(end<=start)break;
                    var input=source;
                    SpeechStatus.Text=(recent?"正在跟进直播 ":"正在分析录播 ")+Stamp(start)+" / "+Stamp(duration);
                    try{
                        var lines=await Task.Run(()=>{
                            var clip=input.Dvr&&server!=null?server.EditorSource():input;
                            try{return SpeechChunk(clip.Path,Math.Max(0,start-2),end,token,true);}
                            finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                        },token);
                        token.ThrowIfCancellationRequested();
                        foreach(var line in lines.lines){
                            speech[line.Key]=line.Value;
                            if(lines.names.TryGetValue(line.Key,out var who))speakers[line.Key]=who;
                            else speakers.Remove(line.Key);
                        }
                        if(!recent)speechThrough=end;
                        foreach(var t in lines.lines.Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x.Value,"讲个故事|讲故事|故事|小时候|小時候|有一次|那时候|没想到|沒想到|我跟你说|我跟你說|好好笑|笑死|太好笑|吓死|嚇死|我宣布|第一次|居然|给大家唱|給大家唱"))){
                            if(moments.All(x=>Math.Abs(x.Second-t.Key)>=45))moments.Add(new Moment{Second=t.Key,Topic="语音亮点"});
                        }
                        // Only labels whose [-55,+35] context overlaps this chunk can change.
                        RefreshMoments(start-2,end);
                        await ImproveMoments(start,end,false,token);
                    }catch(Exception ex)when(!token.IsCancellationRequested){
                        logger.Debug(ex,"语音摘要失败");failures++;
                        if(failures>=3&&speech.Count==0)throw;
                    }
                    if(recent)tail=end;else history=end;
                    if(live)SpeechStatus.Text="已跟进至 "+Stamp(tail)+" · 历史已读 "+Stamp(history);
                }
                token.ThrowIfCancellationRequested();
                await ImproveMoments(Math.Max(0,Math.Max(tail,limit)-1),Math.Max(tail,limit),true,token);
                if(editingLocal&&songEdit==null&&!source.Dvr){
                    var path=source.Path;var words=speech.ToArray();
                    await Task.Run(()=>IndexTranscript(path,words),token);
                    token.ThrowIfCancellationRequested();
                }
                speechThrough=int.MaxValue;RefreshMoments();
                SpeechStatus.Text=$"语音分析完成 · {moments.Count} 个标签 · {moments.Count(x=>x.ModelText!=null)} 条模型摘要"+(StoryDigest.Ready?"":" · 本地摘录模式")+(failures>0?$" · {failures} 段失败":"");
            }catch(Exception ex){if(!token.IsCancellationRequested)SpeechStatus.Text="语音分析失败 · "+ex.Message;}
            finally{if(!token.IsCancellationRequested){StopSpeech();if(heatRoom!=null)ScanButton.Content="停止更新";}}
        }
        double[] beatTimes=Array.Empty<double>();
        async void BeatGuide(object sender,RoutedEventArgs e){
            if(beatTimes.Length>0){beatTimes=Array.Empty<double>();PaintHeat();HeatHint.Text="已清除节拍参考。";return;}
            if(editSession==null||source.Dvr||!ValidRange()){HeatHint.Text="请先选择本地视频范围。";return;}
            var session=editSession;var input=source.Path;var ct=session.Token;double a=left,span=right-left;
            if(span>1800){HeatHint.Text="请一次选择不超过 30 分钟的片段。";return;}
            var button=(Button)sender;button.IsEnabled=false;HeatHint.Text="正在分析选段的声音起伏…";
            try{
                var times=await Task.Run(()=>ClipWave.Onsets(ClipWave.Peaks(input,a,span,Math.Max(1,(int)(span*40)),ct),a,span),ct);
                if(session!=editSession)return;
                beatTimes=times;PaintHeat();HeatHint.Text=$"检测到 {times.Length} 个声音重拍参考点。按住 Shift 暂停吸附，再点节拍参考清除。";
            }catch(Exception ex){if(session==editSession)HeatHint.Text=ex.Message;}
            finally{button.IsEnabled=true;}
        }
        void Annotate(object sender,RoutedEventArgs e){
            if(previewPlayer==null||exporting||source.Duration<=0)return;
            var selected=PeakList.SelectedItem as Moment;
            int at=selected?.Manual==true?selected.Second:(int)cursor;
            var existing=moments.FirstOrDefault(m=>m.Manual&&m.Second==at);
            var panel=new DockPanel{Margin=new Thickness(15)};
            var w=Sheet("标记备注 · "+Stamp(at),panel);w.Height=170;w.Width=Math.Min(w.Width,460);
            var actions=new WrapPanel();DockPanel.SetDock(actions,Dock.Bottom);panel.Children.Add(actions);
            var note=new TextBox{Text=existing?.Note??"",MaxLength=140,TextWrapping=TextWrapping.Wrap};
            panel.Children.Add(note);
            SheetButton(actions,"保存备注",()=>w.DialogResult=true);
            if(existing!=null)SheetButton(actions,"删除标记",()=>{Checkpoint();moments.Remove(existing);RefreshMoments();Checkpoint();w.Close();});
            w.Loaded+=(_,__)=>note.Focus();
            if(w.ShowDialog()!=true)return;
            Checkpoint();if(existing!=null)moments.Remove(existing);
            var marker=new Moment{Manual=true,Second=at,Note=note.Text.Trim()};
            moments.Add(marker);RefreshMoments();PeakList.SelectedItem=marker;Checkpoint();
        }
        void BookmarkMoment(object sender,RoutedEventArgs e){
            if(previewPlayer==null||source.Duration<=0)return;
            AddManual((int)cursor);
            HeatHint.Text="已标记 "+Stamp(cursor)+" · 加入选段后可导出。";
        }
        void AddManual(int sec){
            Checkpoint();
            var marker=moments.FirstOrDefault(m=>m.Manual&&m.Second==sec);
            if(marker==null){marker=new Moment{Manual=true,Second=sec};moments.Add(marker);}
            RefreshMoments();PeakList.SelectedItem=marker;PeakList.ScrollIntoView(marker);Checkpoint();
        }
        void RefreshMoments(int? changedFrom=null,int changedTo=0){
            var ordered=sortByHeat?moments.OrderByDescending(x=>x.Score).ThenBy(x=>x.Second).ToArray():moments.OrderBy(x=>x.Second).ToArray();
            foreach(var m in ordered)
                if(!changedFrom.HasValue||m.Second+35>=changedFrom.Value&&m.Second-55<changedTo)Describe(m);
            bool changed=!PeakList.Items.Cast<Moment>().SequenceEqual(ordered);
            if(changed){
                var selected=PeakList.SelectedItem;
                PeakList.Items.Clear();
                foreach(var m in ordered)PeakList.Items.Add(m);
                if(selected!=null && PeakList.Items.Contains(selected))PeakList.SelectedItem=selected;
            }
            PeakPanel.Visibility=moments.Count>0?Visibility.Visible:Visibility.Collapsed;
            if(changed||!changedFrom.HasValue)PaintHeat();
        }
        void PaintHeat(){
            Heat.Children.Clear();
            if(source.Duration<=0)return;
            PaintDensity();
            foreach(double at in beatTimes){
                double pos=(at-Pan.Value)*Track.ActualWidth/SpanSeconds;
                if(pos<0||pos>Track.ActualWidth)continue;
                var beat=new Border{Width=1.5,Height=14,Background=System.Windows.Media.Brushes.MediumTurquoise};
                Canvas.SetLeft(beat,pos);Heat.Children.Add(beat);
            }
            foreach(var m in moments){
                var mark=new Border{Width=m.Manual?4:3,Height=m.Manual?46:Math.Min(44,8+m.Score*3),
                    Background=m.Manual?System.Windows.Media.Brushes.Gold:System.Windows.Media.Brushes.DeepPink};
                Canvas.SetLeft(mark,(m.Second-Pan.Value)*Track.ActualWidth/SpanSeconds);
                Canvas.SetTop(mark,48-mark.Height);Heat.Children.Add(mark);
            }
        }
        void PrevMoment(object sender,RoutedEventArgs e)=>PeakList.SelectedIndex=PeakList.SelectedIndex<=0?PeakList.Items.Count-1:PeakList.SelectedIndex-1;
        void NextMoment(object sender,RoutedEventArgs e){if(PeakList.Items.Count>0)PeakList.SelectedIndex=(PeakList.SelectedIndex+1)%PeakList.Items.Count;}
        void PreviewMoment(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)||previewPlayer==null)return;
            Seek(MomentStart(m));CenterOn(cursor);
            if(!previewPlayer.IsPlaying)previewPlayer.Play();
        }
        void KeepMoment(object sender,RoutedEventArgs e){
            if(!(PeakList.SelectedItem is Moment m)){HeatHint.Text="请先选中一个候选或标记。";return;}
            Segments.SelectedIndex=-1;
            left=MomentStart(m);right=Math.Floor(Math.Min(source.Duration,m.Second+20)*10)/10;
            Bounds();AddClip(sender,e);
            Segments.SelectedItem=Segments.Items.Cast<Segment>().FirstOrDefault(x=>x.Start==left&&x.End==right);
            HeatHint.Text="选段已保留 · 拖动两端微调，或继续试听下一处。";
        }
    }
}
