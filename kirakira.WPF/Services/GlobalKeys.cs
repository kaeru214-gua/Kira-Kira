#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Newtonsoft.Json;

namespace kirakira.WPF.Services {
    // Opt in only. WM_HOTKEY avoids a keyboard hook; Windows owns collision checking.
    internal sealed class GlobalKeys:IDisposable {
        [DllImport("user32.dll",SetLastError=true)]static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
        [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        const int First=0x41b0;
        readonly NewMainWindow window;
        readonly HwndSource source;
        readonly IntPtr handle;
        readonly string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"GlobalKeys.json");
        readonly string[] names={"唤起主窗口","切换深浅色","打开任务中心"};
        int[] keys=new int[3];
        bool closed;
        internal static GlobalKeys? Current;
        internal GlobalKeys(NewMainWindow host){
            window=host;handle=new WindowInteropHelper(host).Handle;
            source=HwndSource.FromHwnd(handle);source.AddHook(Message);
            Current=this;host.Closed+=(_,__)=>Dispose();
            try{
                if(File.Exists(file)){
                    var saved=JsonConvert.DeserializeObject<int[]>(File.ReadAllText(file));
                    if(saved!=null&&Valid(saved))Apply(saved);
                }
            }catch(Exception){Warning="无法读取快捷键设置";}
        }
        internal static bool Valid(int[] codes)=>codes.Length==3&&codes.All(n=>n==0||n>=65&&n<=90)&&codes.Where(n=>n!=0).Distinct().Count()==codes.Count(n=>n!=0);
        internal string Warning="";
        void Apply(int[] codes){
            Warning="";
            for(int i=0;i<3;i++)if(keys[i]!=0)UnregisterHotKey(handle,First+i);
            keys=new int[3];
            for(int i=0;i<3;i++)if(codes[i]!=0){
                if(RegisterHotKey(handle,First+i,0x4006,(uint)codes[i]))keys[i]=codes[i];
                else Warning+=names[i]+" 的组合键已被占用。";
            }
        }
        IntPtr Message(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled){
            if(message!=0x312||closed||!window.IsEnabled)return IntPtr.Zero;
            long i=w.ToInt64()-First;
            if(i<0||i>=3||keys[i]==0)return IntPtr.Zero;
            handled=true;
            window.Dispatcher.BeginInvoke(new Action(()=>{
                if(closed||!window.IsEnabled||Application.Current.Windows.OfType<Window>().Any(x=>x!=window&&x.IsActive))return;
                if(i==1){AppearanceManager.SetDarkMode(!AppearanceManager.Current.DarkMode);return;}
                if(!window.IsVisible||window.WindowState==WindowState.Minimized)window.SuperActivateAction();
                else window.Activate();
                if(i==2)Pages.RootPage.Current?.OpenTasksByKey();
            }));
            return IntPtr.Zero;
        }
        internal void Configure(){
            var panel=new StackPanel{Margin=new Thickness(20)};
            var dialog=new Window{Owner=window,Content=panel,Title="全局快捷键",Width=420,SizeToContent=SizeToContent.Height,
                ResizeMode=ResizeMode.NoResize,WindowStartupLocation=WindowStartupLocation.CenterOwner};
            dialog.SetResourceReference(Control.BackgroundProperty,"MacCardBrush");dialog.SetResourceReference(Control.ForegroundProperty,"MacTextPrimaryBrush");
            panel.Children.Add(new TextBlock{Text="软件运行时在其他窗口也能使用。剪辑期间只唤起窗口，保留当前工作区。"+Warning,TextWrapping=TextWrapping.Wrap});
            var boxes=new ComboBox[3];
            for(int i=0;i<3;i++){
                var row=new DockPanel{Margin=new Thickness(0,12,0,0)};
                row.Children.Add(new TextBlock{Text=names[i],Width=156,VerticalAlignment=VerticalAlignment.Center});
                boxes[i]=new ComboBox{ItemsSource=new[]{"关闭"}.Concat(Enumerable.Range(65,26).Select(k=>"Ctrl + Shift + "+(char)k)).ToArray(),
                    SelectedIndex=keys[i]==0?0:keys[i]-64};row.Children.Add(boxes[i]);panel.Children.Add(row);
            }
            var button=new Button{Content="保存快捷键",Margin=new Thickness(0,18,0,0),Height=34};
            button.SetResourceReference(FrameworkElement.StyleProperty,"MacAccentButtonStyle");panel.Children.Add(button);
            button.Click+=(_,__)=>{
                var codes=boxes.Select(b=>b.SelectedIndex>0?64+b.SelectedIndex:0).ToArray();
                if(!Valid(codes)){MessageBox.Show(dialog,"请为每个操作设置不同的快捷键。");return;}
                var old=keys;
                try{
                    Apply(codes);
                    if(Warning!="")throw new InvalidOperationException(Warning);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var tmp=file+".tmp";File.WriteAllText(tmp,JsonConvert.SerializeObject(codes));
                    if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
                    dialog.Close();
                }catch(Exception ex){Apply(old);MessageBox.Show(dialog,ex.Message);}
            };
            dialog.ShowDialog();
        }
        public void Dispose(){
            if(closed)return;
            closed=true;Apply(new int[3]);source.RemoveHook(Message);Current=null;
        }
    }
}
