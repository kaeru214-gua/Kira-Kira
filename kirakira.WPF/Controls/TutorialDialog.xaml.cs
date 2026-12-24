using System;
using System.Windows;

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
            Reader.ScrollChanged+=(s,e)=>{
                var progress=Reader.ScrollableHeight<=1?100:Math.Min(100,Math.Floor(100*Reader.VerticalOffset/Reader.ScrollableHeight));
                ProgressLabel.Text="阅读进度  "+progress+"%";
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
