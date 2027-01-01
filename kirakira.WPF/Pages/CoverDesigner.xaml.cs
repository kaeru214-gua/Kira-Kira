using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using kirakira.WPF.Services;
using Microsoft.Win32;

namespace kirakira.WPF.Pages
{
    public partial class CoverDesigner:UserControl
    {
        readonly string[] colors={"#FFCB62","#FF99B3","#6DFFE5","#FFFFFF","#FC966E"};
        readonly DispatcherTimer delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(190)};
        CoverPlan plan=new CoverPlan();
        string file="",scratch="",frame="";
        bool updating,open,dialog;
        PhotoshopCover? psd;
        string temporary="";
        Window? host;

        readonly int[] waits={30,60,180};
        void ClearLayers(){
            psd=null;Layers.Children.Clear();
            try{if(temporary!="")File.Delete(temporary);}catch(IOException){}catch(UnauthorizedAccessException){}
            temporary="";
        }
        void ColorChanged(object sender,RoutedEventArgs e)=>Schedule();
        internal static bool ShowEditor(FrameworkElement source,CoverMatch context,string video,string still="",CoverPlan? initial=null){
            var editor=new CoverDesigner{dialog=true,match=context,frame=still,initialDesign=initial};
            editor.Scope.SelectedIndex=(int)context.Scope;editor.Scope.IsEnabled=false;
            var panel=new ScrollViewer{Content=editor,Margin=new Thickness(18),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            var win=new Window{Title=context.Kind+" · 封面模板",Width=652,Height=Math.Min(800,SystemParameters.WorkArea.Height-40),
                Content=panel,Owner=Window.GetWindow(source),WindowStartupLocation=WindowStartupLocation.CenterOwner};
            win.Background=source.TryFindResource("MacWindowBaseBrush") as System.Windows.Media.Brush??Window.GetWindow(source)?.Background??System.Windows.Media.Brushes.White;
            win.Loaded+=async (_,__)=>{
                ((Expander)editor.Content).IsExpanded=true;
                if(still=="" && File.Exists(video))await editor.LoadVideo(video);
            };
            editor.Apply.Content="保存为此类模板";
            editor.host=win;
            return win.ShowDialog()==true;
        }
        CancellationTokenSource? extract;
        CoverScope Category=>(CoverScope)Scope.SelectedIndex;
        CoverMatch? match;
        CoverPlan? initialDesign;
        bool Song=>Category==CoverScope.Song;

        public CoverDesigner(){
            InitializeComponent();
            Mode.ItemsSource=CoverPlan.Choices;
            delay.Tick+=(_,__)=>{delay.Stop();Paint();};
            Unloaded+=Close;
            Loaded+=(_,__)=>{if(((Expander)Content).IsExpanded && !open)Open(this,new RoutedEventArgs());};
        }
        void Open(object sender,RoutedEventArgs e){
            open=true;
            if(Scope.SelectedIndex<0)Scope.SelectedIndex=0;else LoadPlan();
        }
        void Close(object sender,RoutedEventArgs e){
            open=false;ClearLayers();delay.Stop();extract?.Cancel();Preview.Source=null;
            CoverPlan.Clean(scratch);scratch=frame="";match=null;
        }
        void ChangeScope(object sender,SelectionChangedEventArgs e){if(open)LoadPlan();}
        void LoadPlan(){
            try{Set(initialDesign??CoverPlan.Load(Category));initialDesign=null;}
            catch(Exception ex){Set(new CoverPlan());Hint.Text=ex.Message;}
        }
        void Set(CoverPlan value){
            updating=true;ClearLayers();plan=value;
            Fan.IsChecked=value.FanColor;
            WaitBox.SelectedIndex=Array.IndexOf(waits,value.WaitSeconds);
            if(WaitBox.SelectedIndex<0)WaitBox.SelectedIndex=1;
            file=plan.Artwork;
            Mode.SelectedIndex=plan.Mode;Align.SelectedIndex=plan.Align;
            Head.Text=plan.Head;Byline.Text=plan.Byline;
            ColorBox.SelectedIndex=Math.Max(0,Array.IndexOf(colors,plan.Accent));
            updating=false;Paint();
        }
        void Reset(object sender,RoutedEventArgs e){Set(CoverPlan.Default(Category));Hint.Text="点「保存并应用」后恢复默认。";}
        void Edit(object sender,TextChangedEventArgs e)=>Schedule();
        void Change(object sender,SelectionChangedEventArgs e)=>Schedule();
        void Schedule(){
            if(!open || updating)return;
            Apply.IsEnabled=false;delay.Stop();delay.Start();
        }
        async void PickArt(object sender,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="封面模板|*.png;*.jpg;*.jpeg;*.bmp;*.psd;*.psdt;*.psb"};
            if(d.ShowDialog()!=true)return;
            var ext=Path.GetExtension(d.FileName).ToLowerInvariant();
            IsEnabled=false;Hint.Text="正在读取模板…";
            try{
                if(ext.StartsWith(".ps")){
                    var doc=await Task.Run(()=>PhotoshopCover.Open(d.FileName));
                    if(!open)return;
                    ClearLayers();psd=doc;
                    var toggles=new StackPanel();
                    Layers.Children.Add(new ScrollViewer{Content=toggles,MaxHeight=148,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                    toggles.Children.Add(new TextBlock{Text=doc.Editable?"切换图层后按普通模式合成。保存的是当前效果，源文件不变。":"此文件使用 PS 合成图，可在下方添加文字。",TextWrapping=TextWrapping.Wrap});
                    if(doc.Editable){
                        var names=doc.Names;var visible=doc.Visible;
                        for(int i=names.Length-1;i>=0;i--){
                            int index=i;
                            var check=new CheckBox{Content=names[i],IsChecked=visible[i],Margin=new Thickness(2)};
                            check.Click+=async (_,__)=>{visible[index]=check.IsChecked==true;await Composite(doc,(bool[])visible.Clone());};
                            toggles.Children.Add(check);
                        }
                    }
                    await Composite(doc,doc.HasComposite?null:doc.Visible);
                }else{
                    var alpha=await Task.Run(()=>CoverPlan.Transparent(d.FileName));
                    if(!open)return;
                    ClearLayers();file=d.FileName;Mode.SelectedIndex=alpha?3:4;Paint();
                }
            }catch(Exception ex){Hint.Text="导入失败，请导出 PNG 后重试。"+ex.Message;}
            finally{IsEnabled=true;}
        }
        async Task Composite(PhotoshopCover doc,bool[]? visible){
            IsEnabled=false;
            string tmp=CoverPlan.Scratch()+".png";
            try{
                bool alpha=await Task.Run(()=>{
                    using var image=doc.Flatten(visible);
                    image.Save(tmp,System.Drawing.Imaging.ImageFormat.Png);
                    return CoverPlan.Transparent(tmp);
                });
                if(!open||doc!=psd)return;
                if(temporary!="")File.Delete(temporary);
                file=temporary=tmp;Mode.SelectedIndex=alpha?3:4;Paint();
            }catch(Exception ex){Hint.Text="图层合成失败，请重新导入。"+ex.Message;Apply.IsEnabled=false;}
            finally{IsEnabled=true;if(temporary!=tmp)try{File.Delete(tmp);}catch(IOException){}}
        }
        async void PickVideo(object sender,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="本地视频|*.mp4;*.mkv;*.ts;*.flv;*.mov"};
            if(d.ShowDialog()!=true || extract!=null)return;
            await LoadVideo(d.FileName);
        }
        async Task LoadVideo(string video){
            TryFrame.IsEnabled=false;Hint.Text="正在本地抽取画面…";
            using var cts=extract=new CancellationTokenSource();
            var folder=CoverPlan.Scratch();
            try{
                var path=await Task.Run(()=>CoverPlan.Extract(video,folder,cts.Token),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                CoverPlan.Clean(scratch);scratch=folder;frame=path;
                if(!dialog){
                    match=Song?CoverMatch.Song(video,Path.GetFileNameWithoutExtension(video),""):CoverMatch.Preview(video);
                    if(Category==CoverScope.Clip){match.Scope=Category;match.Title=Path.GetFileNameWithoutExtension(video);}
                }
                if(match!=null && match.Scope!=Category)Scope.SelectedIndex=(int)match.Scope;
                Paint();
            }catch(OperationCanceledException){}
            catch(Exception ex){Hint.Text=ex.Message;}
            finally{
                if(scratch!=folder)CoverPlan.Clean(folder);
                extract=null;TryFrame.IsEnabled=true;
            }
        }
        void Paint(){
            if(!open || updating)return;
            delay.Stop();Apply.IsEnabled=false;Preview.Source=null;
            try{
                plan.Mode=Mode.SelectedIndex;plan.Align=Align.SelectedIndex;
                plan.Head=Head.Text.Trim();plan.Byline=Byline.Text.Trim();plan.Accent=colors[ColorBox.SelectedIndex];
                plan.FanColor=Fan.IsChecked==true;
                TryFrame.Visibility=dialog?Visibility.Collapsed:Visibility.Visible;
                Form.Visibility=plan.Mode==0?Visibility.Collapsed:Visibility.Visible;
                Tip.Text=new[]{"沿用原来的自动选帧和封面规则。","视频画面铺满，自动添加标题。","文字和画面分开，适合较长标题。","导入中心透明的 16:9 PNG，视频画面透过相框显示。","导入 JPG 或 PNG 作为固定背景。留空两行文字即可直接使用原图。"}[plan.Mode];
                Hint.Text="";
                if(Category==CoverScope.Recording || Category==CoverScope.Duo || Category==CoverScope.Group)
                    Tip.Text="录播优先使用本场文件夹里的 cover，没有时才使用以下规则。"+Tip.Text;
                if(plan.Mode==0){
                    if(match?.Scope==Category)Hint.Text="已匹配"+match.Kind+" · "+match.Name+"。选模板后可预览。";
                    Apply.IsEnabled=true;return;
                }
                if(plan.Mode>=3 && !File.Exists(file)){Hint.Text="请选择模板图，建议 1280 × 720。";return;}
                var sample=match?.Scope==Category?match:null;
                string who=sample?.Name??(Category==CoverScope.Group?"A-SOUL团综":Category==CoverScope.Duo?"贝拉＆嘉然":"嘉然");
                plan.IsGroup=sample?.IsGroup??(Category==CoverScope.Group||Category==CoverScope.Duo);
                string? fanColor=plan.FanColor?CoverPlan.SupportColor(sample?.Room??"22637261",who,plan.IsGroup):null;
                Swatch.Text=who+"  "+(fanColor??plan.Accent)+(fanColor!=null?" · 应援色":" · 使用所选颜色")+"    标题和日期用白色";
                plan.Kind=sample?.Kind??(Category==CoverScope.Clip?"日常切片":Category==CoverScope.Group?"团播":Category==CoverScope.Duo?"双播":Song?"歌舞切片":"单播");
                plan.Members=sample?.Members??(Category==CoverScope.Group?"贝拉、嘉然、乃琳":Category==CoverScope.Duo?"贝拉、嘉然":who);
                plan.Clock=sample?.Clock??"19:52";
                using var image=plan.Render(frame,file,sample?.Title??(Song?"夏日舞台":"【3D】谁是卧底"),who,sample?.Date??DateTime.Now.ToString("yyyy.MM.dd"),sample?.Room??"22637261");
                using var memory=new MemoryStream();image.Save(memory,System.Drawing.Imaging.ImageFormat.Png);memory.Position=0;
                var result=new BitmapImage();result.BeginInit();result.CacheOption=BitmapCacheOption.OnLoad;result.StreamSource=memory;result.EndInit();result.Freeze();
                Preview.Source=result;Apply.IsEnabled=true;
                Hint.Text=sample!=null?"已匹配"+sample.Kind+" · "+sample.Name+" · "+sample.Members:"示例文案，实际投稿时自动替换。"+(plan.Mode!=4 && frame==""?"试做可换成自己的视频画面。":"");
            }catch(Exception ex){Hint.Text=ex.Message;}
        }
        void Save(object sender,RoutedEventArgs e){
            try{
                Paint();if(!Apply.IsEnabled)return;
                plan.WaitSeconds=waits[WaitBox.SelectedIndex];
                plan.Save(Category,file);file=plan.Artwork;
                if(host!=null){host.DialogResult=true;return;}
                Hint.Text="已保存 · "+((ComboBoxItem)Scope.SelectedItem).Content+" · "+CoverPlan.Choices[plan.Mode]+"。下一次生成自动封面时生效。";
            }catch(Exception ex){Hint.Text=ex.Message;}
        }
    }
}
