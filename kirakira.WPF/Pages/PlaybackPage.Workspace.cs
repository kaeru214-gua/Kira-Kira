#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        double? sideWidth,libraryWidth;
        void InitializeWorkspace()
        {
            Clips.PreviewKeyDown+=WorkspaceKey;
            foreach(var list in new[]{Segments,LayerList,CueList,Library}){
                list.PreviewMouseRightButtonDown+=(_,evt)=>{
                    var origin=evt.OriginalSource as DependencyObject;
                    if(origin==null||ItemsControl.ContainerFromElement(list,origin) is not ListBoxItem row)return;
                    if(exporting||projectBusy||!CommitOpenCue())return;
                    row.IsSelected=true;
                    if(!row.IsSelected)return;
                    var expected=list.SelectedItem;
                    var menu=new ContextMenu{PlacementTarget=row};
                    void Add(string label,Action action,bool enabled=true){
                        var opt=new MenuItem{Header=label,IsEnabled=enabled};
                        opt.Click+=(_,__)=>{if(!exporting&&!projectBusy&&list.SelectedItem==expected)action();};
                        menu.Items.Add(opt);
                    }
                    var e=new RoutedEventArgs();
                    if(list==Segments){
                        int i=list.SelectedIndex;
                        Add("向前移动",()=>OrderSegment(i,i-1),i>0);
                        Add("向后移动",()=>OrderSegment(i,i+1),i+1<list.Items.Count);
                        Add("批量整理…",BatchSegments);
                        Add("移除片段",()=>RemoveClip(this,e));
                    }else if(list==LayerList&&expected is ClipLayer l){
                        Add(l.Pinned?"解锁位置":"锁定位置",()=>PinClick(this,e));
                        if(!l.Mask)Add(l.Hidden?"显示并参与导出":"隐藏并排除导出",()=>ToggleLayer(this,e),!l.Pinned);
                        if(!l.Mask&&!l.Sound&&!l.Zoom&&!l.Caption){
                            Add("复制贴纸运动",()=>CopyMotion(l),l.PathX==null);
                            Add("套用贴纸运动",()=>ApplyMotion(l),motionSource!=null&&!l.Pinned&&l.PathX==null);
                        }
                        if(l.Sound)Add(l.Gain>0?"静音":"恢复声音",()=>MuteClick(this,e));
                        if(!l.Mask&&!l.Caption&&!l.Sound&&!l.Zoom)Add("编辑贴纸关键帧",()=>EditKey(this,e),!l.Pinned);
                        if(l.Book!=null)Add("编辑对白",()=>OpenCaptions(this,e));
                        Add("移除图层",()=>RemoveLayer(l),!l.Pinned);
                    }else if(list==CueList){
                        Add("试听",()=>ListenCue(this,e));Add("按台词剪辑",()=>CutDialogue(this,e));
                        Add("删除本句",()=>DeleteCue(this,e));
                    }else if(expected is Asset asset){
                        Add("添加到画面",()=>PlaceAsset(asset,null));
                        Add("移出素材库",()=>ForgetAsset(asset));
                    }
                    if(menu.Items.Count>0){menu.IsOpen=true;evt.Handled=true;}
                };
            }
            PreviewArea.PreviewKeyDown+=WorkspaceKey;
            PreviewArea.Focusable=true;
            PreviewArea.PreviewMouseLeftButtonDown+=(_,__)=>{PreviewArea.Focus();Checkpoint();};
            Clips.PreviewMouseLeftButtonDown+=(_,e)=>{
                Checkpoint();
                if(Track.IsMouseOver){Clips.Focus();IndicateStep("range");}
            };
            projectTimer.Tick+=(_,__)=>ProjectTick();
            UndoEdit.IsEnabled=RedoEdit.IsEnabled=false;
            LoadWorkspace();
            ApplyTools();
        }

        void ResizeSide(object sender,DragDeltaEventArgs e)
        {
            if(((Thumb)sender).Tag as string=="left")
                libraryWidth=Math.Max(156,Math.Min(400,LayerBar.Width+e.HorizontalChange));
            else sideWidth=Math.Max(220,Math.Min(500,DetailWidth.Width.Value-e.HorizontalChange));
            LayoutEditor();
        }
        void IndicateStep(string key){
            if(RangeActions!=null){
                bool basic=ProMode.IsChecked!=true,ready=source.Duration>0;
                RangeActions.Visibility=!basic||ready&&key!="save"?Visibility.Visible:Visibility.Collapsed;
                DestinationMode.Visibility=!basic||ready&&(key=="save"||SendMode.IsChecked==true)?Visibility.Visible:Visibility.Collapsed;
                if(basic&&key=="save")OptionalOutput.IsExpanded=false;
            }
            foreach(Button b in QuickSteps.Children){
                bool chosen=(string)b.Tag==key;
                b.Style=(Style)b.FindResource(chosen?"MacAccentButtonStyle":"EditButton");
                b.FontWeight=chosen?FontWeights.SemiBold:FontWeights.Normal;
            }
        }
        void GuideStep(object sender,RoutedEventArgs e){
            if(exporting||projectBusy)return;
            var key=(string)((Button)sender).Tag;
            if(CaptionPane.IsVisible){
                if(key=="text"||!CommitOpenCue())return;
                HideCaptionPane();
            }
            if(source.Duration<=0)key="source";
            if(key=="save"||key=="cover"||key=="range"||key=="source"){
                hideInspector=false;LayoutEditor();
            }
            IndicateStep(key);
            switch(key){
                case "source":
                    if(editingLocal&&songEdit==null)ImportVideo(sender,e);
                    else if(Sessions.IsVisible){Sessions.BringIntoView();Sessions.Focus();}
                    else ClipHint.Text="当前片段已载入，可直接选段。";
                    break;
                case "text":OpenCaptions(sender,e);break;
                case "range":StartSec.Focus();StartSec.SelectAll();ClipHint.Text="拖动时间轴两端，或输入起止时间，然后点「预览选段」。";break;
                case "cover":
                    if(SendMode.IsChecked==true){UseClipPlan.BringIntoView();CoverTemplateButton.Focus();}
                    else {ClipHint.Text="这是投稿用的封面模板，仍将导出到本地。";EditClipCover(sender,e);}
                    break;
                case "save":
                    if(ProMode.IsChecked!=true){
                        DestinationMode.BringIntoView();
                        ClipHint.Text="选择本地导出或 B 站投稿，核对后点击下方按钮。";
                        return;
                    }
                    if(SendMode.IsChecked==true){
                        PostFields.BringIntoView();ClipTitle.Focus();
                        ClipHint.Text="请核对投稿账号和文案，再点「核对并投稿」。";
                    }else if(Export.IsEnabled) ExportClips(Export,e);
                    break;
            }
        }
        bool focusedPreview;
        void FocusPreview(object sender,RoutedEventArgs e){
            if(source.Duration>0 || focusedPreview)SetFocusPreview(!focusedPreview);
        }
        void SetFocusPreview(bool enabled){
            focusedPreview=enabled;
            var panels=enabled?Visibility.Collapsed:Visibility.Visible;
            QuickSteps.Visibility=LayerBar.Visibility=LibraryGrip.Visibility=EditorHeader.Visibility=RightGrip.Visibility=TimelineDock.Visibility=EditorSidebar.Visibility=panels;
            ExitFocus.Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
            PreviewDock.Margin=enabled?new Thickness(0):new Thickness(0,56,10,0);
            Grid.SetColumnSpan(PreviewDock,enabled?2:1);
            Grid.SetRowSpan(PreviewDock,enabled?3:2);
            Panel.SetZIndex(PreviewDock,enabled?5:0);
            if(enabled)PreviewArea.Focus();else{LayoutEditor();Clips.Focus();}
        }
        void EditingHelp(object sender,RoutedEventArgs e)=>kirakira.WPF.Controls.TutorialDialog.Topic(this,"新手模式");
        void SwitchTools(object sender,RoutedEventArgs e){if(ProMode.IsChecked!=true)ExactFrames.IsChecked=true;ApplyTools();SaveWorkspace();}
        void ApplyTools()
        {
            bool pro=ProMode.IsChecked==true;
            if(pro||WithComments.IsChecked==true||Portrait.IsChecked==true)OptionalOutput.IsExpanded=true;
            PreviousFrame.Visibility=NextFrame.Visibility=AdvancedTools.Visibility=ZoomRow.Visibility=
                pro?Visibility.Visible:Visibility.Collapsed;
            QuickSteps.Columns=pro?5:3;
            ExactFrames.Visibility=pro?Visibility.Visible:Visibility.Collapsed;
            SpeechEditorButton.Visibility=pro&&songEdit==null?Visibility.Visible:Visibility.Collapsed;
            EasyText.Visibility=songEdit==null?Visibility.Visible:Visibility.Collapsed;
            OptionalSteps.Columns=songEdit==null?2:1;
            OptionalSteps.Visibility=pro?Visibility.Collapsed:Visibility.Visible;
            foreach(Button b in QuickSteps.Children){
                var step=(string)b.Tag;
                b.Visibility=pro||step!="text"&&step!="cover"?Visibility.Visible:Visibility.Collapsed;
                if(step=="save")b.Content=(pro?"5   ":"3   ")+(SendMode.IsChecked==true?"核对投稿":"导出");
            }
            Guide.Text=pro?"剪辑与导出":"快速剪辑";
            IndicateStep(StartEditing.Visibility==Visibility.Visible||source.Duration<=0?"source":CaptionPane.IsVisible?"text":"range");
            OneClick.Visibility=!pro && editingLocal && songEdit==null?Visibility.Visible:Visibility.Collapsed;
            AutoDraft.Visibility=OneClick.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;
            LiveBookmark.Visibility=editingLocal?Visibility.Collapsed:Visibility.Visible;
            ProxyButton.Visibility=editingLocal?Visibility.Visible:Visibility.Collapsed;
            ExtraTools.Visibility=TimingTools.Visibility=pro?Visibility.Visible:Visibility.Collapsed;
            if(!pro && Layers.EndEditor!=null){
                Layers.EndEditor=null;
                SyncTiming();
                Layers.ShowTime(cursor);
            }
            Layers.Snap=pro && SnapEnabled.IsChecked==true;
            LayoutEditor();
            RefreshSource.Visibility=editingLocal?Visibility.Collapsed:Visibility.Visible;
            if(pro)RequestWave();else StopWave();
            DrawScale();DrawTrack();UpdateOutput();
        }
        void UpdateOutput()
        {
            int count=Segments.Items.Count;
            BatchTools.Visibility=ProMode.IsChecked==true||count>0?Visibility.Visible:Visibility.Collapsed;
            bool post=SendMode.IsChecked==true;
            if(QuickSteps!=null)foreach(Button b in QuickSteps.Children){
                if((string)b.Tag=="save")b.Content=(ProMode.IsChecked==true?"5   ":"3   ")+(post?"核对投稿":ProMode.IsChecked==true?"导出":"导出 / 投稿");
                if((string)b.Tag!="source")b.IsEnabled=source.Duration>0;
            }
            UpdateSequenceControls();
            if(ProMode.IsChecked!=true&&source.Duration>0&&ClipOptions.IsEnabled&&!exporting&&CaptionPane.Visibility!=Visibility.Visible){
                Guide.Text=post?"下一步 · 核对投稿":count>0?"下一步 · 预览或导出":!ValidRange()?"下一步 · 调整起止点":"选好后可直接导出";
            }
            var duration=count>0?Segments.Items.Cast<Segment>().Sum(s=>s.End-s.Start):right-left;
            OutputInfo.Text=source.Duration<=0?"请打开视频或选择录播场次":
                (count==0?"当前选段":$"列表 {count} 段")+$"  ·  {duration:0.##} 秒"+
                (count>1?(Joining?"  ·  拼成一条":post?"  ·  合为一个多 P 稿件":"  ·  分别保存"):"")+(Portrait.IsChecked==true?"  ·  竖屏":"");
        }
        void LookBack(object sender,RoutedEventArgs e)
        {
            if(exporting || source.Duration<=0 || cursor<.5){
                ClipHint.Text="请先将播放位置移到要保留的画面末尾。";return;
            }
            Checkpoint();
            Segments.SelectedIndex=-1;
            right=Math.Min(source.Duration,cursor);
            left=Math.Max(0,right-int.Parse((string)((Button)sender).Tag));
            previewPlayer?.SetPause(true);
            rangePlaying=false;
            Bounds();RangeMessage();CenterOn(left);
            if(right>Pan.Value+SpanSeconds)Zoom.Value=0;
            ClipHint.Text=Segments.Items.Count>0?"已回选，点「加入片段」才会加到列表。":"已选中前一段，点「预览选段」检查。";
            Checkpoint();
        }
        readonly System.Windows.Threading.DispatcherTimer shuttle=new(){Interval=TimeSpan.FromMilliseconds(180)};
        int shuttleSpeed;
        void StopShuttle(){
            if(shuttleSpeed==0)return;
            shuttle.Stop();shuttle.Tick-=ShuttleStep;
            if(shuttleSpeed>1)previewPlayer?.SetRate(1f);
            shuttleSpeed=0;
        }
        void ShuttleStep(object? sender,EventArgs e){
            if(previewPlayer==null||exporting||grip!=0||previewPlayer.IsPlaying||cursor<=0||!Clips.IsVisible){StopShuttle();return;}
            double target=Math.Max(0,cursor+.18*shuttleSpeed);
            Seek(target,true);frameHold=true;
        }
        void Shuttle(Key key){
            if(previewPlayer==null||CameraBusy)return;
            int last=shuttleSpeed;StopShuttle();
            if(key==Key.K){previewPlayer.SetPause(true);StopSounds();return;}
            Seek(key==Key.L&&cursor>=source.Duration-.1?0:cursor);
            if(key==Key.J){
                previewPlayer.SetPause(true);StopSounds();
                shuttleSpeed=last<0?Math.Max(-4,last*2):-1;
                shuttle.Tick+=ShuttleStep;shuttle.Start();
            }else{
                shuttleSpeed=last>0?Math.Min(4,last*2):1;
                if(!previewPlayer.IsPlaying)previewPlayer.Play();
                previewPlayer.SetRate(shuttleSpeed);
            }
            ClipHint.Text=(shuttleSpeed<0?"倒看":"快看")+" ×"+Math.Abs(shuttleSpeed)+" · K 暂停，J 倒看，L 正放";
        }
        void WorkspaceKey(object sender,KeyEventArgs e)
        {
            if(e.Handled || Keyboard.FocusedElement is TextBoxBase or PasswordBox)return;
            if(CameraBusy && e.Key==Key.Escape){RestoreCamera(cameraPath);e.Handled=true;return;}
            if(focusedPreview && e.Key==Key.Escape){SetFocusPreview(false);e.Handled=true;return;}
            if(editSession==null||exporting||projectBusy||!Clips.IsVisible||grip!=0||
                Sessions.IsDropDownOpen || laneItem!=null)return;
            if(Keyboard.Modifiers==ModifierKeys.Control){
                switch(e.Key){
                    case Key.K:
                        if(!e.IsRepeat){
                            if(selectedMix!=null)SplitMixHere(sender,e);
                            else SplitAtCursor(sender,e);
                        }
                        break;
                    case Key.S:SaveProject();break;
                    case Key.Z:UndoClick(sender,e);break;
                    case Key.Y:RedoClick(sender,e);break;
                    default:return;
                }
            }else if(Keyboard.Modifiers==ModifierKeys.None && source.Duration>0){
                if(e.IsRepeat && e.Key!=bindings[4] && e.Key!=bindings[5])return;
                var index=Array.IndexOf(bindings,e.Key);
                if(index<0){
                    if(e.Key is Key.J or Key.K or Key.L && Keyboard.FocusedElement is not ComboBox){
                        e.Handled=true;Shuttle(e.Key);
                    }
                    return;
                }
                if(Keyboard.FocusedElement is ComboBox ||
                    (Keyboard.FocusedElement is Slider or ListBoxItem && (e.Key==Key.Left||e.Key==Key.Right||index==4||index==5)))return;
                if(e.Key==Key.Space && Keyboard.FocusedElement is ToggleButton)return;
                if(index==1 || index==2 || index==3)Checkpoint();
                switch(defaultKeys[index]){
                    case Key.Space:TogglePreview(sender,e);break;
                    case Key.I:MarkIn(sender,e);break;
                    case Key.O:MarkOut(sender,e);break;
                    case Key.M:ProMode.IsChecked=true;ApplyTools();BookmarkMoment(sender,e);break;
                    case Key.Left:case Key.Right:
                        StepFrame(defaultKeys[index]==Key.Left?PreviousFrame:NextFrame,e);break;
                    default:return;
                }
                if(index==1 || index==2 || index==3)Checkpoint();
            }else return;
            e.Handled=true;
        }

        bool ShowIssue(FrameworkElement field,string text){
            ClipHint.Text=text;field.BringIntoView();field.Focus();return false;
        }
        bool CheckPost(UserSession? account,UploadOverrides options,bool template,List<Segment> ranges)
        {
            if(string.IsNullOrWhiteSpace(account?.Cookie))return ShowIssue(AccountHint,"请先在「我的」登录 B 站账号。");
            if(ranges.Count==0||ranges.Any(p=>!(p.Start>=0&&p.End<=source.Duration+.000001&&p.End-p.Start>=.499999)))
                return ShowIssue(Segments,"片段时间超出原片，请重新选段。");
            if(!template&&!File.Exists(cover))return ShowIssue(UseClipPlan,"请选择封面或开启自动生成。");
            var tags=(options.Tags??"").Split(new[]{';','；',',','，','、','|','/','\n','\r','\t'})
                .Select(t=>t.Trim()).Where(t=>t.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if(tags.Length==0||tags.Length>10)return ShowIssue(ClipTags,"请填写 1 至 10 个标签，重复项会自动合并。");
            options.Tags=string.Join(",",tags);
            if(ranges.GroupBy(r=>(r.Start,r.End)).Any(g=>g.Count()>1))
                return ShowIssue(Segments,"列表里有完全相同的片段，请先移除重复项。");
            if(AuthorizePost.IsChecked!=true)return ShowIssue(AuthorizePost,"请确认有权转载并公开投稿。");
            return true;
        }
        bool ConfirmPost(UserSession account,UploadOverrides options,bool template,List<Segment> ranges,int saved)
        {
            var lines=ranges.Select((r,i)=>$"{(Joining?"片段":"P")}{i+1}    {FineTime(r.Start)} – {FineTime(r.End)}");
            string summary=$"账号  {account.Username}（{account.Uid}）\n标题  {options.Title}\n转载来源  {options.Source}\n简介  {options.Desc}\n标签  {options.Tags}\n"+
                ReviewDetails(ranges,options)+"封面  "+(template?"导出后预览并确认":"使用已选图片")+"\n\n"+
                (Joining?(FadeParts.IsChecked==true?"拼成 1 P · 淡出淡入":"拼成 1 P · 直接拼接"):$"共 {ranges.Count} P")+$"，合计 {ranges.Sum(r=>r.End-r.Start):0.##} 秒\n"+string.Join("\n",lines)+

                (saved>0?$"\n将核对并复用上次导出的 {saved} 段。":"")+
                (SchedulePost.IsChecked==true?"\n\n确认后先导出，届时自动向 B 站提交这一个稿件。错过时间超过 5 分钟将停止。":"\n\n确认后将导出并向 B 站提交这一个稿件。");
            var review=new StackPanel();
            if(!template && CoverPreview.Source!=null)
                review.Children.Add(new Image{Source=CoverPreview.Source,MaxHeight=128,Margin=new Thickness(0,0,0,12)});
            review.Children.Add(new TextBlock{Text=summary,TextWrapping=TextWrapping.Wrap,LineHeight=24});
            return EditorDialog("核对 B 站投稿",review,SchedulePost.IsChecked==true?"确认定时投稿":"确认投稿");
        }
    }
}
