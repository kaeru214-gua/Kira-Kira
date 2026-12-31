#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Globalization;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        static Window PostReview(Window owner,PostDraft draft,UserSession account){
            var window=new Window{Title="重新核对定时投稿",Owner=owner,Width=512,
                Height=Math.Min(720,SystemParameters.WorkArea.Height-30),MinWidth=400,MinHeight=360,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
            window.SetResourceReference(BackgroundProperty,"MacCardBrush");
            window.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var root=new DockPanel{Margin=new Thickness(22,16,22,18)};
            var actions=new StackPanel{Margin=new Thickness(0,14,0,0)};
            DockPanel.SetDock(actions,Dock.Bottom);root.Children.Add(actions);
            var details=new StackPanel{Margin=new Thickness(0,0,10,0)};
            root.Children.Add(new ScrollViewer{Content=details,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            TextBlock Label(string value,double size=13)=>new TextBlock{Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,5)};
            details.Children.Add(Label(draft.Title,18));
            details.Children.Add(Label($"账号  {account.Username}（{account.Uid}）"));
            using(var ms=new MemoryStream(draft.Cover)){
                var image=new BitmapImage();image.BeginInit();image.StreamSource=ms;
                image.CacheOption=BitmapCacheOption.OnLoad;image.DecodePixelWidth=720;image.EndInit();
                details.Children.Add(new Image{Source=image,MaxHeight=194,Margin=new Thickness(0,6,0,8)});
            }
            details.Children.Add(Label("标签  "+draft.Tags+"\n来源  "+draft.Source+"\n简介  "+draft.Description));
            details.Children.Add(Label("成片顺序",15));
            for(int i=0;i<draft.Files.Length;i++)
                details.Children.Add(Label("P"+(i+1)+"  "+draft.Files[i]));
            var previous=draft.When.ToLocalTime();
            bool passed=previous<=DateTime.Now;
            actions.Children.Add(Label("原定 "+previous.ToString("yyyy-MM-dd HH:mm")+(passed?" 已过，请填新的时间。":"，可重新指定时间。")));
            var input=new TextBox{Text=passed?"":previous.ToString("yyyy-MM-dd HH:mm",CultureInfo.InvariantCulture),ToolTip="本机时间，如 2027-01-01 19:30"};
            actions.Children.Add(input);
            var tip=Label("按 yyyy-MM-dd HH:mm 填写本机时间。请保持软件运行。");
            actions.Children.Add(tip);
            var accept=new CheckBox{Content=new TextBlock{Text="已核对账号、文件及授权，确认此前未提交此稿件",TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,6,0,14)};
            actions.Children.Add(accept);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var back=new Button{Content="暂不恢复",IsCancel=true,Margin=new Thickness(0,0,10,0)};
            back.SetResourceReference(StyleProperty,"MacQuietButtonStyle");
            var go=new Button{Content="确认定时投稿",IsEnabled=false};
            go.SetResourceReference(StyleProperty,"MacAccentButtonStyle");
            accept.Checked+=(_,__)=>go.IsEnabled=true;accept.Unchecked+=(_,__)=>go.IsEnabled=false;
            input.TextChanged+=(_,__)=>accept.IsChecked=false;
            go.Click+=(_,__)=>{
                if(!ClipDelivery.ParseTime(input.Text,DateTime.Now,out var when)){
                    tip.Text="请填写未来的本机时间，如 "+DateTime.Now.AddHours(1).ToString("yyyy-MM-dd HH:mm")+"。";
                    input.Focus();return;
                }
                draft.When=when;window.DialogResult=true;
            };
            buttons.Children.Add(back);buttons.Children.Add(go);actions.Children.Add(buttons);
            window.Content=root;return window;
        }
        internal static void ResumePost(Window owner,string file){
            string receiptPath=ReceiptFor(file);
            if(Submitting.Contains(receiptPath))throw new IOException("已有任务正在处理。");
            FileStream? lease=ReservePost(file);
            string folder=CoverPlan.Scratch();
            try{
                var doc=PostDraft.Read(file);
                var user=UserSessionStore.Load();
                CheckPostRecord(receiptPath,doc,user);
                if(PostReview(owner,doc,user!).ShowDialog()!=true)return;
                if(UserSessionStore.Load()?.Cookie!=user!.Cookie)throw new InvalidOperationException("登录已变化，请重新核对。");
                var receipt=CheckPostRecord(receiptPath,doc,user);
                Directory.CreateDirectory(folder);
                var still=Path.Combine(folder,Guid.NewGuid().ToString("N")+".jpg");
                File.WriteAllBytes(still,doc.Cover);
                var intact=ClipDelivery.WatchFiles(doc.Files.Concat(new[]{still}).ToArray());
                var options=new UploadOverrides{Title=doc.Title,Tags=doc.Tags,Desc=doc.Description,Source=doc.Source,CoverPath=still};
                doc.Write(file,true);
                if(!Submitting.Add(receiptPath))throw new IOException("这组片段正在处理。");
                _=ScheduledPost(doc.When,receiptPath,receipt,options,user.Cookie,folder,intact,lease);
                lease=null;
            }finally{if(lease!=null){lease.Dispose();CoverPlan.Clean(folder);}}
        }
        static void QueuePost(DateTime when,string receiptPath,ClipReceipt receipt,UploadOverrides options,
            UserSession account,string folder,Func<bool> intact){
            string file=PostFile(receiptPath);
            FileStream? lease=ReservePost(file);
            try{
                var draft=PostDraft.Capture(when,account.Uid,options,receipt.Files.ToArray());
                if(!intact())throw new IOException("成片或封面已变化，请重新核对。");
                draft.Write(file,false);
                _=ScheduledPost(when,receiptPath,receipt,options,account.Cookie,folder,intact,lease);
                lease=null;
            }finally{lease?.Dispose();}
        }
    }
}
