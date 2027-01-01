#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        CancellationTokenSource? assistJob;
        static IEnumerable<Suggestion> AudioPicks(int[] peaks,double duration){
            // Compare each 1-second peak with the surrounding floor, not with the loudest event in the video.
            if(peaks.Length==0)yield break;
            double step=duration/peaks.Length;
            for(int i=0;i<peaks.Length;i++){
                if(peaks[i]<1200||i>0&&peaks[i-1]>=peaks[i]||i+1<peaks.Length&&peaks[i+1]>peaks[i])continue;
                int a=Math.Max(0,i-10),b=Math.Min(peaks.Length,i+11);
                var near=peaks.Skip(a).Take(b-a).OrderBy(x=>x).ToArray();
                double ratio=peaks[i]/(double)Math.Max(600,near[near.Length/2]);
                if(ratio<1.45)continue;
                yield return new Suggestion{From=Math.Max(0,i*step-8),Until=Math.Min(duration,(i+1)*step+12),
                    Kind="声音变化",Reason="音量明显上升，请试听",Rank=ratio};
            }
        }
        static Suggestion[] DraftPicks(IEnumerable<Suggestion> choices,Segment[] existing,
            List<(double time,double end,string line)> transcript,double duration){
            var picks=new List<Suggestion>();
            foreach(var pick in choices.OrderByDescending(p=>p.Rank).ThenBy(p=>p.From)){
                double a=pick.From,b=pick.Until;
                foreach(var row in transcript){
                    if(row.time<a&&row.end>a&&a-row.time<3)a=Math.Max(0,row.time-.12);
                    if(row.time<b&&row.end>b&&row.end-b<3)b=Math.Min(duration,row.end+.18);
                }
                if(b-a<.5||existing.Any(x=>x.Start<b&&x.End>a)||picks.Any(x=>x.From<b&&x.Until>a))continue;
                picks.Add(new Suggestion{From=a,Until=b,Kind=pick.Kind,Reason=pick.Reason,Rank=pick.Rank});
                if(picks.Count>=Math.Min(5,500-existing.Length))break;
            }
            return picks.OrderBy(p=>p.From).ToArray();
        }
        // Return a signed absolute source delay. An ambiguous peak is deliberately left for manual alignment.
        static int? Transient(int[] peaks,double start,double span,double target){
            if(peaks.Length<10)return null;
            int high=peaks.Max();
            int floor=peaks.OrderBy(v=>v).ElementAt(peaks.Length/2);
            if(high<2500||high<floor*4)return null;
            int i=Array.FindIndex(peaks,v=>v>=high*.65);
            if(i<3||peaks.Take(i-1).Skip(Math.Max(0,i-6)).Any(v=>v>high*.32))return null;
            if(peaks.Skip(i+20).Any(v=>v>=high*.65))return null;
            int delay=(int)Math.Round(1000*(target-start-i*span/peaks.Length));
            return Math.Abs(delay)<=10000?delay:null;
        }
        async void Assist(object sender,RoutedEventArgs e){
            if(assistJob!=null){assistJob.Cancel();return;}
            if(editSession==null||source.Duration<.5||exporting||projectBusy||!CommitOpenCue())return;
            var button=(Button)sender;
            var label=button.Content;
            var op=(string)button.Tag;
            bool full=op=="full";
            if(full){
                if(!editingLocal||songEdit!=null||source.Dvr||captionJob!=null||Segments.Items.Count!=0){
                    AssistHint.Text="请在空片段列表的本地视频上生成初稿。";return;
                }
                op="draft";
            }
            var input=source;var server=_playbackServer;int id=revision;
            var old=Segments.Items.Cast<Segment>().Select(p=>new Segment{Start=p.Start,End=p.End}).ToArray();
            var rows=Transcript();
            var delay=originalDelayMs;
            var target=cursor;
            var initial=op=="draft"?Highlights().ToArray():Array.Empty<Suggestion>();
            if(op=="draft"&&initial.Length==0&&FindType.SelectedIndex>0&&AdvancedTools.IsVisible){
                AssistHint.Text="该分类没有候选，请切换到「全部」或先分析精华标签。";return;
            }
            if(op=="draft"&&old.Length>=500){AssistHint.Text="片段列表已满。";return;}
            if(op=="sync")previewPlayer?.SetPause(true);
            if(op=="check"&&old.Length==0){
                if(!ValidRange()){AssistHint.Text="请先选择一个片段。";return;}
                old=new[]{new Segment{Start=left,End=right}};
            }
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            assistJob=job;button.Content="停止分析";AssistHint.Text=op=="sync"?"正在查找附近的敲击声…":"正在本机分析，原片不会改变。";
            try{
                if(op=="auto"){
                    AssistHint.Text="正在自动比对画面和原声，不需要移动播放头…";
                    var sync=await Task.Run(()=>{
                        var clip=input.Dvr&&server!=null?server.EditorSource():input;
                        try{return ClipSync.Measure(clip.Path,Math.Min(input.Duration,clip.Duration),job.Token);}
                        finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                    },job.Token);
                    if(id!=revision||job.IsCancellationRequested||exporting||projectBusy)return;
                    if(delay!=originalDelayMs){AssistHint.Text="已保留你手动调整的偏移。";return;}
                    if(!sync.offset.HasValue){AssistHint.Text=sync.report.Length>0?sync.report:"画面和声音没有足够一致的变化，已保留原偏移。";return;}
                    int offset=sync.offset.Value;
                    if(Math.Abs(offset-delay)<=40){AssistHint.Text="检测到 "+sync.hits+" 处匹配，当前音画已基本同步。";return;}
                    Checkpoint();SetAudioOffset(offset,true);Checkpoint();
                    AssistHint.Text="已按 "+sync.hits+" 处匹配调整原声至 "+offset+" ms。请试听，可撤销。";
                    return;
                }
                double start=op=="sync"?Math.Max(0,target-delay/1000d-1.5):0;
                double end=op=="sync"?Math.Min(input.Duration,target-delay/1000d+1.5):input.Duration;
                double span=end-start;
                if(span<.2){AssistHint.Text="当前播放头没有可对齐的原声。";return;}
                var peaks=op=="draft"&&initial.Length>0?Array.Empty<int>():await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{
                        int bins=(int)Math.Ceiling(span*(op=="sync"?100:op=="check"?5:1));
                        return ClipWave.Peaks(clip.Path,start,span,bins,job.Token);
                    }finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },job.Token);
                if(id!=revision||job.IsCancellationRequested||exporting||projectBusy)return;
                if(op=="sync"){
                    if(Math.Abs(cursor-target)>.1||originalDelayMs!=delay){AssistHint.Text="播放位置或偏移已变，请重新对齐。";return;}
                    int? ms=Transient(peaks,start,span,target);
                    if(!ms.HasValue){AssistHint.Text="没有找到单一清晰的声音，请拖动波形手调。";return;}
                    Checkpoint();SetAudioOffset(ms.Value,true);Checkpoint();
                    AssistHint.Text="原声已调整至 "+ms.Value+" ms，请试听。可撤销或点偏移数字归零。";
                }else if(op=="draft"){
                    var parts=Segments.Items.Cast<Segment>().ToArray();
                    if(parts.Length>=500)return;
                    var picks=DraftPicks(initial.Length>0?initial:AudioPicks(peaks,span),parts,rows,span);
                    if(picks.Length==0){AssistHint.Text="没有新候选。可先标记精彩时刻或识别字幕。";return;}
                    Checkpoint();Segments.SelectedIndex=-1;
                    foreach(var pick in picks){
                        var segment=new Segment{Start=pick.From,End=pick.Until};
                        Segments.Items.Add(segment);segment.UpdateImage(input.Path,editSession!.Token);
                    }
                    if(parts.Length==0&&picks.Length>1)JoinParts.IsChecked=true;
                    UpdateOutput();Checkpoint();
                    if(full){
                        int made=0;
                        bool identify=DetectVoices.IsChecked==true;
                        string rules=CorrectionText.Text;
                        captionJob=job;
                        try{
                            var profile=SpeakerLibrary.InRoom(SongCut.Room(input.Path));
                            if(profile!=null&&profile.Words!="")rules+="\n"+profile.Words;
                            LevelAudio.IsChecked=true;
                            if(CoverPreview.Source==null){UseClipPlan.IsChecked=true;ChangeClipCover(this,e);}
                            foreach(var pick in picks){
                                job.Token.ThrowIfCancellationRequested();
                                if(rows.Any(line=>line.time<pick.Until&&line.end>pick.From)&&LayerList.Items.Cast<ClipLayer>()
                                    .Any(l=>l.Caption&&l.Start<pick.Until&&(l.End<=0||l.End>pick.From)))continue;
                                AssistHint.Text="正在为初稿补对白 · "+FineTime(pick.From)+"。再次点击可停止。";
                                CaptionBook book;
                                try{book=await Task.Run(()=>CaptionBook.Recognize(input.Path,pick.From,pick.Until,rules,identify,job.Token,(_,__)=>{}),job.Token);}
                                catch(System.IO.InvalidDataException){continue;}
                                job.Token.ThrowIfCancellationRequested();
                                if(id!=revision||exporting||projectBusy||LayerList.Items.Count>=200)return;
                                if(!Segments.Items.Cast<Segment>().Any(p=>p.Start==pick.From&&p.End==pick.Until))continue;
                                CreateTrack(book,pick.From,pick.Until,focus:false);made++;
                            }
                            Checkpoint();Seek(picks[0].From);CenterOn(picks[0].From);
                            AssistHint.Text="初稿 "+picks.Length+" 段 · 新增对白 "+made+" 轨，已开启响度均衡。请检查字幕和封面后手动导出。";
                        }finally{if(captionJob==job)captionJob=null;}
                        return;
                    }
                    AssistHint.Text="已按时间追加 "+picks.Length+" 段"+(initial.Length==0?"音量变化候选":"候选")+"，可以试听、微调或撤销。";
                }else{
                    var warnings=new List<Suggestion>();
                    for(int i=0;i<old.Length;i++){
                        var part=old[i];
                        foreach(double edge in new[]{part.Start,part.End}){
                            var cut=rows.FirstOrDefault(r=>r.time+.08<edge&&r.end-.08>edge);
                            if(cut.line!=null)warnings.Add(new Suggestion{From=Math.Max(0,edge-2),Until=Math.Min(span,edge+2),
                                Kind="第 "+(i+1)+" 段 · 可能断句",Reason=(edge==part.Start?"开头":"结尾")+"切进了「"+cut.line+"」"});
                        }
                    }
                    warnings.AddRange(Repeats(old.ToList()).Take(80));
                    foreach(var quiet in QuietRanges(peaks,span)){
                        foreach(var p in old){
                            var a=Math.Max(p.Start,quiet.From+delay/1000d);var b=Math.Min(p.End,quiet.Until+delay/1000d);
                            if(b-a>=2)warnings.Add(new Suggestion{From=a,Until=b,Kind="原声低音量",Reason=$"片段内连续 {b-a:0.0} 秒，请试听"});
                            if(warnings.Count>=81)break;
                        }
                        if(warnings.Count>=81)break;
                    }
                    Finder.IsExpanded=true;ShowFindings(warnings,"未发现明显断句、重叠或长静音。","切点检查");
                    AssistHint.Text=FindStatus.Text+(rows.Count==0?" 没有字幕，未判断断句。":"");
                }
            }catch(Exception ex){if(id==revision)AssistHint.Text=job.IsCancellationRequested?"已停止分析。":"分析未完成，"+ex.Message;}
            finally{assistJob=null;button.Content=label;}
        }
    }
}
