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
            if(exporting||i<0||j<0||j>=Segments.Items.Count)return;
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
                    ToolTip=title+"   "+FineTime(start)+" – "+FineTime(end)+(index<n?"\n拖中间移动，拖两端调时长。按住 Shift 可暂时关闭吸附。":"")};
                bar.SetResourceReference(Border.BackgroundProperty,selected?"MacAccentBrush":"MacAccentSoftBrush");
                bar.SetResourceReference(Border.BorderBrushProperty,caption?"MacTextSecondaryBrush":"MacAccentBrush");
                Canvas.SetTop(bar,index*LaneHeight);Canvas.SetLeft(bar,x);LaneSurface.Children.Add(bar);
            }
            for(int i=0;i<n;i++){
                var layer=(ClipLayer)LayerList.Items[i];
                Row(i,(layer.Sound?"音频":layer.Zoom?"镜头":layer.Caption?"字幕":layer.ToX!=null?"移动贴纸":"贴纸")+"  ·  "+layer,
                    layer.Start,layer.End>0?layer.End:source.Duration,LayerList.SelectedItem==layer,layer.Caption);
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
            if(!LaneSurface.CaptureMouse())return;
            laneItem=item;laneSoundIn=item.SoundIn;laneX=p.X;laneFrom=item.Start;laneTo=item.End>0?item.End:source.Duration;
            previewPlayer?.SetPause(true);e.Handled=true;
        }
        double Magnet(double time){
            if(!Layers.Snap||(Keyboard.Modifiers&ModifierKeys.Shift)!=0)return time;
            double best=6*SpanSeconds/Math.Max(1,Track.ActualWidth),result=time;
            void Consider(double t){
                double d=Math.Abs(t-time);if(d<best){best=d;result=t;}
            }
            Consider(0);Consider(source.Duration);Consider(cursor);Consider(left);Consider(right);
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
            MotionButton.Content=Layers.EndEditor==item?"完成终点":item.ToX.HasValue?"修改终点":"设置终点";
            StopMotion.Visibility=item.ToX.HasValue?Visibility.Visible:Visibility.Collapsed;
        }
        void SetLayerTime(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item))return;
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
        void EditMotion(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item)||item.Caption||item.Sound||item.Zoom)return;
            previewPlayer?.SetPause(true);
            if(Layers.EndEditor==item){
                Layers.EndEditor=null;Seek(item.Start);CenterOn(item.Start);ClipHint.Text="已记录终点，播放可查看移动效果。";
            }else{
                if(item.End<=0)item.End=source.Duration;
                item.ToX??=item.X;item.ToY??=item.Y;Layers.EndEditor=item;
                var time=Math.Max(item.Start,item.End-.08);Seek(time);CenterOn(time);
                ClipHint.Text="把贴纸拖到结束位置，再点「完成终点」。";
            }
            Layers.ShowTime(cursor);SelectLayer(this,null!);Checkpoint();
        }
        void ClearMotion(object sender,RoutedEventArgs e){
            if(exporting||!(LayerList.SelectedItem is ClipLayer item))return;
            item.ToX=item.ToY=null;Layers.EndEditor=null;Layers.Refresh(item);SelectLayer(this,null!);Checkpoint();
        }
    }
}
