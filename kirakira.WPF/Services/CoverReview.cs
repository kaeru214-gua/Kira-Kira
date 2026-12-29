#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace kirakira.WPF.Services
{
    // Only the caller can submit. The window resolves one decision, never a second upload.
    internal static class CoverReview
    {
        internal static async Task<string> Choose(string title,string original,string scratch,int seconds,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(!File.Exists(original))throw new IOException("封面未生成，已停止本次投稿。");
            var dispatcher=Application.Current?.Dispatcher;
            if(dispatcher==null||dispatcher.HasShutdownStarted)throw new OperationCanceledException("没有可用的封面预览窗口。");
            // Preserve exactly what was reviewed even if the next clip renames cut cover.jpg.
            if(!string.Equals(Path.GetDirectoryName(original),scratch,StringComparison.OrdinalIgnoreCase)){
                Directory.CreateDirectory(scratch);
                var snapshot=Path.Combine(scratch,Guid.NewGuid().ToString("N")+Path.GetExtension(original));
                File.Copy(original,snapshot);
                original=snapshot;
            }
            var windowTask=await dispatcher.InvokeAsync(()=>Show(title,original,scratch,seconds,ct),DispatcherPriority.Normal,ct);
            var selected=await windowTask.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(selected==null)throw new OperationCanceledException("已取消本次投稿，视频已保留。");
            return selected;
        }
        static Task<string?> Show(string title,string original,string scratch,int seconds,CancellationToken ct){
            var done=new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var root=new StackPanel{Margin=new Thickness(20)};
            var win=new Window{Title="投稿前确认封面",Content=root,Width=556,SizeToContent=SizeToContent.Height,
                ResizeMode=ResizeMode.CanMinimize,WindowStartupLocation=WindowStartupLocation.CenterScreen,
                Background=new SolidColorBrush(Color.FromRgb(32,34,45)),Foreground=Brushes.White,
                ShowActivated=seconds==0,ShowInTaskbar=true};
            var header=new TextBlock{Text=title,FontWeight=FontWeights.SemiBold,FontSize=17,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=title,Foreground=Brushes.White};
            var preview=new Image{Height=290,Stretch=Stretch.Uniform,Margin=new Thickness(0,14,0,12)};
            var tip=new TextBlock{Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,10)};
            var row=new WrapPanel();
            root.Children.Add(header);root.Children.Add(preview);root.Children.Add(tip);root.Children.Add(row);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
            var elapsed=new Stopwatch();
            string chosen=original;
            bool accepted=false;
            void Load(string path){
                var image=new BitmapImage();image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                image.DecodePixelWidth=1280;image.UriSource=new Uri(path);image.EndInit();image.Freeze();preview.Source=image;
            }
            Load(original);
            Button Add(string name,Action action,bool primary=false){
                var button=new Button{Content=name,Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,7,0)};
                if(win.TryFindResource(primary?"MacAccentButtonStyle":"MacQuietButtonStyle") is Style style)button.Style=style;
                if(!primary){button.Background=new SolidColorBrush(Color.FromRgb(62,65,83));button.Foreground=Brushes.White;}
                button.Click+=(_,__)=>action();row.Children.Add(button);return button;
            }
            void Finish(){accepted=!ct.IsCancellationRequested;win.Close();}
            Add("确认投稿",Finish,true);
            void Pause(){timer.Stop();tip.Text="已暂停自动投稿，请确认或取消本次投稿。";}
            Add("更换图片",()=>{
                Pause();
                try{
                    var dialog=new OpenFileDialog{Filter="封面图片|*.jpg;*.jpeg;*.png;*.bmp"};
                    if(dialog.ShowDialog(win)!=true||done.Task.IsCompleted)return;
                    Directory.CreateDirectory(scratch);
                    var path=Path.Combine(scratch,Guid.NewGuid().ToString("N")+".jpg");
                    using(var bitmap=new CoverPlan{Mode=4,Head="",Byline=""}.Render("",dialog.FileName,"","","",""))
                        bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Jpeg);
                    Load(path);chosen=path;tip.Text="仅替换这次投稿的封面，请确认。";
                }catch(Exception ex){tip.Text="换图失败，仍使用上图。"+ex.Message;}
            });
            Add("恢复原图",()=>{Pause();try{Load(original);chosen=original;}catch(Exception ex){tip.Text=ex.Message;}});
            Add("取消本次",()=>win.Close());
            void Tick(){
                if(ct.IsCancellationRequested){win.Close();return;}
                int left=seconds-(int)elapsed.Elapsed.TotalSeconds;
                if(left<=0){Finish();return;}
                tip.Text=$"{left} 秒后按上图自动投稿。点「更换图片」暂停计时，关闭窗口取消本次。";
            }
            timer.Tick+=(_,__)=>Tick();
            var registration=ct.Register(()=>win.Dispatcher.BeginInvoke(new Action(()=>{if(!done.Task.IsCompleted)win.Close();})));
            win.Closed+=(_,__)=>{timer.Stop();registration.Dispose();done.TrySetResult(accepted?chosen:null);};
            try{
                win.Show();
                if(seconds>0){elapsed.Start();Tick();timer.Start();}
                else tip.Text="确认后才会发送。关闭窗口取消本次投稿。";
            }catch{registration.Dispose();throw;}
            return done.Task;
        }
    }
}
