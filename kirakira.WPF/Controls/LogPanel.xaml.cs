using System;
using System.Linq;
using System.Windows.Data;
using Serilog.Events;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

#nullable enable
namespace kirakira.WPF.Controls
{
    /// <summary>
    /// Interaction logic for LogPanel.xaml
    /// </summary>
    public partial class LogPanel : UserControl
    {
        public LogPanel()
        {
            this.InitializeComponent();
            logView.ItemsSource=new ListCollectionView(WpfLogEventSink.Logs);
            FilterLog(null,null);
            ((INotifyCollectionChanged)this.logView.Items).CollectionChanged += this.LogView_CollectionChanged;
        }

        internal static bool Matches(WpfLogEventSink.LogModel entry,int level,string query)
        {
            var threshold=level==2?LogEventLevel.Error:level==1?LogEventLevel.Warning:LogEventLevel.Verbose;
            return entry.Level>=threshold && (entry.Message.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0 ||
                entry.RoomId.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0);
        }

        private void FilterLog(object? sender,RoutedEventArgs? e)
        {
            if(logView?.ItemsSource is not ListCollectionView rows)return;
            var term=LogSearch.Text.Trim();
            int level=LogLevel.SelectedIndex;
            rows.Filter=row=>row is WpfLogEventSink.LogModel entry && Matches(entry,level,term);
            LogTip.Text=rows.IsEmpty?"暂时没有匹配日志":"";
        }

        private void CopyErrors(object sender,RoutedEventArgs e)
        {
            var errors=logView.Items.OfType<WpfLogEventSink.LogModel>()
                .Where(x=>x.Level>=LogEventLevel.Error).Reverse().Take(20).Reverse()
                .Select(x=>$"{x.Timestamp:yyyy-MM-dd HH:mm:ss} [{x.Level}] {x.RoomId} {x.Message}").ToArray();
            if(errors.Length==0){LogTip.Text="当前筛选结果没有错误";return;}
            var text=System.Text.RegularExpressions.Regex.Replace(string.Join(Environment.NewLine,errors),
                @"(?i)\b(cookie|authorization|sessdata|bili_jct|access_token|refresh_token|csrf|password)\s*[:=][^\r\n]*","$1=***");
            try{Clipboard.SetText(text);LogTip.Text=$"已复制 {errors.Length} 条错误，分享前请检查个人信息";}
            catch(Exception){LogTip.Text="剪贴板正忙，请稍后重试";}
        }

        private void LogView_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            try
            {
                if (LogTip.Text=="暂时没有匹配日志" && logView.Items.Count>0)LogTip.Text="";
                if (!this.logView.IsMouseOver && VisualTreeHelper.GetChildrenCount(this.logView) > 0)
                {
                    var border = (Border)VisualTreeHelper.GetChild(this.logView, 0);
                    var scrollViewer = (ScrollViewer)VisualTreeHelper.GetChild(border, 0);
                    scrollViewer.ScrollToBottom();
                }
            }
            catch (Exception)
            { }
        }

        private void ListView_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                if (sender is not ListView listView) return;
                if (listView.View is not GridView view) return;

                var w = listView.ActualWidth - SystemParameters.VerticalScrollBarWidth - 105 - 60 - 105;

                view.Columns[0].Width = 105;
                view.Columns[1].Width = 60;
                view.Columns[2].Width = 105;
                view.Columns[3].Width = Math.Max(60,w);
            }
            catch (Exception) { }
        }
    }
}
