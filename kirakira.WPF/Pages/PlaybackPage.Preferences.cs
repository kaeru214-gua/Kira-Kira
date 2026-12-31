#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Newtonsoft.Json;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        static readonly Key[] defaultKeys={Key.Space,Key.I,Key.O,Key.M,Key.Left,Key.Right};
        readonly string[] actions={"播放 / 暂停","设为起点","设为终点","标记此刻","上一帧","下一帧"};
        Key[] bindings=defaultKeys.ToArray();
        double extraHeight;
        sealed class Preferences {
            public bool Pro;
            public Key[]? Keys;
            public double? Library,Side;
            public double Height;
        }
        static string SettingsFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName,"clip-workspace.json");
        static bool Usable(Key key)=>key==Key.Space||key==Key.Left||key==Key.Right||
            (key>=Key.A && key<=Key.Z)||(key>=Key.D0 && key<=Key.D9);
        void LoadWorkspace(){
            try{
                if(File.Exists(SettingsFile)){
                    var settings=JsonConvert.DeserializeObject<Preferences>(File.ReadAllText(SettingsFile));
                    if(settings!=null){
                        if(settings.Pro)ProMode.IsChecked=true;
                        if(settings.Keys is Key[] keys && keys.Length==actions.Length && keys.All(Usable)
                            && keys.Distinct().Count()==keys.Length)bindings=keys;
                        if(settings.Library>=156 && settings.Library<=400)libraryWidth=settings.Library;
                        if(settings.Side>=220 && settings.Side<=500)sideWidth=settings.Side;
                        if(settings.Height>=0 && settings.Height<=160)extraHeight=settings.Height;
                    }
                }
            }catch(Exception ex){logger.Debug(ex,"剪辑偏好读取失败");}
            ShowBindings();
        }
        void SaveWorkspace(){
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
                var prefs=new Preferences{Pro=ProMode.IsChecked==true,Keys=bindings,Library=libraryWidth,Side=sideWidth,Height=extraHeight};
                File.WriteAllText(SettingsFile,JsonConvert.SerializeObject(prefs));
            }catch(Exception ex){logger.Debug(ex,"剪辑偏好保存失败");ClipHint.Text="布局仅本次生效，无法保存偏好。";}
        }
        void SaveLayout(object sender,DragCompletedEventArgs e)=>SaveWorkspace();
        void ResizeTimeline(object sender,DragDeltaEventArgs e){
            extraHeight=Math.Min(160,Math.Max(0,TrackHost.Height-113-e.VerticalChange));
            FitTrack();
        }
        void FitTrack(){
            bool pro=ProMode.IsChecked==true;
            HeightGrip.Visibility=pro?Visibility.Visible:Visibility.Collapsed;
            TrackPanel.Margin=new Thickness(0,pro?0:9,0,0);
            double height=pro?113+Math.Min(extraHeight,Math.Max(0,ActualHeight-555)):84;
            if(TrackHost.Height==height)return;
            TrackHost.Height=height;
            Head.Height=height-25;DrawScale();
        }
        static string KeyText(Key key)=>key switch{
            Key.Left=>"←",Key.Right=>"→",Key.Space=>"空格",>=Key.D0 and <=Key.D9=>key.ToString().Substring(1),_=>key.ToString()
        };
        void ShowBindings(){
            Button[] buttons={PreviewPlay,InButton,OutButton,MarkButton,PreviousFrame,NextFrame};
            for(int i=0;i<actions.Length;i++)buttons[i].ToolTip=actions[i]+"  "+KeyText(bindings[i]);
        }
        bool EditorDialog(string title,FrameworkElement content,string accept){
            var host=Window.GetWindow(this);
            var window=new Window{Owner=host,Title=title,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
                Width=440,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
                MaxHeight=Math.Min(650,SystemParameters.WorkArea.Height-40)};
            window.SetResourceReference(BackgroundProperty,"MacCardBrush");
            window.SetResourceReference(ForegroundProperty,"MacTextPrimaryBrush");
            var panel=new DockPanel{Margin=new Thickness(20)};
            var heading=new TextBlock{Text=title,FontSize=19,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,14)};
            DockPanel.SetDock(heading,Dock.Top);panel.Children.Add(heading);
            var commands=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};
            var cancel=new Button{Content="取消",IsCancel=true,Style=(Style)Clips.FindResource("EditButton"),MinWidth=78};
            var ok=new Button{Content=accept,Style=(Style)Clips.FindResource("MacAccentButtonStyle"),MinWidth=100,Margin=new Thickness(10,0,0,0)};
            ok.Click+=(_,__)=>window.DialogResult=true;
            commands.Children.Add(cancel);commands.Children.Add(ok);
            DockPanel.SetDock(commands,Dock.Bottom);panel.Children.Add(commands);
            panel.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            window.Content=panel;
            return window.ShowDialog()==true;
        }
        void CustomizeKeys(){
            var keys=bindings.ToArray();
            var rows=new StackPanel();
            var buttons=new Button[keys.Length];
            var tip=new TextBlock{Text="点按键后按下新键。支持字母、数字、空格和左右箭头。重复按键会自动交换。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,8)};
            rows.Children.Add(tip);
            int selected=-1;
            void ResetLabels(){
                for(int i=0;i<keys.Length;i++)buttons[i].Content=i==selected?"请按键…":KeyText(keys[i]);
            }
            for(int i=0;i<keys.Length;i++){
                int index=i;
                var row=new DockPanel();
                var button=buttons[i]=new Button{MinWidth=100,Style=(Style)Clips.FindResource("EditButton")};
                button.Click+=(_,__)=>{selected=index;ResetLabels();};
                button.PreviewKeyDown+=(_,e)=>{
                    if(selected!=index || !Usable(e.Key) || Keyboard.Modifiers!=ModifierKeys.None)return;
                    int old=Array.IndexOf(keys,e.Key);
                    if(old>=0)keys[old]=keys[index];
                    keys[index]=e.Key;selected=-1;ResetLabels();e.Handled=true;
                };
                button.LostKeyboardFocus+=(_,__)=>{selected=-1;ResetLabels();};
                DockPanel.SetDock(button,Dock.Right);row.Children.Add(button);
                row.Children.Add(new TextBlock{Text=actions[i],VerticalAlignment=VerticalAlignment.Center});rows.Children.Add(row);
            }
            rows.Children.Add(new TextBlock{Text="Ctrl+Z 撤销    Ctrl+Y 重做    Ctrl+S 另存本地工程",Margin=new Thickness(0,12,0,8)});
            var reset=new Button{Content="恢复默认快捷键",Style=(Style)Clips.FindResource("EditButton"),HorizontalAlignment=HorizontalAlignment.Left};
            reset.Click+=(_,__)=>{keys=defaultKeys.ToArray();ResetLabels();};
            rows.Children.Add(reset);ResetLabels();
            if(EditorDialog("剪辑快捷键",rows,"保存设置")){bindings=keys;ShowBindings();SaveWorkspace();}
        }
    }
}
