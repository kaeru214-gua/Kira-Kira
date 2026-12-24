#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;

namespace kirakira.WPF.Pages
{
    public partial class VideoFeedPage
    {
        private Comment? threadRoot, savedTarget;
        private int threadPage, threadEpoch;
        private string savedDraft = "";
        private Comment MakeComment(JToken row, long root = 0)
        {
            var comment = new Comment(row,root) { Detail = root != 0 };
            if (comment.Member == authorId && authorId > 0) comment.IsUploader = Visibility.Visible;
            return comment;
        }

        private void DraftKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            SubmitReply(Post,e);
        }

        private void ResetThread()
        {
            threadEpoch++;
            threadRoot = savedTarget = null;
            savedDraft = "";
            ThreadRows.Items.Clear();
            ThreadHeader.Visibility = ThreadRows.Visibility = MoreThread.Visibility = Visibility.Collapsed;
            SortBar.Visibility = Replies.Visibility = MoreReplies.Visibility = Visibility.Visible;
        }

        private void LeaveThread(object sender,RoutedEventArgs e)
        {
            if (!Draft.IsEnabled) return;
            Draft.Text = savedDraft;
            target = savedTarget;
            TargetLabel.Text = target == null ? "" : "回复 @" + target.Author;
            ResetThread();
            UpdateDraft(this,e);
        }

        private async void ExpandReplies(object sender,RoutedEventArgs e)
        {
            if (viewing == null || sender is not Button { DataContext: Comment row } || !Draft.IsEnabled) return;
            savedDraft = Draft.Text;
            savedTarget = target;
            target = null;
            Draft.Clear();
            TargetLabel.Text = "";
            UpdateDraft(this,e);
            threadRoot = row;
            threadPage = 1;
            threadEpoch++;
            SortBar.Visibility = Replies.Visibility = MoreReplies.Visibility = Visibility.Collapsed;
            ThreadHeader.Visibility = ThreadRows.Visibility = MoreThread.Visibility = Visibility.Visible;
            ThreadRows.Items.Add(row.AsDetail());
            ThreadRows.ScrollIntoView(ThreadRows.Items[0]);
            await FetchThread();
        }
        private async void NextThread(object sender,RoutedEventArgs e) => await FetchThread();
        private async Task FetchThread()
        {
            if (viewing == null || threadRoot == null) return;
            int epoch = threadEpoch;
            var ct = viewing.Token;
            var root = threadRoot;
            MoreThread.IsEnabled = false;
            MoreThread.Content = "正在加载…";
            try
            {
                var data = await Api($"v2/reply/reply?type=1&oid={aid}&root={root.Id}&pn={threadPage}&ps=10",ct);
                if (epoch != threadEpoch || ct.IsCancellationRequested) return;
                var rows = data["replies"] as JArray ?? new JArray();
                foreach (var child in rows) ThreadRows.Items.Add(MakeComment(child,root.Id));
                MoreThread.IsEnabled = rows.Count > 0 && threadPage * 10 < ((int?)data.SelectToken("page.count") ?? root.Count);
                threadPage++;
                MoreThread.Content = MoreThread.IsEnabled ? "加载更多回复" : "已加载全部回复";
            }
            catch
            {
                if (epoch != threadEpoch || ct.IsCancellationRequested) return;
                MoreThread.Content = "加载失败，点击重试";
                MoreThread.IsEnabled = true;
            }
        }

        private void CommentScroll(object sender, ScrollChangedEventArgs e)
        {
            if (e.VerticalChange <= 0 || e.VerticalOffset + e.ViewportHeight < e.ExtentHeight - 90) return;
            if (sender == ThreadRows && threadRoot != null && MoreThread.IsEnabled) NextThread(sender,e);
            else if (sender == Replies && threadRoot == null && MoreReplies.IsEnabled) ReplyClick(sender,e);
        }

        private async void VoteComment(object sender,RoutedEventArgs e)
        {
            if (viewing == null || sender is not Button { DataContext: Comment c } button || c.Voting) return;
            var ct = viewing.Token;
            int type = (string)button.Tag == "like" ? 1 : 2;
            int next = c.Vote == type ? 0 : type;
            c.Voting = true;
            try
            {
                await SendAction(type == 1 ? "v2/reply/action" : "v2/reply/hate",
                    new Dictionary<string,string> { ["oid"]=aid.ToString(), ["type"]="1", ["rpid"]=c.Id.ToString(), ["action"]=next == 0 ? "0" : "1" },ct);
                if (ct.IsCancellationRequested) return;
                foreach (var item in Replies.Items.Cast<Comment>().Concat(ThreadRows.Items.Cast<Comment>()).Where(v=>v.Id==c.Id).Distinct())
                {
                    item.Likes = Math.Max(0,item.Likes + (next == 1 ? 1 : 0) - (item.Vote == 1 ? 1 : 0));
                    item.Vote = next;
                    item.VoteChanged();
                }
            }
            catch(Exception ex) { if (!ct.IsCancellationRequested) TargetLabel.Text = ex.Message; }
            finally { c.Voting = false; }
        }

        private readonly Dictionary<int,long> fixedSlots = new();
        private int DisplayPercent => preferences.DisplayArea > 0 ? preferences.DisplayArea : preferences.Area == 1 ? 100 : 50;
        private int sendMode = 1, sendSize = 25, sendColor = 0xffffff;
        private Popup? activePopup;
        private static Brush flyPink => (Brush)Application.Current.FindResource("MacAccentBrush");
        private void CloseFlyout()
        {
            if (activePopup != null) activePopup.IsOpen = false;
            activePopup = null;
        }
        private void DanSwitch(object sender,RoutedEventArgs e)
        {
            if (viewing == null || DanLayer == null) return;
            preferences.Enabled = DanEnabled.IsChecked == true;
            preferences.Save(false);
            ClearDan();
        }
        private void ClearDan()
        {
            DanLayer.Children.Clear();
            fixedSlots.Clear();
            laneReady.Clear();
        }
        private StackPanel? Flyout(Button anchor, int width)
        {
            if (activePopup?.PlacementTarget == anchor && activePopup.IsOpen) return null;
            CloseFlyout();
            var body = new StackPanel();
            var scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(140, Viewer.ActualHeight-130) };
            var shell = new Border { Background = new SolidColorBrush(Color.FromArgb(239,26,26,28)),
                CornerRadius = new CornerRadius(5), Padding = new Thickness(18,14,18,14), Width=width, Child=scroll };
            System.Windows.Documents.TextElement.SetForeground(shell,Brushes.White);
            System.Windows.Documents.TextElement.SetFontSize(shell,12);
            var popup = new Popup { Child = shell, PlacementTarget = anchor, Placement = PlacementMode.Top,
                HorizontalOffset = Math.Max(-width/2 + anchor.ActualWidth/2, -anchor.TranslatePoint(new Point(),Transport).X), VerticalOffset = -5,
                AllowsTransparency = true, StaysOpen = true };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            timer.Tick += (_,__) => {
                if (!anchor.IsMouseOver && !shell.IsMouseOver && !(shell.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBox) && !shell.IsMouseCaptureWithin) popup.IsOpen = false;
            };
            popup.Closed += (_,__) => { timer.Stop(); preferences.Save(false); if (activePopup == popup) activePopup = null; };
            anchor.Unloaded += OnUnload;
            void OnUnload(object s,RoutedEventArgs e) => popup.IsOpen = false;
            popup.Closed += (_,__) => anchor.Unloaded -= OnUnload;
            activePopup = popup;
            Dispatcher.InvokeAsync(() => {
                if (activePopup != popup || !anchor.IsVisible) return;
                popup.IsOpen = true;
                timer.Start();
            });
            return body;
        }

        private static void Heading(Panel body,string title)
        {
            body.Children.Add(new TextBlock { Text = title, Foreground=Brushes.White, Margin=new Thickness(0,4,0,7) });
        }
        private void Choices(Panel body,string[] labels,int selected,Action<int> change,bool multi=false)
        {
            var row = new UniformGrid { Rows=1, Margin=new Thickness(0,0,0,7) };
            body.Children.Add(row);
            void Paint()
            {
                int i=0;
                foreach (Button b in row.Children)
                {
                    bool on = multi ? (selected & (1<<i)) != 0 : i == selected;
                    b.Background = on ? flyPink : new SolidColorBrush(Color.FromRgb(73,73,77));
                    b.Foreground = Brushes.White;
                    i++;
                }
            }
            for (int i=0;i<labels.Length;i++)
            {
                int index=i;
                var b=new Button { Content=labels[i], Style=(Style)FindResource("MacQuietButtonStyle"), Margin=new Thickness(1), Padding=new Thickness(2,4,2,4), FontSize=12 };
                if (multi || labels.Length==3 && labels[0]=="滚动")
                {
                    var paths = multi
                        ? new[]{"M1 3H15V13H1Z M4 8H12 M7 5L4 8L7 11","M1 3H15V13H1Z M4 5H12 M4 11H12","M8 1C-2 1 -1 15 8 15C12 15 6 10 11 10C18 10 16 1 8 1Z M5 6H6 M8 4H9 M11 6H12","M8 1L10 6L15 7L11 10L12 15L8 12L4 15L5 10L1 7L6 6Z"}
                        : new[]{"M1 3H15V13H1Z M4 8H12 M7 5L4 8L7 11","M1 3H15V13H1Z M4 6H12","M1 3H15V13H1Z M4 10H12"};
                    var group=new StackPanel {Orientation=Orientation.Horizontal};
                    group.Children.Add(new System.Windows.Shapes.Path {Data=Geometry.Parse(paths[i]),Stroke=Brushes.White,StrokeThickness=1.3,Width=16,Height=16,Margin=new Thickness(0,0,4,0),VerticalAlignment=VerticalAlignment.Center});
                    group.Children.Add(new TextBlock {Text=labels[i],VerticalAlignment=VerticalAlignment.Center});
                    b.Content=group;
                    b.ToolTip=multi?"屏蔽"+labels[i]+"弹幕":labels[i]+"弹幕";
                }
                b.Click += (_,__) => { selected=multi ? selected ^ (1<<index) : index; Paint(); change(selected); ClearDan(); };
                row.Children.Add(b);
            }
            Paint();
        }
        private void RangeLine(Panel body,string title,double min,double max,double step,double initial,Action<double> setter,Func<double,string> label)
        {
            var row = new DockPanel { Margin = new Thickness(0,3,0,3) };
            var value = new TextBlock { Text=label(initial), Width=52, TextAlignment=TextAlignment.Right, VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White };
            DockPanel.SetDock(value,Dock.Right);
            row.Children.Add(value);
            row.Children.Add(new TextBlock { Text=title, Width=62, Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center });
            var slider = new Slider { Minimum=min, Maximum=max, Value=initial, TickFrequency=step, IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, Height=23, Foreground=flyPink };
            slider.ValueChanged += (_,__) => { setter(slider.Value); value.Text=label(slider.Value); if(title!="音量") ClearDan(); };
            row.Children.Add(slider);
            body.Children.Add(row);
        }
        private void VolumePopup(object sender,RoutedEventArgs e)
        {
            var menu=new ContextMenu { PlacementTarget=SoundToggle,Placement=System.Windows.Controls.Primitives.PlacementMode.Top };
            for(int i=10;i>=0;i--)
            {
                var level=i*10;
                var item=new MenuItem {Header=level==0?"静音":level+"%",IsChecked=Volume.Value==level};
                item.Click+=(_,__)=>Volume.Value=level;
                menu.Items.Add(item);
            }
            menu.IsOpen=true;
        }
        private void VideoDanOptions(object sender,RoutedEventArgs e)
        {
            var body=Flyout((Button)sender,320);
            if(body==null) return;
            var p=preferences;
            Heading(body,"按类型过滤");
            Choices(body,new[]{"滚动","固定","彩色","高级"},(p.HideMoving?1:0)|(p.HideFixed?2:0)|(p.HideColor?4:0)|(p.HideAdvanced?8:0),
                bits=>{p.HideMoving=(bits&1)!=0;p.HideFixed=(bits&2)!=0;p.HideColor=(bits&4)!=0;p.HideAdvanced=(bits&8)!=0;},true);
            var checks = new WrapPanel();
            body.Children.Add(checks);
            void Check(string title,bool state,Action<bool> set)
            {
                var box=new CheckBox{Content=title,IsChecked=state,Foreground=Brushes.White,FontSize=12, Margin=new Thickness(0,0,10,0),MinWidth=0};
                box.Click+=(_,__)=>{set(box.IsChecked==true);ClearDan();};
                checks.Children.Add(box);
            }
            Check("弹幕随屏幕缩放",p.ScaleVideo,v=>p.ScaleVideo=v);
            Check("防挡字幕",p.ProtectCaptions,v=>p.ProtectCaptions=v);
            Check("描边",p.Stroke,v=>p.Stroke=v);
            RangeLine(body,"显示区域",25,100,25,DisplayPercent,v=>{p.Area=0;p.DisplayArea=(int)v;},v=>v+"%");
            Heading(body,"弹幕密度");
            Choices(body,new[]{"正常","较多","重叠"},p.Density,v=>p.Density=v);
            RangeLine(body,"不透明度",10,100,10,p.Opacity,v=>p.Opacity=v,v=>v+"%");
            RangeLine(body,"弹幕字号",16,34,2,p.Size,v=>p.Size=v,v=>v*5+"%");
            RangeLine(body,"弹幕速度",0,10,1,16-p.Seconds,v=>p.Seconds=16-v,v=>v==8?"适中":(16-v)+" 秒");
            var more = new Expander{Header="高级设置", Foreground=Brushes.White,Margin=new Thickness(0,6,0,0)};
            var extras=new StackPanel();
            Heading(extras,"本地屏蔽词（用逗号分隔）");
            var input=new TextBox { Text=p.BlockKeywords,MaxLength=256 };
            input.TextChanged+=(_,__)=>{p.BlockKeywords=input.Text;ClearDan();};
            input.KeyDown+=(_,args)=>{if(args.Key==Key.Enter || args.Key==Key.Escape) CloseFlyout();};
            extras.Children.Add(input);
            more.Content=extras;
            body.Children.Add(more);
        }

        private void SendStyle(object sender,RoutedEventArgs e)
        {
            var body=Flyout((Button)sender,226);
            if(body==null)return;
            Heading(body,"字号");
            Choices(body,new[]{"小","标准"},sendSize==18?0:1,v=>sendSize=v==0?18:25);
            Heading(body,"模式");
            var modes=new[]{1,5,4};
            Choices(body,new[]{"滚动","顶部","底部"},Array.IndexOf(modes,sendMode),v=>sendMode=modes[v]);
            Heading(body,"颜色");
            var line=new DockPanel();
            var swatch=new Border{Width=46,Margin=new Thickness(8,0,0,0),CornerRadius=new CornerRadius(3)};
            DockPanel.SetDock(swatch,Dock.Right);
            line.Children.Add(swatch);
            var hex=new TextBox{Text="#"+sendColor.ToString("X6"),MaxLength=7};
            void Paint() => swatch.Background=new SolidColorBrush(Color.FromRgb((byte)(sendColor>>16),(byte)(sendColor>>8),(byte)sendColor));
            Paint();
            hex.TextChanged+=(_,__)=>{var t=hex.Text.TrimStart('#'); if(t.Length==6 && int.TryParse(t,System.Globalization.NumberStyles.HexNumber,null,out int color)){sendColor=color;Paint();}};
            hex.KeyDown+=(_,args)=>{if(args.Key==Key.Enter || args.Key==Key.Escape) CloseFlyout();};
            line.Children.Add(hex);
            body.Children.Add(line);
            var colors=new UniformGrid{Columns=7,Margin=new Thickness(0,6,0,0)};
            foreach(var code in new[]{"FF0000","FF7204","FFA500","FFD700","FFFF00","A0EE00","00FF00","00AFAF","3366CC","66CCFF","FF69B4","222222","999999","FFFFFF"})
            {
                var b=new Button{ToolTip="#"+code,Width=22,HorizontalAlignment=HorizontalAlignment.Stretch,Height=21,MinWidth=0,MinHeight=0,Padding=new Thickness(0),Margin=new Thickness(2),Background=(Brush)new BrushConverter().ConvertFromString("#"+code)!};
                b.Click+=(_,__)=>hex.Text="#"+code;
                colors.Children.Add(b);
            }
            body.Children.Add(colors);
        }
    }
}
