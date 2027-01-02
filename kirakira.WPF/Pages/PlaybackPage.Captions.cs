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
        string CorrectionsFile=>Path.Combine(WorkingLibrary,"clip-dictionary.txt");

        void OpenCaptions(object sender,RoutedEventArgs e){
            if(exporting||editSession==null||source.Duration<=0){ClipHint.Text="请先打开视频。";return;}
            IndicateStep("text");OptionsScroll.Visibility=Visibility.Collapsed;
            CaptionPane.Visibility=Visibility.Visible;hideInspector=false;LayoutEditor();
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
            if(CommitOpenCue()){HideCaptionPane();IndicateStep("range");}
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
        void CutDialogue(object sender,RoutedEventArgs e){
            if(exporting||!CommitOpenCue()||cueLayer?.Book==null)return;
            var book=cueLayer.Book;
            var list=new ListBox{MaxHeight=335,SelectionMode=SelectionMode.Extended,Style=(Style)Clips.FindResource("EditList")};
            for(int i=0;i<book.Lines.Length;i++){
                var row=book.Lines[i];
                list.Items.Add(new ListBoxItem{Content=FineTime(cueLayer.Start+row.Start)+"   "+row,Tag=i,ToolTip=row.Text});
            }
            list.SelectedIndex=cueIndex;list.ScrollIntoView(list.SelectedItem);
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text="按住 Ctrl 多选，按住 Shift 连选。相邻台词会合成一段。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)});
            panel.Children.Add(list);
            if(!EditorDialog("按台词剪辑",panel,"加入片段")||list.SelectedItems.Count==0)return;
            var ranges=new List<Segment>();
            double limit=cueLayer.End>0?Math.Min(cueLayer.End,source.Duration):source.Duration;
            foreach(int i in list.SelectedItems.Cast<ListBoxItem>().Select(x=>(int)x.Tag).OrderBy(x=>x)){
                var row=book.Lines[i];
                double a=cueLayer.Start+row.Start,b=Math.Min(limit,cueLayer.Start+row.End);
                if(b<=a)continue;
                var previous=ranges.LastOrDefault();
                if(previous!=null && a-previous.End<=.2)previous.End=Math.Max(previous.End,b);
                else ranges.Add(new Segment{Start=a,End=b});
            }
            foreach(var r in ranges){
                r.Start=Math.Max(0,r.Start-.1);r.End=Math.Min(limit,Math.Max(r.End+.1,r.Start+.5));
            }
            ranges.RemoveAll(r=>r.End-r.Start<.5||Segments.Items.Cast<Segment>().Any(s=>s.Start==r.Start&&s.End==r.End));
            if(ranges.Count==0||ranges.Count+Segments.Items.Count>500){CaptionStatus.Text="所选台词已添加、太短或超出片段数量上限。";return;}
            AppendRanges(ranges);
            HideCaptionPane();
            ClipHint.Text=$"已按台词加入 {ranges.Count} 段，可微调起止点。";
        }
        void AppendRanges(List<Segment> ranges){
            Checkpoint();Segments.SelectedIndex=-1;
            bool empty=!Segments.HasItems;
            foreach(var r in ranges){
                Segments.Items.Add(r);
                if(editSession!=null)r.UpdateImage(source.Path,editSession.Token);
            }
            if(empty && ranges.Count>1)JoinParts.IsChecked=true;
            UpdateOutput();Checkpoint();
        }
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
                if(layer.Pinned&&(Math.Abs(start-layer.Start-line.Start)>.00001||Math.Abs(end-layer.Start-line.End)>.00001)){
                    CueWarning.Text="字幕时间已锁定，请先解锁。";return false;
                }
                if(line.Text!=CueText.Text.Trim().Replace("\r","")||Math.Abs((end-start)-(line.End-line.Start))>.001)line.GlyphEndsMs=null;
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
            if(original==null&&templateText!=null)ApplyTemplateText(book,templateText);
            var layer=new ClipLayer{FileName=CaptionBook.Id,Book=book,Ass=book.Ass(),X=original?.X??templateText?.X??0,Y=original?.Y??templateText?.Y??0,Width=1,Start=start,End=end};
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
        void RememberCorrection(object sender,RoutedEventArgs e){
            if(cueLayer?.Book==null||cueIndex<0||cueIndex>=cueLayer.Book.Lines.Length)return;
            var old=cueLayer.Book.Lines[cueIndex].Text;
            var after=CueText.Text.Trim().Replace("\r","");
            if(old==after){CueWarning.Text="先在本句中改字，再点「记住改词」。";return;}
            int a=0,b=0,n=Math.Min(old.Length,after.Length);
            while(a<n&&old[a]==after[a])a++;
            while(a+b<n&&old[old.Length-1-b]==after[after.Length-1-b])b++;
            // Keep a little context instead of turning a one-character correction into a global rule.
            if(b>0)b--;
            if(a>0&&n-a-b<2)a--;
            string Fragment(string value)=>value.Substring(a,value.Length-a-b).Replace("\n"," ").Trim();
            var text=new TextBox{Text=Fragment(old)+"="+Fragment(after),MaxLength=161};
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text="请核对「错词=正确写法」，下次识别对白时会自动替换。请避免单字规则。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)});
            panel.Children.Add(text);
            if(!EditorDialog("记住改词",panel,"保存到本机"))return;
            try{
                var parts=text.Text.Split('=');
                if(parts.Length!=2||parts[0].Trim()==parts[1].Trim())throw new InvalidDataException("请填写一条不同的错词和正确写法。");
                var rules=CorrectionText.Text.Replace("\r","").Split('\n')
                    .Where(x=>x.Trim().Length>0&&x.Split('=')[0].Trim()!=parts[0].Trim()).Concat(new[]{text.Text.Trim()});
                var value=string.Join(Environment.NewLine,rules);
                if(value.Length>CorrectionText.MaxLength)throw new InvalidDataException("词库已满，请先整理。");
                CaptionBook.DictionaryRule(value);
                if(!CommitOpenCue())return;
                CorrectionText.Text=value;SaveCorrections(sender,e);
            }catch(Exception ex){CueWarning.Text=ex.Message;}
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
                    var after=correct(c.Text);if(after!=c.Text){count++;c.GlyphEndsMs=null;}c.Text=after;
                }
                ReplaceBook(next,cueIndex);CaptionStatus.Text="词库已修正 "+count+" 句。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }

        sealed class TextPreset{
            public string Name="",Font="Microsoft YaHei",Ink="FFFFFF";
            public int Outline=-1,Style,Size;
            public double X,Y;
            public bool Colors,Names,Highlight;
            public override string ToString()=>Name;
        }
        void CaptionPresets(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||cueLayer?.Book==null||exporting)return;
            var layer=cueLayer;
            var book=layer.Book;
            try{
                var file=Path.Combine(Path.GetDirectoryName(SettingsFile)!,"subtitle-styles.json");
                var list=File.Exists(file)?Newtonsoft.Json.JsonConvert.DeserializeObject<List<TextPreset>>(File.ReadAllText(file)):null;
                list??=new List<TextPreset>();
                var panel=new StackPanel();
                void Add(string label,Control input){
                    panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,7,0,4)});
                    panel.Children.Add(input);
                }
                var pick=new ComboBox{ItemsSource=list};
                var name=new TextBox{MaxLength=32};
                var font=new ComboBox{ItemsSource=System.Windows.Media.Fonts.SystemFontFamilies.Select(f=>f.Source).OrderBy(f=>f).ToArray(),IsEditable=true,Text=book.Font};
                var ink=new TextBox{Text="#"+book.BaseInk,MaxLength=7};
                var outline=new ComboBox{ItemsSource=new[]{"跟随整轨样式"}.Concat(Enumerable.Range(0,11).Select(x=>x.ToString())).ToArray(),SelectedIndex=book.Outline+1};
                Add("从收藏加载",pick);Add("字体",font);Add("默认文字颜色（关闭多人配色可统一颜色）",ink);Add("描边宽度",outline);
                Add("收藏名称（留空只应用，同名会更新）",name);
                var note=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0),Text="同时保留整轨样式、字号、高亮、配色开关与当前位置。"};
                panel.Children.Add(note);
                pick.SelectionChanged+=(_,__)=>{
                    if(pick.SelectedItem is TextPreset p){
                        font.Text=p.Font;ink.Text="#"+p.Ink;outline.SelectedIndex=p.Outline+1;name.Text="";
                        note.Text=p.Size+" 号 · 应用收藏时同时恢复位置和整轨选项，锁定的轨道保持原位。";
                    }
                };
                if(!EditorDialog("字幕样式收藏",panel,"应用")||cueLayer!=layer||layer.Book!=book)return;
                var next=book.Copy();double x=layer.X,y=layer.Y;
                if(pick.SelectedItem is TextPreset old){
                    next.Size=old.Size;next.Style=old.Style;next.Colors=old.Colors;next.Names=old.Names;next.Highlight=old.Highlight;
                    if(!layer.Pinned&&Math.Abs(old.X)<=1&&Math.Abs(old.Y)<=1){x=old.X;y=old.Y;}
                }
                next.Font=font.Text.Trim();next.BaseInk=ink.Text.Trim().TrimStart('#').ToUpperInvariant();next.Outline=outline.SelectedIndex-1;
                next.Validate();
                string key=name.Text.Trim();
                if(key.Length>0){
                    list.RemoveAll(p=>p.Name==key);
                    list.Insert(0,new TextPreset{Name=key,Font=next.Font,Ink=next.BaseInk,Outline=next.Outline,Style=next.Style,Size=next.Size,
                        X=x,Y=y,Colors=next.Colors,Names=next.Names,Highlight=next.Highlight});
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file,Newtonsoft.Json.JsonConvert.SerializeObject(list));
                }
                layer.X=x;layer.Y=y;ReplaceBook(next,cueIndex);
                CaptionStatus.Text=key.Length>0?"已应用并收藏「"+key+"」。":"已应用样式。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }
        async void AvoidLayers(object sender,RoutedEventArgs e){
            if(!CommitOpenCue()||cueLayer?.Book==null||exporting)return;
            var layer=cueLayer;var book=layer.Book;
            if(layer.Pinned){CueWarning.Text="请先解除锁定。";return;}
            double aspect=Math.Max(.1,Layers.Aspect),baseline=1-84d/1080;
            double height=book.Lines.Max(c=>c.Text.Split('\n').Sum(row=>Math.Max(1,Math.Ceiling((row.Length+ (book.Names?c.Speaker.Length+2:0))*book.Size/1080d/aspect/.94))))*book.Size*1.2/1080;
            var blocks=new List<(double top,double bottom)>();
            var note="已知图层";
            if(editingLocal&&!source.Dvr&&editSession!=null&&File.Exists(source.Path)&&book.Lines.Length>0){
                var session=editSession;var token=session.Token;int rev=revision;
                var path=source.Path;var trigger=sender as Button;
                var times=new[]{0,book.Lines.Length/2,book.Lines.Length-1}.Select(i=>layer.Start+(book.Lines[i].Start+book.Lines[i].End)/2).ToArray();
                if(trigger!=null)trigger.IsEnabled=false;
                CaptionStatus.Text="正在本机抽查原画文字…";
                try{
                    blocks.AddRange(await Task.Run(()=>SongCut.ScreenTextBands(path,times,token),token));
                    note="已知图层和抽查到的原画文字";
                }catch(OperationCanceledException){return;}
                catch(Exception ex){logger.Debug(ex,"原画文字抽查不可用");note="已知图层（系统文字识别不可用）";}
                finally{if(trigger!=null)trigger.IsEnabled=true;}
                if(token.IsCancellationRequested||session!=editSession||rev!=revision)return;
                if(cueLayer!=layer||book!=layer.Book||layer.Pinned||exporting){CaptionStatus.Text="编辑已变化，请重新避让。";return;}
                CaptionStatus.Text="本次检查了"+note+"。";
            }
            if(WithComments.IsChecked==true&&ComposedChat)blocks.Add((0,ChatArea.Value/100));
            foreach(var other in LayerList.Items.Cast<ClipLayer>()){
                if(other==layer||other.Sound||other.Zoom||!book.Lines.Any(c=>layer.Start+c.End>other.Start&&(other.End<=0||layer.Start+c.Start<other.End)))continue;
                if(other.Caption)blocks.Add((baseline+other.Y-(other.Book?.Size??54)*2.4/1080,baseline+other.Y));
                else blocks.Add((Math.Min(other.Y,other.ToY??other.Y),Math.Max(other.Y,other.ToY??other.Y)+other.Width*aspect/other.Aspect));
            }
            var positions=Enumerable.Range(0,96).Select(i=>.97-.01*i).Concat(new[]{baseline+layer.Y})
                .Where(y=>y<=.97&&y-height>=.03&&blocks.All(r=>r.top>=y+.02||r.bottom<=y-height-.02))
                .OrderBy(y=>Math.Abs(y-baseline-layer.Y)).ToList();
            if(positions.Count==0){CueWarning.Text="没有整轨都合适的空位，请拖动字幕微调。";return;}
            if(Math.Abs(positions[0]-baseline-layer.Y)<.001){CueWarning.Text="当前位置可用，请检查原画文字。";return;}
            Checkpoint();layer.Y=positions[0]-baseline;Layers.Refresh(layer);Checkpoint();CheckOcclusion();
            CaptionStatus.Text="已避开"+note+"，请回放检查。可撤销。";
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
                if(!other.Included||layer==other||other.Zoom||other.Sound||other.Start>=b||other.End>0&&other.End<=a)continue;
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
                        var words=rules;
                        try{
                            var profile=SpeakerLibrary.InRoom(SongCut.Room(clip.Path));
                            if(profile!=null&&profile.Words.Length>0)words+="\n"+profile.Words;
                        }catch(Exception ex){logger.Debug(ex,"读取主播纠错词失败，保留通用词库");}
                        return CaptionBook.RecognizeWithReview(clip.Path,from,until,words,identify,job.Token,(a,b)=>progress.Report(a*100/b),review,()=>progress.Report(-1));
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
            var layers=ClipLayer.ActiveLayers(Layers.Snapshot());
            var options=new ClipLayer{FileName=":mix:",Channel=SourceChannel.SelectedIndex,Duck=DuckMusic.IsChecked==true,OriginalGain=OriginalVolume.Value/100,OriginalDelayMs=originalDelayMs,Vertical=Portrait.IsChecked==true,Follow=Portrait.IsChecked==true&&FollowPortrait.IsChecked==true,Camera=UsingCamera?cameraPath:null,SpeechBoost=BoostSpeech.IsChecked==true,LevelMix=LevelAudio.IsChecked==true};
            return options.Processing?layers.Concat(new[]{options}).ToArray():layers;
        }
        CancellationTokenSource? audioSample;
        void StopAudioSample()=>audioSample?.Cancel();
        void ChannelChange(object sender,SelectionChangedEventArgs e){
            if(IsLoaded&&editSession!=null)AudioChange(sender,e);
        }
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
