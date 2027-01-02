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
        sealed class PanelLayout {
            public double? Library,Side;
            public double Height;
            public bool HideLibrary,HideInspector;
            internal bool Valid => (!Library.HasValue||Library>=156&&Library<=400)&&
                (!Side.HasValue||Side>=220&&Side<=500)&&Height>=0&&Height<=160;
        }
        bool hideLibrary,hideInspector;
        readonly PanelLayout?[] panelLayouts=new PanelLayout?[3];
        void LayoutOptions(ContextMenu menu){
            if(ProMode.IsChecked!=true)return;
            var group=new MenuItem{Header="专业布局"};
            menu.Items.Add(group);
            bool local=editingLocal&&_playbackServer==null;
            void Option(string text,Action apply,bool enabled=true){
                var entry=new MenuItem{Header=text,IsEnabled=enabled};
                entry.Click+=(_,__)=>{
                    if(exporting||projectBusy||!CommitOpenCue())return;
                    apply();LayoutEditor();SaveWorkspace();
                };
                group.Items.Add(entry);
            }
            Option(hideLibrary?"展开素材栏":"收起素材栏",()=>hideLibrary=!hideLibrary);
            Option(hideInspector?"展开属性栏":"收起属性栏",()=>hideInspector=!hideInspector,local&&CaptionPane.Visibility!=Visibility.Visible);
            for(int i=0;i<panelLayouts.Length;i++){
                int slot=i;
                var layout=panelLayouts[slot];
                group.Items.Add(new Separator());
                Option($"保存布局 {i+1}"+(layout==null?"":"（覆盖）"),()=>{
                    panelLayouts[slot]=new PanelLayout{Library=libraryWidth,Side=sideWidth,Height=extraHeight,
                        HideLibrary=hideLibrary,HideInspector=local&&hideInspector};
                });
                Option($"使用布局 {i+1}",()=>{
                    if(layout==null||!layout.Valid)return;
                    libraryWidth=layout.Library;sideWidth=layout.Side;extraHeight=layout.Height;
                    hideLibrary=layout.HideLibrary;hideInspector=layout.HideInspector;
                },layout!=null&&layout.Valid);
            }
        }
        sealed class Preferences {
            public PanelLayout?[]? Layouts;
            public bool HideLibrary,HideInspector;
            public bool Pro,AuditOutput;
            public string[]? Favorites;
            public Key[]? Keys;
            public double? Library,Side;
            public double Height;
        }
        static string SettingsFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName,"clip-workspace.json");
        static bool Usable(Key key)=>key==Key.Space||key==Key.Left||key==Key.Right||
            (key>=Key.A && key<=Key.Z)||(key>=Key.D0 && key<=Key.D9);
        int noticeRevision;
        async void ShowEditSuccess(string text){
            int id=++noticeRevision;
            ClipHint.Text=text;
            await System.Threading.Tasks.Task.Delay(6000);
            if(id==noticeRevision&&ClipHint.Text==text)ClipHint.Text="";
        }
        bool auditOutput;
        string[] favorites=Array.Empty<string>();
        void LoadWorkspace(){
            try{
                if(File.Exists(SettingsFile)||File.Exists(Path.ChangeExtension(SettingsFile,"backup.json"))){
                    var settings=kirakira.WPF.Services.ProfileFile.Read<Preferences>(SettingsFile);
                    if(settings!=null){
                        hideLibrary=settings.HideLibrary;hideInspector=settings.HideInspector;
                        if(settings.Layouts!=null)Array.Copy(settings.Layouts,panelLayouts,Math.Min(panelLayouts.Length,settings.Layouts.Length));
                        if(settings.Pro)ProMode.IsChecked=true;
                        auditOutput=settings.AuditOutput;
                        favorites=(settings.Favorites??Array.Empty<string>()).Where(x=>quickTools.Contains(x)).Distinct().Take(3).ToArray();
                        if(settings.Keys is Key[] keys && keys.Length==actions.Length && keys.All(Usable)
                            && keys.Distinct().Count()==keys.Length)bindings=keys;
                        if(settings.Library>=156 && settings.Library<=400)libraryWidth=settings.Library;
                        if(settings.Side>=220 && settings.Side<=500)sideWidth=settings.Side;
                        if(settings.Height>=0 && settings.Height<=160)extraHeight=settings.Height;
                    }
                }
            }catch(Exception ex){logger.Debug(ex,"剪辑偏好读取失败");}
            ShowBindings();RefreshFavorites();
        }
        void SaveWorkspace(){
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
                var prefs=new Preferences{Layouts=panelLayouts,HideLibrary=hideLibrary,HideInspector=hideInspector,AuditOutput=auditOutput,Favorites=favorites,Pro=ProMode.IsChecked==true,Keys=bindings,Library=libraryWidth,Side=sideWidth,Height=extraHeight};
                kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(SettingsFile,JsonConvert.SerializeObject(prefs));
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
        static readonly string[] quickTools={"样片","混剪","截帧","马赛克","草稿","隐私检查"};
        void RefreshFavorites(){
            QuickTools.Children.Clear();
            foreach(var name in favorites){
                var tool=new Button{Style=(Style)Clips.FindResource("EditButton"),Content=name,ToolTip="常用工具 · "+name+"，在工程菜单中可更改"};
                tool.Click+=(_,e)=>{
                    if(projectBusy||exporting)return;
                    if(name=="混剪"){MultiVideo();return;}
                    if(name=="草稿"&&editingLocal&&songEdit==null){_=RecentDraftsAsync();return;}
                    if(editSession!=null&&source.Duration>0){
                        if(name=="马赛克"){AddMask(tool,e);return;}
                        if(name=="隐私检查"){PrivacyCheck();return;}
                        if(editingLocal&&!source.Dvr){
                            if(name=="截帧"){SaveStillFrames();return;}
                            if(name=="样片"){SampleCut(1);return;}
                        }
                    }
                    ClipHint.Text="当前来源暂不支持，请在本地剪辑中打开视频。";
                };
                QuickTools.Children.Add(tool);
            }
        }
        void CustomizeTools(){
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text="最多选择三项。小窗口下常用工具可横向滚动。",TextWrapping=TextWrapping.Wrap});
            var tools=quickTools.Select(name=>new CheckBox{Content=name,Margin=new Thickness(0,7,0,0),IsChecked=favorites.Contains(name)}).ToArray();
            void Update(){
                bool full=tools.Count(x=>x.IsChecked==true)>=3;
                foreach(var x in tools)x.IsEnabled=!full||x.IsChecked==true;
            }
            foreach(var x in tools){panel.Children.Add(x);x.Click+=(_,__)=>Update();}
            Update();
            if(!EditorDialog("自定义常用工具",panel,"保存"))return;
            favorites=tools.Where(x=>x.IsChecked==true).Select(x=>(string)x.Content).ToArray();
            RefreshFavorites();SaveWorkspace();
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
