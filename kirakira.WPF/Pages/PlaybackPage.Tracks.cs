#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        bool Joining=>Segments.Items.Count>=2&&JoinParts.IsChecked==true;
        void UpdateSequenceControls(){
            int index=Segments.SelectedIndex,count=Segments.Items.Count;
            SequenceOptions.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
            JoinOptions.Visibility=count>=2?Visibility.Visible:Visibility.Collapsed;
            MoveEarlier.IsEnabled=index>0;
            MoveLater.IsEnabled=index>=0&&index<count-1;
            FadeParts.IsEnabled=Joining;
            if(count<2)JoinParts.IsChecked=FadeParts.IsChecked=false;
            if(!Joining)FadeParts.IsChecked=false;
            if(Joining)ExactFrames.ToolTip="拼接自动使用精确剪切";
            else ExactFrames.ToolTip="开启后按选定时间重新编码，避免关键帧影响切点。";
        }
        void SequenceChanged(object sender,RoutedEventArgs e){
            UpdateOutput();Checkpoint();
            ClipHint.Text=Joining?"按列表从上到下拼接，自动使用精确剪切。":"保留独立片段，本地分别保存，投稿为多 P。";
        }
        void NewSegment(object sender,RoutedEventArgs e){
            Segments.SelectedIndex=-1;
            ClipHint.Text="现在移动起止点不会修改已有片段。选好后点「加入片段」。";
        }
        void MoveSegment(object sender,RoutedEventArgs e){
            int i=Segments.SelectedIndex,j=i+int.Parse((string)((Button)sender).Tag);
            OrderSegment(i,j);
        }
        Point partOrigin;
        Segment? partDrag;
        void PartDown(object sender,MouseButtonEventArgs e){
            partOrigin=e.GetPosition(Segments);
            partDrag=(ItemsControl.ContainerFromElement(Segments,e.OriginalSource as DependencyObject) as ListBoxItem)?.Content as Segment;
        }
        void PartMove(object sender,MouseEventArgs e){
            if(exporting||partDrag==null||e.LeftButton!=MouseButtonState.Pressed)return;
            var delta=e.GetPosition(Segments)-partOrigin;
            if(Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance)return;
            var part=partDrag;partDrag=null;
            DragDrop.DoDragDrop(Segments,new DataObject(typeof(Segment),part),DragDropEffects.Move);
        }
        void PartOver(object sender,DragEventArgs e){
            if(!e.Data.GetDataPresent(typeof(Segment)))return;
            var y=e.GetPosition(Segments).Y;
            if(y<16 || y>Segments.ActualHeight-16){
                var pane=Segments.Template.FindName("PART_ScrollViewer",Segments) as ScrollViewer;
                if(y<16)pane?.LineUp();else pane?.LineDown();
            }
            e.Effects=exporting?DragDropEffects.None:DragDropEffects.Move;e.Handled=true;
        }
        void PartDrop(object sender,DragEventArgs e){
            if(!e.Data.GetDataPresent(typeof(Segment)) || e.Data.GetData(typeof(Segment)) is not Segment part)return;
            var row=ItemsControl.ContainerFromElement(Segments,e.OriginalSource as DependencyObject) as ListBoxItem;
            if(row!=null)OrderSegment(Segments.Items.IndexOf(part),Segments.ItemContainerGenerator.IndexFromContainer(row));
            e.Handled=true;
        }
        void Ripple(object sender,RoutedEventArgs e){
            if(exporting||!ValidRange()||!CommitOpenCue())return;
            if(Segments.HasItems && Segments.SelectedIndex<0){ClipHint.Text="先选中列表中要剪的片段。";return;}
            if(Segments.HasItems && Segments.Items.Count>1 && !Joining){ClipHint.Text="请先勾选「按列表顺序拼成一条」，避免改变其他片段的导出方式。";return;}
            if(right-left<1.1){ClipHint.Text="片段太短，删除后两端需要各保留至少半秒。";return;}
            var pane=new StackPanel();
            pane.Children.Add(new TextBlock{Text=$"选段 {FineTime(left)} – {FineTime(right)}\n输入原片时间或秒数，删除中间部分，拼接两端。",TextWrapping=TextWrapping.Wrap});
            double mid=cursor>left+.5&&cursor<right-.6?cursor:(left+right)/2;
            TextBox Input(string title,double time){
                pane.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,10,0,4)});
                var box=new TextBox{Text=time.ToString("0.######")};pane.Children.Add(box);return box;
            }
            var start=Input("从这里删",Math.Max(left+.5,mid-.5));
            var end=Input("到这里停",Math.Min(right-.5,mid+.5));
            if(!EditorDialog("删去中段",pane,"删除并拼接"))return;
            if(!Seconds(start.Text,out double a)||!Seconds(end.Text,out double b)||!SplitAround(a,b))
                ClipHint.Text="请检查时间范围，两头各留至少半秒，列表最多 500 段。";
        }
        void SplitAtCursor(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||CameraBusy||editSession==null||!CommitOpenCue()||!ValidRange())return;
            if(Segments.HasItems&&Segments.SelectedIndex<0){
                ClipHint.Text="请先选中列表里的片段，或把新选段加入列表。";return;
            }
            if(!DivideSelection(cursor,cursor,true))
                ClipHint.Text="请把播放头移到选段中间，左右各留至少半秒。列表最多 500 段。";
        }
        bool SplitAround(double a,double b)=>DivideSelection(a,b,false);
        bool DivideSelection(double a,double b,bool split){
            if(exporting||Segments.Items.Count>=500||!(a>=left+.5 && (split?b==a:b>a) && b<=right-.5))return false;
            int index=Segments.SelectedIndex;
            if(index<0 && Segments.HasItems)return false;
            Checkpoint();
            var before=new Segment{Start=left,End=a};
            var after=new Segment{Start=b,End=right};
            bool join=!split||Segments.Items.Count<2||Joining;
            var fade=FadeParts.IsChecked;
            if(split)previewPlayer?.SetPause(true);
            Segments.SelectedIndex=-1;
            if(index>=0)Segments.Items.RemoveAt(index);else index=0;
            Segments.Items.Insert(index,before);Segments.Items.Insert(index+1,after);
            JoinParts.IsChecked=join;FadeParts.IsChecked=fade;
            Segments.SelectedIndex=split?index+1:index;Segments.ScrollIntoView(split?after:before);
            if(editSession!=null){
                before.UpdateImage(source.Path,editSession.Token);
                after.UpdateImage(source.Path,editSession.Token);
            }
            UpdateOutput();Checkpoint();
            ClipHint.Text=split?"已在播放头处切开，选中后半段。Ctrl+Z 撤销。":$"已去掉 {b-a:0.###} 秒，导出时两段自动接上。按 Ctrl+Z 撤销。";
            return true;
        }
        void OrderSegment(int i,int j){
            if(exporting||i==j||i<0||i>=Segments.Items.Count||j<0||j>=Segments.Items.Count)return;
            Checkpoint();
            bool join=Joining,fade=FadeParts.IsChecked==true;
            var seg=Segments.Items[i];
            Segments.Items.RemoveAt(i);Segments.Items.Insert(j,seg);
            JoinParts.IsChecked=join;FadeParts.IsChecked=fade;
            Segments.SelectedIndex=j;Segments.ScrollIntoView(seg);
            UpdateOutput();Checkpoint();
        }

        ClipLayer? laneItem;
        Border? laneHead;
        double laneX,laneFrom,laneTo,laneSoundIn;
        int laneGrip;
        const double LaneHeight=29;
        void LaneSize(object sender,SizeChangedEventArgs e)=>DrawLanes();
        void SnapClick(object sender,RoutedEventArgs e)=>Layers.Snap=SnapEnabled.IsChecked==true;
        void DrawLanes(){
            if(LaneSurface==null||LayerList==null||ProMode==null)return;
            laneHead=null;LaneSurface.Children.Clear();
            int n=LayerList.Items.Count;
            bool comments=WithComments.IsChecked==true;
            bool sc=scTrack.Count>0;
            LaneScroll.Visibility=source.Duration>0&&ProMode.IsChecked==true&&(n>0||comments||sc)?Visibility.Visible:Visibility.Collapsed;
            if(LaneScroll.Visibility!=Visibility.Visible)return;
            LaneScroll.MaxHeight=ActualHeight<640?58:87;
            double width=Track.ActualWidth;
            LaneSurface.Height=(n+(comments?1:0)+(sc?1:0))*LaneHeight;
            if(width<1)return;
            void Row(int index,string title,double start,double end,bool selected,bool caption){
                var bg=new Border{Width=width,Height=26,CornerRadius=new CornerRadius(5)};
                bg.SetResourceReference(Border.BackgroundProperty,"MacHoverBrush");
                Canvas.SetTop(bg,index*LaneHeight);LaneSurface.Children.Add(bg);
                double x=(start-Pan.Value)*width/SpanSeconds;
                double last=(end-Pan.Value)*width/SpanSeconds;
                if(last<=0 || x>=width)return;
                var label=new TextBlock{Text=title,FontSize=12,VerticalAlignment=VerticalAlignment.Center,
                    Margin=new Thickness(8+Math.Max(0,-x),0,8,0),TextTrimming=TextTrimming.CharacterEllipsis};
                label.SetResourceReference(TextBlock.ForegroundProperty,selected?"MacOnAccentBrush":"MacTextPrimaryBrush");
                var bar=new Border{Width=Math.Max(3,last-x),Height=26,CornerRadius=new CornerRadius(5),
                    Child=label,ClipToBounds=true,BorderThickness=new Thickness(3,0,3,0),
                    ToolTip=title+"   "+FineTime(start)+" – "+FineTime(end)+(index<n?"\n拖中间移动，拖两端调时长。按住 Shift 可暂时关闭吸附。"+(((ClipLayer)LayerList.Items[index]).Sound?" 选中后拖上沿圆点调淡入和淡出，太短时请放大时间轴。":""):"")};
                bar.SetResourceReference(Border.BackgroundProperty,selected?"MacAccentBrush":"MacAccentSoftBrush");
                bar.SetResourceReference(Border.BorderBrushProperty,caption?"MacTextSecondaryBrush":"MacAccentBrush");
                Canvas.SetTop(bar,index*LaneHeight);Canvas.SetLeft(bar,x);LaneSurface.Children.Add(bar);
            }
            for(int i=0;i<n;i++){
                var layer=(ClipLayer)LayerList.Items[i];
                Row(i,(layer.Pinned?"已锁 · ":"")+(layer.Sound&&layer.Gain==0?"静音":layer.Sound?"音频":layer.VideoOverlay?"画中画":layer.Zoom?"镜头":layer.Mask?"遮挡":layer.Caption?"字幕":layer.ToX!=null?"移动贴纸":"贴纸")+"  ·  "+layer,
                    layer.Start,layer.End>0?layer.End:source.Duration,LayerList.SelectedItem==layer,layer.Caption);
                if(!layer.Sound||layer.Pinned||LayerList.SelectedItem!=layer)continue;
                double scale=width/SpanSeconds;
                double head=(layer.Start-Pan.Value)*scale,tail=(layer.Limit-Pan.Value)*scale;
                if(tail-head<30)continue;
                void Handle(bool exit){
                    double seconds=layer.Soften?(exit?layer.OutRamp:layer.Ramp):0;
                    double point=exit?tail-Math.Max(6,seconds*scale):head+Math.Max(6,seconds*scale);
                    var line=new System.Windows.Shapes.Line{X1=exit?tail:head,X2=point,Y1=i*LaneHeight+24,Y2=i*LaneHeight+6,StrokeThickness=1.5,IsHitTestVisible=false};
                    line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"MacOnAccentBrush");
                    LaneSurface.Children.Add(line);
                    var dot=new Border{Width=11,Height=11,CornerRadius=new CornerRadius(6),IsHitTestVisible=false};
                    dot.SetResourceReference(Border.BackgroundProperty,"MacOnAccentBrush");
                    Canvas.SetTop(dot,i*LaneHeight);Canvas.SetLeft(dot,point-5.5);LaneSurface.Children.Add(dot);
                }
                Handle(false);Handle(true);
            }
            if(comments)Row(n,"弹幕  ·  跟随原视频",0,source.Duration,false,true);
            if(sc)PaintScLane(n+(comments?1:0),width);
            laneHead=new Border{Width=1.5,Height=LaneSurface.Height,IsHitTestVisible=false};
            laneHead.SetResourceReference(Border.BackgroundProperty,"MacTextPrimaryBrush");
            Canvas.SetLeft(laneHead,(cursor-Pan.Value)*width/SpanSeconds);LaneSurface.Children.Add(laneHead);
        }
        int LaneHit(Point p,out ClipLayer? layer){
            layer=null;
            int i=(int)Math.Floor(p.Y/LaneHeight);
            if(i<0||i>=LayerList.Items.Count)return 0;
            var data=(ClipLayer)LayerList.Items[i];
            double scale=Track.ActualWidth/SpanSeconds;
            double a=(data.Start-Pan.Value)*scale,b=((data.End>0?data.End:source.Duration)-Pan.Value)*scale;
            if(p.X<a-2||p.X>b+2)return 0;
            layer=data;
            if(data.Sound&&!data.Pinned&&LayerList.SelectedItem==data&&p.Y-i*LaneHeight<=12&&b-a>=30){
                double f=a+Math.Max(6,data.Soften?data.Ramp*scale:0);
                double t=b-Math.Max(6,data.Soften?data.OutRamp*scale:0);
                if(Math.Min(Math.Abs(p.X-f),Math.Abs(p.X-t))<=7)return p.X<(f+t)/2?4:5;
            }
            double edge=Math.Min(9,(b-a)/3);
            return p.X<=a+edge?1:p.X>=b-edge?2:3;
        }
        void LaneDown(object sender,MouseButtonEventArgs e){
            if(exporting||source.Duration<=0)return;
            if(e.OriginalSource is Border {Tag:ClipMessage message}){Locate(message);e.Handled=true;return;}
            var p=e.GetPosition(LaneSurface);
            laneGrip=LaneHit(p,out var item);
            if(item==null||!CommitOpenCue())return;
            Checkpoint();LayerList.SelectedItem=item;
            if(item.Pinned){ClipHint.Text="已锁定位置。需要调整时，请先解锁。";return;}
            if(!LaneSurface.CaptureMouse())return;
            if(laneGrip>=4)StopAudioSample();
            laneItem=item;laneSoundIn=item.SoundIn;laneX=p.X;laneFrom=item.Start;laneTo=item.End>0?item.End:source.Duration;
            previewPlayer?.SetPause(true);e.Handled=true;
        }
        double Magnet(double time,bool trim=false){
            if(!Layers.Snap||(Keyboard.Modifiers&ModifierKeys.Shift)!=0)return time;
            double best=6*SpanSeconds/Math.Max(1,Track.ActualWidth),result=time;
            void Consider(double t){
                double d=Math.Abs(t-time);if(d<best){best=d;result=t;}
            }
            Consider(0);Consider(source.Duration);
            foreach(double at in beatTimes)Consider(at);
            if(trim){Consider(dragHead);if(grip!=1)Consider(left);if(grip!=2)Consider(right);}
            else{Consider(cursor);Consider(left);Consider(right);}
            foreach(ClipLayer part in LayerList.Items){
                if(part==laneItem||part.Book==null)continue;
                foreach(var cue in part.Book.Lines){
                    if(part.End>0&&part.Start+cue.Start>=part.End)continue;
                    Consider(part.Start+cue.Start);
                    if(part.End<=0||part.Start+cue.End<=part.End)Consider(part.Start+cue.End);
                }
            }
            foreach(ClipLayer item in LayerList.Items)if(item!=laneItem){Consider(item.Start);Consider(item.End);}
            foreach(Segment part in Segments.Items){Consider(part.Start);Consider(part.End);}
            return result;
        }
        void LaneMove(object sender,MouseEventArgs e){
            var p=e.GetPosition(LaneSurface);
            if(laneItem==null){
                var mode=LaneHit(p,out _);
                LaneSurface.Cursor=mode==0?Cursors.Arrow:mode==3?Cursors.SizeAll:Cursors.SizeWE;
                return;
            }
            double delta=(p.X-laneX)*SpanSeconds/Math.Max(1,Track.ActualWidth);
            if(Math.Abs(p.X-laneX)<1)return;
            double length=laneTo-laneFrom;
            double min=Math.Min(.1,length);
            if(laneGrip==4||laneGrip==5){
                double point=Pan.Value+p.X*SpanSeconds/Math.Max(1,Track.ActualWidth);
                bool exit=laneGrip==5;
                laneItem.DragRamp(exit,exit?laneTo-point:point-laneFrom);
                SyncExtras(laneItem);DrawLanes();
                LayerTip.Text=$"淡入 {laneItem.Ramp:0.##} 秒 · 淡出 {laneItem.OutRamp:0.##} 秒";
                e.Handled=true;return;
            }
            if(laneGrip==1){
                double target=Math.Max(0,Math.Min(laneTo-min,Magnet(laneFrom+delta)));
                if(laneItem.Sound)laneItem.TrimSoundStart(laneFrom,laneSoundIn,target);
                else laneItem.Start=target;
            }
            else if(laneGrip==2)laneItem.End=Math.Min(source.Duration,Math.Max(laneFrom+min,Magnet(laneTo+delta)));
            else{
                double a=Magnet(laneFrom+delta),b=Magnet(laneTo+delta);
                if(a==laneFrom+delta&&b!=laneTo+delta)a=b-length;
                laneItem.Start=Math.Max(0,Math.Min(source.Duration-length,a));
                laneItem.End=Math.Min(source.Duration,laneItem.Start+length);
            }
            if(laneItem.Sound)laneItem.End=laneItem.Limit;
            SyncTiming();DrawLanes();
            LayerTip.Text=FineTime(laneItem.Start)+" – "+FineTime(laneItem.End>0?laneItem.End:source.Duration);
            e.Handled=true;
        }
        void LaneUp(object sender,MouseButtonEventArgs e){if(laneItem!=null){LaneSurface.ReleaseMouseCapture();e.Handled=true;}}
        void LaneReleased(object sender,MouseEventArgs e){
            var item=laneItem;laneItem=null;
            if(item==null || !LayerList.Items.Contains(item))return;
            Layers.Refresh(item);SelectLayer(this,null!);Checkpoint();
        }
        void SyncTiming(){
            if(!(LayerList.SelectedItem is ClipLayer item))return;
            LayerFrom.Text=ClipLayer.N(item.Start);LayerUntil.Text=item.End>0?ClipLayer.N(item.End):"";
            SyncExtras(item);
            MotionTools.Visibility=item.Caption||item.Sound||item.Zoom?Visibility.Collapsed:Visibility.Visible;
            KeyButton.Visibility=item.Mask||item.Caption?Visibility.Collapsed:Visibility.Visible;
            KeyButton.Content=item.Motion.Length==0?"添加关键帧":$"关键帧 · {item.Motion.Length}";
            TransformButton.Visibility=item.Mask?Visibility.Collapsed:Visibility.Visible;
            MotionButton.Content=Layers.EndEditor==item?"完成终点":item.ToX.HasValue?"修改终点":"设置终点";
            StopMotion.Visibility=item.ToX.HasValue?Visibility.Visible:Visibility.Collapsed;
        }
        void SetLayerTime(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item)||item.Pinned)return;
            double b=0;
            if(!Seconds(LayerFrom.Text,out var a)||(!string.IsNullOrWhiteSpace(LayerUntil.Text)&&
                (!Seconds(LayerUntil.Text,out b)||b<=0))||(b==0?source.Duration:b)-a<.099999||b>source.Duration+.000001){
                ClipHint.Text="图层需在原视频内，结束至少比开始晚 0.1 秒。";return;
            }
            if(!CommitOpenCue())return;
            if(item.Sound){
                if(!Seconds(SoundInBox.Text,out var offset)||offset<0||offset>item.SoundLength-.099999){
                    ClipHint.Text="音频起点超出文件范围，请至少保留 0.1 秒。";return;
                }
                StopAudioSample();item.SoundIn=offset;
            }
            item.Start=a;item.End=b==0 && (item.ToX.HasValue||item.Zoom||item.Sound)?source.Duration:Math.Min(b,source.Duration);
            if(item.Sound)item.End=item.Limit;
            Layers.Refresh(item);SelectLayer(this,null!);Checkpoint();
            ClipHint.Text=item.Caption?"字幕从新的开始时间计时。":"已更新显示时间。";
        }
        System.Threading.CancellationTokenSource? trackingJob;
        async void FollowTarget(object sender,RoutedEventArgs e){
            if(trackingJob!=null){trackingJob.Cancel();return;}
            if(exporting||editSession==null||projectBusy||LayerList.SelectedItem is not ClipLayer item||item.Pinned||item.Caption||item.Sound||item.Zoom)return;
            if(item.Motion.Length>0){ClipHint.Text="请先取消手动移动，再进行画面跟踪。";return;}
            if(!editingLocal||source.Dvr||LayerList.Items.Cast<ClipLayer>().Any(l=>l.Zoom)){
                ClipHint.Text="跟踪需要本地视频和未放大的原画。";return;
            }
            var copy=item.Copy();string path=source.Path;
            double aspect=Layers.Aspect;int rev=revision;
            var button=(Button)sender;
            using var job=System.Threading.CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            trackingJob=job;button.Content="取消跟踪";previewPlayer?.SetPause(true);
            try{
                var route=await System.Threading.Tasks.Task.Run(()=>ClipSync.Follow(path,copy,aspect,job.Token),job.Token);
                job.Token.ThrowIfCancellationRequested();
                if(exporting||projectBusy||revision!=rev||LayerList.SelectedItem!=item||item.Pinned||item.Start!=copy.Start||
                    item.End!=copy.End||item.X!=copy.X||item.Y!=copy.Y||item.Width!=copy.Width||item.PathX!=copy.PathX||
                    item.ToX!=copy.ToX||item.ToY!=copy.ToY){ClipHint.Text="图层已变动，未应用跟踪结果。";return;}
                Checkpoint();Layers.EndEditor=null;
                item.PathX=route.x;item.PathY=route.y;item.ToX=route.x.Last();item.ToY=route.y.Last();
                Layers.Refresh(item);SelectLayer(this,null!);Seek(item.Start);Checkpoint();
                ClipHint.Text="已按画面纹理跟踪，请回放核对。目标被挡或快速移动时可能偏离。";
            }catch(Exception ex){ClipHint.Text=job.IsCancellationRequested?"已取消跟踪。":ex.Message;}
            finally{trackingJob=null;button.Content="跟踪目标";}
        }
        void EditMotion(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item)||item.Pinned||item.Caption||item.Sound||item.Zoom)return;
            previewPlayer?.SetPause(true);
            if(Layers.EndEditor==item){
                Layers.EndEditor=null;Seek(item.Start);CenterOn(item.Start);ClipHint.Text="已记录终点，播放可查看移动效果。";
            }else{
                if(item.End<=0)item.End=source.Duration;
                item.PathX=item.PathY=null;item.ToX??=item.X;item.ToY??=item.Y;Layers.EndEditor=item;
                var time=Math.Max(item.Start,item.End-.08);Seek(time);CenterOn(time);
                ClipHint.Text="把贴纸拖到结束位置，再点「完成终点」。";
            }
            Layers.ShowTime(cursor);SelectLayer(this,null!);Checkpoint();
        }
        void ClearMotion(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item))return;
            if(item.Pinned)return;
            item.Motion=System.Array.Empty<ClipLayer.MotionKey>();item.PathX=item.PathY=null;item.EndScale=1;item.Angle=item.EndAngle=0;item.ToX=item.ToY=null;Layers.EndEditor=null;Layers.Refresh(item);SelectLayer(this,null!);Checkpoint();
        }
    }
}
