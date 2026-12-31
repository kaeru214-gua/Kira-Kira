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
            PreviewArea.PreviewKeyDown+=WorkspaceKey;
            PreviewArea.Focusable=true;
            PreviewArea.PreviewMouseLeftButtonDown+=(_,__)=>{PreviewArea.Focus();Checkpoint();};
            Clips.PreviewMouseLeftButtonDown+=(_,e)=>{
                Checkpoint();
                if(Track.IsMouseOver)Clips.Focus();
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
        void SwitchTools(object sender,RoutedEventArgs e){ApplyTools();SaveWorkspace();}
        void ApplyTools()
        {
            bool pro=ProMode.IsChecked==true;
            PreviousFrame.Visibility=NextFrame.Visibility=AdvancedTools.Visibility=ZoomRow.Visibility=
                pro?Visibility.Visible:Visibility.Collapsed;
            Guide.Text=pro?"剪辑与导出":"打开视频 → 选取片段 → 导出";
            LiveBookmark.Visibility=editingLocal?Visibility.Collapsed:Visibility.Visible;
            ProxyButton.Visibility=editingLocal?Visibility.Visible:Visibility.Collapsed;
            ExtraTools.Visibility=TimingTools.Visibility=pro?Visibility.Visible:Visibility.Collapsed;
            if(!pro && Layers.EndEditor!=null){
                Layers.EndEditor=null;
                SyncTiming();
                Layers.ShowTime(cursor);
            }
            Layers.Snap=pro && SnapEnabled.IsChecked==true;
            FitTrack();
            RefreshSource.Visibility=editingLocal?Visibility.Collapsed:Visibility.Visible;
            if(pro)RequestWave();else StopWave();
            DrawScale();DrawTrack();UpdateOutput();
        }
        void UpdateOutput()
        {
            int count=Segments.Items.Count;
            BatchTools.Visibility=ProMode.IsChecked==true||count>0?Visibility.Visible:Visibility.Collapsed;
            bool post=SendMode.IsChecked==true;
            UpdateSequenceControls();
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
        void WorkspaceKey(object sender,KeyEventArgs e)
        {
            if(e.Handled||editSession==null||exporting||projectBusy||!Clips.IsVisible||grip!=0||
                Keyboard.FocusedElement is TextBoxBase or PasswordBox || Sessions.IsDropDownOpen || laneItem!=null)return;
            if(Keyboard.Modifiers==ModifierKeys.Control){
                switch(e.Key){
                    case Key.S:SaveProject();break;
                    case Key.Z:UndoClick(sender,e);break;
                    case Key.Y:RedoClick(sender,e);break;
                    default:return;
                }
            }else if(Keyboard.Modifiers==ModifierKeys.None && source.Duration>0){
                if(e.IsRepeat && e.Key!=bindings[4] && e.Key!=bindings[5])return;
                Checkpoint();
                if(Keyboard.FocusedElement is Slider or ComboBox or ListBoxItem && (e.Key==Key.Left||e.Key==Key.Right))return;
                var index=Array.IndexOf(bindings,e.Key);
                if(index<0)return;
                switch(defaultKeys[index]){
                    case Key.Space:TogglePreview(sender,e);break;
                    case Key.I:MarkIn(sender,e);break;
                    case Key.O:MarkOut(sender,e);break;
                    case Key.M:ProMode.IsChecked=true;ApplyTools();BookmarkMoment(sender,e);break;
                    case Key.Left:case Key.Right:
                        if(Keyboard.FocusedElement is Slider or ComboBox or ListBoxItem)return;
                        StepFrame(defaultKeys[index]==Key.Left?PreviousFrame:NextFrame,e);break;
                    default:return;
                }
                Checkpoint();
            }else return;
            e.Handled=true;
        }

        CancellationTokenSource? waveJob;
        int[]? peaks;
        double waveOrigin;
        void StopWave(){
            waveJob?.Cancel();waveJob?.Dispose();waveJob=null;
            peaks=null;Wave.Data=null;
        }
        async void RequestWave()
        {
            if(waveJob!=null||editSession==null||ProMode.IsChecked!=true||stripSpan<=0)return;
            waveJob=CancellationTokenSource.CreateLinkedTokenSource(editSession.Token);
            var token=waveJob.Token;
            var path=source.Path;var start=waveOrigin=Math.Max(0,stripOffset-originalDelayMs/1000d);var span=stripSpan;
            try{
                await Task.Delay(420,token);
                var result=await Task.Run(()=>ClipWave.Peaks(path,start,span,2048,token),token);
                if(token.IsCancellationRequested)return;
                peaks=result;PaintWave();
            }
            catch(OperationCanceledException){}
            catch(Exception ex){if(!token.IsCancellationRequested)logger.Debug(ex,"音频波形不可用");}
        }
        void PaintWave()
        {
            if(peaks==null||Track.ActualWidth<2)return;
            var geometry=new StreamGeometry();
            var width=Track.ActualWidth*stripSpan/SpanSeconds;
            int bars=Math.Max(1,(int)(width/2));
            using(var drawing=geometry.Open()){
                for(int i=0;i<bars;i++){
                    int peak=0;
                    for(int j=i*peaks.Length/bars;j<Math.Max(i*peaks.Length/bars+1,(i+1)*peaks.Length/bars);j++)
                        peak=Math.Max(peak,peaks[j]);
                    var center=(TrackHost.Height+31)/2;
                    double x=(i+.5)*width/bars, height=Math.Max(.55,(center-59)*Math.Sqrt(peak/32768d));
                    drawing.BeginFigure(new Point(x,center-height),false,false);
                    drawing.LineTo(new Point(x,center+height),true,false);
                }
            }
            geometry.Freeze();Wave.Data=geometry;
            Canvas.SetLeft(Wave,Track.ActualWidth*(waveOrigin+originalDelayMs/1000d-Pan.Value)/SpanSeconds);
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
            string summary=$"账号  {account.Username}（{account.Uid}）\n标题  {options.Title}\n转载来源  {options.Source}\n标签  {options.Tags}\n"+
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
