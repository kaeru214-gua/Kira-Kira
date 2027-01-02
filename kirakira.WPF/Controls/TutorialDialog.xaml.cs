using System;
using System.Windows;
using System.Windows.Controls;
using System.Linq;

#nullable enable
namespace kirakira.WPF.Controls
{
    public partial class TutorialDialog : Window
    {
        internal static void Topic(FrameworkElement source,string query){
            var w=new TutorialDialog(){Owner=Window.GetWindow(source)};
            w.ContentRendered+=(_,__)=>{if(w.SearchTutorial.Text.Length==0)w.SearchTutorial.Text=query;};
            w.ShowDialog();
        }
        public TutorialDialog(bool required=false)
        {
            this.InitializeComponent();
            MaxHeight=SystemParameters.WorkArea.Height-16;
            MaxWidth=SystemParameters.WorkArea.Width-16;
            var headings = Sections.Children.OfType<TextBlock>().Where(t => t.Style == Resources["TutorialHeading"]).ToArray();
            for (int i = 0; i < headings.Length; i++)
            {
                var heading = headings[i];
                var button = new Button { Content = $"{i+1:00}   {heading.Tag ?? heading.Text.Substring(5)}", HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10,9,4,9),
                    BorderThickness = new Thickness(0), Margin = new Thickness(0,2,0,2), FontSize = 13 };
                button.Click += (_, __) => Reader.ScrollToVerticalOffset(heading.TranslatePoint(new Point(), Sections).Y - 10);
                Chapters.Children.Add(button);
            }
            var blocks=Sections.Children.OfType<TextBlock>().ToArray();
            int index=-1;
            TextBlock? marked=null;
            void Find(bool next){
                if(marked!=null)marked.ClearValue(TextBlock.BackgroundProperty);
                marked=null;
                var q=SearchTutorial.Text.Trim();
                if(q.Length==0){NextMatch.Content="搜索教程";return;}
                var matches=blocks.Where(b=>b.Text.IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
                if(matches.Length==0){NextMatch.Content="没有找到";return;}
                index=next?(index+1)%matches.Length:0;
                marked=matches[index];marked.SetResourceReference(TextBlock.BackgroundProperty,"MacAccentSoftBrush");
                NextMatch.Content=$"{index+1} / {matches.Length}  下一处";
                Reader.ScrollToVerticalOffset(marked.TranslatePoint(new Point(),Sections).Y-12);
            }
            SearchTutorial.TextChanged+=(_,__)=>Find(false);
            SearchTutorial.PreviewKeyDown+=(_,e)=>{
                if(e.Key==System.Windows.Input.Key.Enter){Find(true);e.Handled=true;}
            };
            NextMatch.Click+=(_,__)=>Find(true);
            Reader.ScrollChanged+=(s,e)=>{
                var progress=Reader.VerticalOffset>=Reader.ScrollableHeight-1?100:Math.Floor(100*Reader.VerticalOffset/Reader.ScrollableHeight);
                ProgressLabel.Text="阅读进度  "+progress+"%";
                var selected = Math.Max(0, Array.FindLastIndex(headings, h => h.TranslatePoint(new Point(), Sections).Y <= Reader.VerticalOffset + 22));
                if (progress == 100) selected = headings.Length - 1;
                for (int i=0; i<headings.Length; i++)
                {
                    var button = (Button)Chapters.Children[i];
                    button.SetResourceReference(BackgroundProperty, i == selected ? "MacAccentSoftBrush" : "MacDockBrush");
                    button.SetResourceReference(ForegroundProperty, i == selected ? "MacAccentTextBrush" : "MacTextPrimaryBrush");
                }
            };
            if(!required){Skip.Visibility=Visibility.Collapsed;Confirm.Content="关闭";return;}
            Confirm.IsEnabled=false;
            Confirm.Content="请阅读至底部";
            void Check(){
                if(Reader.ViewportHeight>0 && Reader.ExtentHeight>0 && Reader.VerticalOffset>=Reader.ScrollableHeight-1){
                    Confirm.IsEnabled=true;
                    Confirm.Content="关闭教程并继续";
                }
            }
            Reader.ScrollChanged+=(s,e)=>Check();
            Loaded+=(s,e)=>Check();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = true;
        }
    }
    internal sealed class FirstModeDialog : Window
    {
        private readonly RadioButton recording;
        public string? Folder { get; private set; }

        public FirstModeDialog()
        {
            Title="选择使用模式";
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ResizeMode=ResizeMode.NoResize;
            ShowInTaskbar=false;
            Width=494;
            MaxWidth=SystemParameters.WorkArea.Width-16;
            SizeToContent=SizeToContent.Height;
            WindowStyle=WindowStyle.None;
            AllowsTransparency=true;
            Background=System.Windows.Media.Brushes.Transparent;
            var panel=new StackPanel { Margin=new Thickness(26,22,26,24) };
            var surface=new Border { CornerRadius=new CornerRadius(16),BorderThickness=new Thickness(1),Child=panel };
            surface.SetResourceReference(Border.BackgroundProperty,"MacCardBrush");
            surface.SetResourceReference(Border.BorderBrushProperty,"MacBorderBrush");
            surface.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty,"MacTextPrimaryBrush");
            Content=surface;
            panel.Children.Add(new TextBlock {Text="选择你要使用的模式",FontSize=21,FontWeight=FontWeights.Bold});
            var tip=new TextBlock {Text="以后可以在「设置」中切换。切换模式会保留已添加的直播间。",FontSize=13,Margin=new Thickness(0,8,0,12),TextWrapping=TextWrapping.Wrap};
            tip.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
            panel.Children.Add(tip);
            var confirm=new Button { Content="开始观看",IsDefault=true,MinWidth=110,Height=35,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,15,0,0) };
            confirm.SetResourceReference(StyleProperty,"MacAccentButtonStyle");
            RadioButton Option(string title,string body,string action)
            {
                var text=new StackPanel();
                text.Children.Add(new TextBlock {Text=title,FontWeight=FontWeights.SemiBold,FontSize=16});
                var desc=new TextBlock {Text=body,Margin=new Thickness(0,5,0,0),FontSize=13,TextWrapping=TextWrapping.Wrap};
                desc.SetResourceReference(TextBlock.ForegroundProperty,"MacTextSecondaryBrush");
                text.Children.Add(desc);
                var choice=new RadioButton { Content=text,GroupName="FirstMode",HorizontalAlignment=HorizontalAlignment.Stretch,
                    HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(8,6,6,6)};
                var box=new Border { Child=choice,Margin=new Thickness(0,5,0,5),Padding=new Thickness(12,8,10,8),CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1) };
                void Select(bool selected)
                {
                    box.SetResourceReference(Border.BackgroundProperty,selected?"MacAccentSoftBrush":"MacFieldBrush");
                    box.SetResourceReference(Border.BorderBrushProperty,selected?"MacAccentBrush":"MacBorderBrush");
                    if(selected)confirm.Content=action;
                }
                choice.Checked+=(_,__)=>Select(true);
                choice.Unchecked+=(_,__)=>Select(false);
                box.MouseLeftButtonUp+=(_,__)=>choice.IsChecked=true;
                Select(false);
                panel.Children.Add(box);
                return choice;
            }
            var watch=Option("观看模式","看直播、刷动态、播放视频，不自动录制。","开始观看");
            recording=Option("录制模式","可正常观看，也会自动录制已开启监控的直播间。","选择保存文件夹");
            watch.IsChecked=true;
            panel.Children.Add(confirm);
            confirm.Click+=(_,__)=>{
                if(recording.IsChecked==true)
                {
                    using var picker=new System.Windows.Forms.FolderBrowserDialog {Description="选择录制文件的保存目录"};
                    if(picker.ShowDialog()!=System.Windows.Forms.DialogResult.OK)return;
                    Folder=picker.SelectedPath;
                }
                DialogResult=true;
            };
        }
    }
}
