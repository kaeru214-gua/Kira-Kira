#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using LibVLCSharp.Shared;
using CliWrap;
using CliWrap.Buffered;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        ClipLayer? cueLayer;
        int cueIndex=-1;
        bool cueBusy,cueDirty,wordsLoaded;
        CancellationTokenSource? captionJob;
        static string CorrectionsFile=>Path.Combine(Path.GetDirectoryName(SettingsFile)!,"clip-dictionary.txt");

        void OpenCaptions(object sender,RoutedEventArgs e){
            if(exporting||editSession==null||source.Duration<=0){ClipHint.Text="请先打开视频。";return;}
            OptionsScroll.Visibility=Visibility.Collapsed;
            CaptionPane.Visibility=Visibility.Visible;
            if(ProfileList.Items.Count==0)ReloadProfiles();
            if(!wordsLoaded){
                try{
                    if(File.Exists(CorrectionsFile))CorrectionText.Text=File.ReadAllText(CorrectionsFile);
                    wordsLoaded=true;
                }catch(Exception ex){CaptionStatus.Text=ex.Message;}
            }
            SyncCaptionSelection();
        }
        void HideCaptionPane(){
            ClearCueSelection();
            CaptionPane.Visibility=Visibility.Collapsed;OptionsScroll.Visibility=Visibility.Visible;
            CaptionStatus.Text="";
        }
        void CloseCaptions(object sender,RoutedEventArgs e){
            if(CommitOpenCue())HideCaptionPane();
        }
        void ClearCueSelection(){
            cueBusy=true;cueLayer=null;cueIndex=-1;cueDirty=false;
            CueList.ItemsSource=null;CuePanel.Visibility=ConvertPanel.Visibility=Visibility.Collapsed;
            CueWarning.Text="";cueBusy=false;
        }
        void SyncCaptionSelection(){
            if(cueBusy||CaptionPane==null||CaptionPane.Visibility!=Visibility.Visible)return;
            var layer=LayerList.SelectedItem as ClipLayer;
            if(layer!=cueLayer){
                if(cueDirty&&cueLayer!=null&&!CommitOpenCue()){
                    cueBusy=true;LayerList.SelectedItem=cueLayer;cueBusy=false;return;
                }
                ClearCueSelection();
            }
            ConvertPanel.Visibility=layer?.Caption==true&&layer.Book==null?Visibility.Visible:Visibility.Collapsed;
            if(layer?.Book==null)return;
            if(cueLayer==layer&&cueDirty)return;
            int at=layer==cueLayer?cueIndex:Array.FindIndex(layer.Book.Lines,c=>layer.Start+c.Start<=cursor&&cursor<layer.Start+c.End);
            cueLayer=layer;ShowCues(at);
        }
        void ShowCues(int index){
            var layer=cueLayer!;
            var book=layer.Book!;
            cueBusy=true;
            try{
                CuePanel.Visibility=Visibility.Visible;
                CueList.ItemsSource=book.Lines.Select(c=>new{Time=Stamp(layer.Start+c.Start),Label=(c.Alternative.Length>0?"[复听] ":"")+c.ToString()}).ToArray();
                CueStyle.SelectedIndex=book.Style;CueSize.Value=book.Size;
                ColorVoices.IsChecked=book.Colors;ShowVoices.IsChecked=book.Names;GlowWords.IsChecked=book.Highlight;
                cueIndex=Math.Max(0,Math.Min(index,book.Lines.Length-1));
                CueList.SelectedIndex=cueIndex;
                CueList.ScrollIntoView(CueList.SelectedItem);
                var line=book.Lines[cueIndex];
                ReviewChoice.Visibility=line.Alternative.Length>0?Visibility.Visible:Visibility.Collapsed;
                ReviewLabel.Text="采用复听结果 · "+line.Alternative;
                CueStart.Text=FineTime(layer.Start+line.Start);CueEnd.Text=FineTime(layer.Start+line.End);
                CueText.Text=line.Text;CueSpeaker.Text=line.Speaker;CueColor.SelectedIndex=line.Color;
                cueDirty=false;CheckOcclusion();
            }finally{cueBusy=false;}
        }
        void UseAlternative(object sender,RoutedEventArgs e){
            if(cueLayer?.Book==null||cueIndex<0||cueIndex>=cueLayer.Book.Lines.Length)return;
            var alternative=cueLayer.Book.Lines[cueIndex].Alternative;
            if(alternative.Length>0)CueText.Text=alternative;
        }
        void CueChanged(object sender,RoutedEventArgs e){
            if(cueBusy||cueLayer==null)return;
            cueDirty=true;CueWarning.Text="修改后点「应用」，也可切换到下一句保存。";
        }
        void ChooseCue(object sender,SelectionChangedEventArgs e){
            if(cueBusy||cueLayer?.Book==null||CueList.SelectedIndex<0)return;
            var requested=cueLayer.Book.Lines[CueList.SelectedIndex];
            double requestedTime=cueLayer.Start+requested.Start;
            if(!CommitOpenCue()){
                cueBusy=true;CueList.SelectedIndex=cueIndex;cueBusy=false;return;
            }
            int i=Array.IndexOf(cueLayer.Book.Lines,requested);
            if(i<0)i=Array.FindIndex(cueLayer.Book.Lines,row=>Math.Abs(cueLayer.Start+row.Start-requestedTime)<.00001&&row.Text==requested.Text);
            if(i<0)return;
            ShowCues(i);FocusCue(false);
        }
        void FocusCue(bool play){
            if(cueLayer?.Book==null||cueIndex<0)return;
            var c=cueLayer.Book.Lines[cueIndex];
            double from=cueLayer.Start+c.Start,until=Math.Min(source.Duration,Math.Min(cueLayer.End>0?cueLayer.End:source.Duration,cueLayer.Start+c.End));
            if(until<=from){CueWarning.Text="这句话在字幕轨显示范围外，请延长轨道。";return;}
            StopAudioSample();previewPlayer?.SetPause(true);
            Seek(play?from:(from+until)/2);CenterOn(cursor);Layers.ShowTime(cursor);
            if(play){cueStop=until;previewPlayer?.Play();}
        }
        double? cueStop;
        void ListenCue(object sender,RoutedEventArgs e){if(CommitOpenCue())FocusCue(true);}
        void SaveCue(object sender,RoutedEventArgs e){if(CommitOpenCue())FocusCue(false);}

        void ReplaceBook(CaptionBook book,int index,double? start=null,double? end=null){
            string ass=book.Ass();
            if(ClipHint.Text=="请检查正在修改的字幕。")ClipHint.Text="";
            var layer=cueLayer!;
            layer.Book=book;layer.Ass=ass;
            if(start.HasValue)layer.Start=start.Value;
            if(end.HasValue)layer.End=end.Value;
            Layers.Refresh(layer);ShowCues(index);SyncTiming();DrawLanes();Checkpoint();
            LayerTip.Text=book.Lines.Length+" 句 · 从 "+FineTime(layer.Start)+" 开始";
        }
        bool CommitOpenCue(){
            if(!cueDirty||cueLayer?.Book==null||cueIndex<0)return true;
            if(!Seconds(CueStart.Text,out var start)||!Seconds(CueEnd.Text,out var end)||end>source.Duration+.0001||end-start<.049999||string.IsNullOrWhiteSpace(CueText.Text)){
                CueWarning.Text="请输入文字，结束要比开始晚至少 0.05 秒，不能超出原片。";
                ClipHint.Text="请检查正在修改的字幕。";return false;
            }
            try{
                var layer=cueLayer;
                var book=layer.Book.Copy();
                var line=book.Lines[cueIndex];
                double origin=Math.Min(layer.Start,start);
                foreach(var c in book.Lines)c.Start+=layer.Start-origin;
                foreach(var c in book.Lines)c.End+=layer.Start-origin;
                line.Start=start-origin;line.End=end-origin;line.Text=CueText.Text.Trim().Replace("\r","");
                if(line.Text==line.Alternative)line.Alternative="";
                if(line.Speaker!=CueSpeaker.Text.Trim()){line.Ink="";line.Effect=0;}
                line.Color=Math.Max(0,CueColor.SelectedIndex);line.Speaker=CueSpeaker.Text.Trim();
                // Keep object identity for an in-flight list selection when times reorder.
                var old=layer.Book.Lines;
                var order=Enumerable.Range(0,book.Lines.Length).OrderBy(k=>book.Lines[k].Start).ToArray();
                book.Lines=order.Select(k=>k==cueIndex||origin!=layer.Start?book.Lines[k]:old[k]).ToArray();
                ReplaceBook(book,Array.IndexOf(order,cueIndex),origin,layer.End<=0?0:Math.Max(layer.End,end));
                return true;
            }catch(Exception ex){CueWarning.Text=ex.Message;return false;}
        }
        void BookStyleChanged(object sender,RoutedEventArgs e){
            if(cueBusy||cueLayer?.Book==null)return;
            int size=(int)Math.Round(CueSize.Value),style=CueStyle.SelectedIndex;
            bool color=ColorVoices.IsChecked==true,names=ShowVoices.IsChecked==true,highlight=GlowWords.IsChecked==true;
            if(!CommitOpenCue())return;
            var next=cueLayer.Book.Copy();next.Size=size;next.Style=style;next.Highlight=highlight;next.Colors=color;next.Names=names;
            ReplaceBook(next,cueIndex);
        }
        void CreateTrack(CaptionBook book,double start,double end,ClipLayer? original=null,bool focus=true){
            var layer=new ClipLayer{FileName=CaptionBook.Id,Book=book,Ass=book.Ass(),X=original?.X??0,Y=original?.Y??0,Width=1,Start=start,End=end};
            Checkpoint();
            if(original!=null)RemoveLayer(original);
            Layers.Add(layer);LayerList.Items.Add(layer);
            if(!focus){DrawLanes();Checkpoint();return;}
            LayerList.SelectedItem=layer;
            LayerList.ScrollIntoView(layer);OpenCaptions(this,new RoutedEventArgs());
            Checkpoint();FocusCue(false);
        }
        void EditImported(object sender,RoutedEventArgs e){
            if(!(LayerList.SelectedItem is ClipLayer layer)||!layer.Caption||layer.Book!=null)return;
            try{
                var book=CaptionBook.Import(layer.Ass);
                CreateTrack(book,layer.Start,layer.End,layer);
                CaptionStatus.Text="已转成可编辑文字，原字幕文件保留。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }
        void NewCue(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||source.Duration<.1)return;
            if(cueLayer==null&&LayerList.Items.Count>=200){CaptionStatus.Text="图层数量已满。";return;}
            double start=Math.Min(cursor,source.Duration-.1),end=Math.Min(source.Duration,start+2.5);
            var row=new CaptionBook.Cue{Text="新字幕",End=end-start};
            if(cueLayer?.Book==null)CreateTrack(new CaptionBook{Lines=new[]{row}},start,end);
            else{
                var next=cueLayer.Book.Copy();
                double origin=Math.Min(start,cueLayer.Start);
                foreach(var c in next.Lines){c.Start+=cueLayer.Start-origin;c.End+=cueLayer.Start-origin;}
                row.Start=start-origin;row.End=end-origin;
                next.Lines=next.Lines.Concat(new[]{row}).OrderBy(c=>c.Start).ToArray();
                if(next.Lines.Length>5000){CaptionStatus.Text="字幕数量已满。";return;}
                ReplaceBook(next,Array.IndexOf(next.Lines,row),origin,cueLayer.End>0?Math.Max(end,cueLayer.End):0);
            }
            CueText.Focus();CueText.SelectAll();
        }
        void DeleteCue(object sender,RoutedEventArgs e){
            if(cueLayer?.Book==null)return;
            Checkpoint();
            if(cueLayer.Book.Lines.Length==1){RemoveLayer(cueLayer);Checkpoint();return;}
            var book=cueLayer.Book.Copy();
            book.Lines=book.Lines.Where((_,i)=>i!=cueIndex).ToArray();
            ReplaceBook(book,cueIndex);FocusCue(false);
        }
        void SaveCorrections(object sender,RoutedEventArgs e){
            try{
                CaptionBook.DictionaryRule(CorrectionText.Text);
                Directory.CreateDirectory(Path.GetDirectoryName(CorrectionsFile)!);
                File.WriteAllText(CorrectionsFile,CorrectionText.Text);
                CaptionStatus.Text="词库已保存到本机。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }
        void ReplaceWords(object sender,RoutedEventArgs e){
            if(!CommitOpenCue())return;
            if(cueLayer?.Book==null){CaptionStatus.Text="先选一条可编辑字幕轨。";return;}
            try{
                var next=cueLayer.Book.Copy();
                var correct=CaptionBook.DictionaryRule(CorrectionText.Text);
                int count=0;
                foreach(var c in next.Lines){
                    var after=correct(c.Text);if(after!=c.Text)count++;c.Text=after;
                }
                ReplaceBook(next,cueIndex);CaptionStatus.Text="词库已修正 "+count+" 句。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }

        void CheckOcclusion(){
            if(cueLayer?.Book==null||cueIndex<0||cueDirty)return;
            var layer=cueLayer;var book=layer.Book;
            var c=book.Lines[cueIndex];
            double a=layer.Start+c.Start,b=layer.Start+c.End;
            double aspect=Math.Max(.1,Layers.Aspect),x=.5+layer.X,y=1-84d/1080+layer.Y;
            var rows=c.Text.Split('\n');
            double h=book.Size/1080d;
            double w=(rows.Max(s=>s.Length)+(book.Names&&c.Speaker.Length>0?c.Speaker.Length+2:0))*h/aspect;
            double top=y-h*1.2*rows.Sum(s=>Math.Max(1,Math.Ceiling(s.Length*h/aspect/.94)));
            var warnings=new List<string>();
            if((layer.End>0&&b>layer.End+.001)||b>source.Duration+.001)warnings.Add("末尾超出显示范围");
            if(top<0||y>1||Math.Abs(layer.X)+Math.Min(.94,w)/2>.5)warnings.Add("字幕可能超出画面");
            if(book.Lines.Any(row=>row!=c&&row.Start<c.End&&row.End>c.Start))warnings.Add("与另一句时间重叠");
            if(WithComments.IsChecked==true&&ComposedChat&&top<ChatArea.Value/100)warnings.Add("可能压到弹幕");
            foreach(var other in LayerList.Items.Cast<ClipLayer>()){
                if(layer==other||other.Zoom||other.Sound||other.Start>=b||other.End>0&&other.End<=a)continue;
                if(other.Caption){
                    if(Math.Abs(layer.Y-other.Y)<.09&&(other.Book==null||other.Book.Lines.Any(r=>other.Start+r.Start<b&&other.Start+r.End>a)))
                        warnings.Add("附近有其他字幕");
                    continue;
                }
                var t=(Math.Max(a,other.Start)+Math.Min(b,other.End>0?other.End:b))/2;
                if(other.AtX(t)<x+w/2&&other.AtX(t)+other.Width>x-w/2&&other.AtY(t)<y&&
                    other.AtY(t)+other.Width*aspect/other.Aspect>top)warnings.Add("可能挡住贴图");
            }
            CueWarning.Text=string.Join(" · ",warnings.Distinct());
        }

        async void TranscribeRange(object sender,RoutedEventArgs e){
            if(captionJob!=null){captionJob.Cancel();return;}
            if(editSession==null||exporting||projectBusy||!CommitOpenCue())return;
            if(LayerList.Items.Count>=200){CaptionStatus.Text="图层数量已满。";return;}
            if(!ValidRange()){CaptionStatus.Text="请先选一段至少 0.5 秒的视频。";return;}
            var session=editSession;var rev=revision;
            var input=source;var server=_playbackServer;
            double from=left,until=right;
            bool identify=DetectVoices.IsChecked==true;
            bool review=ReviewSpeech.IsChecked==true;
            string rules=CorrectionText.Text;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            captionJob=job;Transcribe.Content="取消识别";
            CaptionStatus.Text="正在本机识别，可继续剪辑…";
            bool Current()=>editSession==session&&revision==rev&&captionJob==job;
            IProgress<int> progress=new Progress<int>(value=>{if(Current())CaptionStatus.Text=value<0?"正在按声音分组…":"正在本机识别 "+value+"%";});
            try{
                var book=await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{
                        return CaptionBook.RecognizeWithReview(clip.Path,from,until,rules,identify,job.Token,(a,b)=>progress.Report(a*100/b),review,()=>progress.Report(-1));
                    }finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },job.Token);
                job.Token.ThrowIfCancellationRequested();
                if(!Current()||!CommitOpenCue())return;
                var message="识别到 "+book.Lines.Length+" 句，请核对文字和时间。"+
                    (book.Lines.Any(c=>c.Alternative.Length>0)?"标有 [复听] 的句子可对照候选。":"")+
                    book.VoiceStatus;
                bool focus=CaptionPane.Visibility==Visibility.Visible;
                CreateTrack(book,from,until,focus:focus);
                if(focus)CaptionStatus.Text=message;
                else ClipHint.Text=message+"请选中「对话字幕」编辑。";
            }catch(OperationCanceledException){if(Current())CaptionStatus.Text="已取消，原字幕保留。";}
            catch(Exception ex){if(Current())ClipHint.Text=CaptionStatus.Text=job.IsCancellationRequested?"已取消识别。":ex.Message;}
            finally{if(captionJob==job){captionJob=null;Transcribe.Content="识别选段";}}
        }

        ClipLayer[] OutputLayers(){
            var layers=Layers.Snapshot();
            var options=new ClipLayer{FileName=":mix:",OriginalGain=OriginalVolume.Value/100,OriginalDelayMs=originalDelayMs,Vertical=Portrait.IsChecked==true,SpeechBoost=BoostSpeech.IsChecked==true,LevelMix=LevelAudio.IsChecked==true};
            return options.Processing?layers.Concat(new[]{options}).ToArray():layers;
        }
        CancellationTokenSource? audioSample;
        void StopAudioSample()=>audioSample?.Cancel();
        void AudioChange(object sender,RoutedEventArgs e){StopAudioSample();Checkpoint();}
        static async Task MakeSample(string path,string wav,double start,double end,ClipLayer[] layers,CancellationToken ct){
            var original=MediaProbe.Probe(path);
            if(string.IsNullOrEmpty(original?.AudioCodec)&&!layers.Any(l=>l.Sound&&l.Start<end&&l.Limit>start))
                throw new InvalidOperationException("这段没有音轨。");
            var args=new List<string>{"-nostdin","-v","error","-n","-ss",ClipLayer.N(start),"-t",ClipLayer.N(end-start),"-i",path};
            var graph=new StringBuilder();int input=0;
            ClipLayer.Mix(graph,args,ref input,layers,original,start,end,"");
            args.AddRange(new[]{"-filter_complex",graph.ToString().TrimStart(';'),"-map","[mixed]","-t",ClipLayer.N(end-start),
                "-ar","48000","-ac","2","-c:a","pcm_s16le",wav});
            await Cli.Wrap(VideoCompressService.FfmpegPath).WithArguments(args).ExecuteBufferedAsync(ct).ConfigureAwait(false);
        }
        async void ListenMix(object sender,RoutedEventArgs e){
            if(audioSample!=null){StopAudioSample();return;}
            if(editSession==null||exporting||projectBusy||!ValidRange())return;
            if(editVolume==0){ClipHint.Text="预览已静音，请先调高音量。";return;}
            var input=source;var layers=OutputLayers();
            double a=left,b=Math.Min(right,left+10);
            var wav=Path.Combine(Path.GetTempPath(),"kirakira-"+Guid.NewGuid().ToString("N")+".wav");
            var player=new System.Windows.Media.MediaPlayer();
            using var job=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            audioSample=job;MixListen.Content="停止试听";
            try{
                previewPlayer?.SetPause(true);StopSounds();
                await Task.Run(()=>MakeSample(input.Path,wav,a,b,layers,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();
                player.Open(new Uri(wav));player.Volume=editVolume/100d;player.Play();
                await Task.Delay(TimeSpan.FromSeconds(b-a+.35),job.Token);
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!job.IsCancellationRequested)ClipHint.Text="试听失败，"+ex.Message;}
            finally{
                player.Close();
                if(audioSample==job){audioSample=null;MixListen.Content="试听前 10 秒";}
                try{File.Delete(wav);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
}
