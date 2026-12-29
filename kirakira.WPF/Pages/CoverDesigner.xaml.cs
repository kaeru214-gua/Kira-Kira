using System;
using System.IO;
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
        readonly string[] colors={"#FFCB62","#FF99B3","#6DFFE5","#FFFFFF"};
        readonly DispatcherTimer delay=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(190)};
        CoverPlan plan=new CoverPlan();
        string file="",scratch="",frame="";
        bool updating,open;
        CancellationTokenSource? extract;
        bool Song=>Scope.SelectedIndex==1;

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
            open=false;delay.Stop();extract?.Cancel();Preview.Source=null;
            CoverPlan.Clean(scratch);scratch=frame="";
        }
        void ChangeScope(object sender,SelectionChangedEventArgs e){if(open)LoadPlan();}
        void LoadPlan(){
            try{Set(CoverPlan.Load(Song));}
            catch(Exception ex){Set(new CoverPlan());Hint.Text=ex.Message;}
        }
        void Set(CoverPlan value){
            updating=true;plan=value;file=plan.Artwork;
            Mode.SelectedIndex=plan.Mode;Align.SelectedIndex=plan.Align;
            Head.Text=plan.Head;Byline.Text=plan.Byline;
            ColorBox.SelectedIndex=Math.Max(0,Array.IndexOf(colors,plan.Accent));
            updating=false;Paint();
        }
        void Reset(object sender,RoutedEventArgs e){Set(new CoverPlan());Hint.Text="点「保存并应用」后恢复默认。";}
        void Edit(object sender,TextChangedEventArgs e)=>Schedule();
        void Change(object sender,SelectionChangedEventArgs e)=>Schedule();
        void Schedule(){
            if(!open || updating)return;
            Apply.IsEnabled=false;delay.Stop();delay.Start();
        }
        void PickArt(object sender,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="模板图片|*.png;*.jpg;*.jpeg"};
            if(d.ShowDialog()!=true)return;
            file=d.FileName;
            if(Mode.SelectedIndex<3)Mode.SelectedIndex=Path.GetExtension(file).ToLowerInvariant()==".png"?3:4;
            Paint();
        }
        async void PickVideo(object sender,RoutedEventArgs e){
            var d=new OpenFileDialog{Filter="本地视频|*.mp4;*.mkv;*.ts;*.flv;*.mov"};
            if(d.ShowDialog()!=true || extract!=null)return;
            TryFrame.IsEnabled=false;Hint.Text="正在本地抽取画面…";
            using var cts=extract=new CancellationTokenSource();
            var folder=CoverPlan.Scratch();
            try{
                var path=await Task.Run(()=>CoverPlan.Extract(d.FileName,folder,cts.Token),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                CoverPlan.Clean(scratch);scratch=folder;frame=path;Paint();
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
                Pick.Visibility=plan.Mode>=3?Visibility.Visible:Visibility.Collapsed;
                TryFrame.Visibility=plan.Mode==4?Visibility.Collapsed:Visibility.Visible;
                Form.Visibility=plan.Mode==0?Visibility.Collapsed:Visibility.Visible;
                Tip.Text=new[]{"沿用原来的自动选帧和封面规则。","视频画面铺满，自动添加标题。","文字和画面分开，适合较长标题。","导入中心透明的 16:9 PNG，视频画面透过相框显示。","导入 JPG 或 PNG 作为固定背景。留空两行文字即可直接使用原图。"}[plan.Mode];
                Hint.Text="";
                if(plan.Mode==0){Apply.IsEnabled=true;return;}
                if(plan.Mode>=3 && !File.Exists(file)){Hint.Text="请选择模板图，建议 1280 × 720。";return;}
                using var image=plan.Render(frame,file,Song?"夏日舞台":"谁是卧底","嘉然",DateTime.Now.ToString("yyyy.MM.dd"),"22637261");
                using var memory=new MemoryStream();image.Save(memory,System.Drawing.Imaging.ImageFormat.Png);memory.Position=0;
                var result=new BitmapImage();result.BeginInit();result.CacheOption=BitmapCacheOption.OnLoad;result.StreamSource=memory;result.EndInit();result.Freeze();
                Preview.Source=result;Apply.IsEnabled=true;
                Hint.Text="示例文案，实际投稿时自动替换。"+(plan.Mode!=4 && frame==""?"试做可换成自己的视频画面。":"");
            }catch(Exception ex){Hint.Text=ex.Message;}
        }
        void Save(object sender,RoutedEventArgs e){
            try{
                Paint();if(!Apply.IsEnabled)return;
                plan.Save(Song,file);file=plan.Artwork;
                Hint.Text="已保存 · "+(Song?"歌舞切片":"直播录播")+" · "+CoverPlan.Choices[plan.Mode]+"。下一次生成自动封面时生效。";
            }catch(Exception ex){Hint.Text=ex.Message;}
        }
    }
}
