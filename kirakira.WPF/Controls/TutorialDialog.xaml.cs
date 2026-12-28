using System;
using System.Windows;
using System.Windows.Controls;
using System.Linq;

#nullable enable
namespace kirakira.WPF.Controls
{
    public partial class TutorialDialog : Window
    {
        public bool Record => Recording.IsChecked==true;
        public TutorialDialog(bool required=false)
        {
            this.InitializeComponent();
            MaxHeight=SystemParameters.WorkArea.Height-16;
            MaxWidth=SystemParameters.WorkArea.Width-16;
            var headings = Sections.Children.OfType<TextBlock>().Where(t => t.Style == Resources["TutorialHeading"]).ToArray();
            var labels = new[] { "模式与主播", "直播间", "录制和回看", "带弹幕剪辑", "歌舞切片", "录播与弹幕合并", "播放与主页", "外观和更新" };
            for (int i = 0; i < headings.Length; i++)
            {
                var heading = headings[i];
                var button = new Button { Content = $"{i+1:00}   {labels[i]}", HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10,9,4,9),
                    BorderThickness = new Thickness(0), Margin = new Thickness(0,2,0,2), FontSize = 13 };
                button.Click += (_, __) => Reader.ScrollToVerticalOffset(heading.TranslatePoint(new Point(), Sections).Y - 10);
                Chapters.Children.Add(button);
            }
            Reader.ScrollChanged+=(s,e)=>{
                var progress=Reader.ScrollableHeight<=1?100:Math.Min(100,Math.Floor(100*Reader.VerticalOffset/Reader.ScrollableHeight));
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
            if(!required){Modes.Visibility=Visibility.Collapsed;Confirm.Content="关闭";return;}
            Confirm.IsEnabled=false;
            Confirm.Content="请阅读至底部";
            void Check(){
                if(Reader.ViewportHeight>0 && Reader.ExtentHeight>0 && Reader.VerticalOffset>=Reader.ScrollableHeight-1){
                    Confirm.IsEnabled=true;
                    Confirm.Content="确认并开始使用";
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
}
