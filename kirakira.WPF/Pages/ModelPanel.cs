using System.Linq;
using System.Threading;
using CliWrap;
using CliWrap.Buffered;
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    internal sealed class ModelPanel:ScrollViewer
    {
        readonly TextBlock[] status=new TextBlock[5];
        readonly TextBlock runtime;
        readonly Button[] action=new Button[5],remove=new Button[5];
        readonly DispatcherTimer timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(500)};
        internal static string Occupancy(){
            long Bytes(string path){
                try{return File.Exists(path)?new FileInfo(path).Length:0;}catch(Exception){return 0;}
            }
            long Files(string path,string pattern){
                try{return Directory.EnumerateFiles(path,pattern).Sum(Bytes);}catch(Exception){return 0;}
            }
            double M(long bytes)=>bytes/1048576d;
            var models=Enumerable.Range(0,4).Sum(i=>Bytes(ModelDepot.Existing(i)));
            var recognition=Files(Path.Combine(ModelDepot.Home,"Recognition-v1"),"*.cache");
            var temp=Path.GetTempPath();
            var proxy=Files(temp,"kirakira-proxy-*.mp4");
            var sound=Files(temp,"kira-*.wav")+Files(temp,"kirakira-*.wav");
            return $"可选模型 {M(models):0.#} MiB   ·   识别缓存 {M(recognition):0.#} MiB\n轻量预览 {M(proxy):0.#} MiB   ·   临时音频 {M(sound):0.#} MiB";
        }
        internal static async Task<string> MeasureEncoder(CancellationToken ct){
            if(LocalInference.Recording||VideoCompressService.IsRunning||VideoCompressService.Recognizing)
                return "录制、识别或压制正在运行，请等任务结束再测速。";
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(25));
            async Task<double> Speed(string codec){
                var args=new[]{"-nostdin","-loglevel","error","-f","lavfi","-i","testsrc2=size=1280x720:rate=30",
                    "-frames:v","90","-an","-c:v",codec,"-threads","2","-preset",codec=="h264_nvenc"?"p4":"veryfast","-f","null","-"};
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var result=await Cli.Wrap(VideoCompressService.FfmpegPath).WithArguments(args)
                    .WithValidation(CommandResultValidation.None).ExecuteBufferedAsync(limit.Token).ConfigureAwait(false);
                return result.ExitCode==0?90/Math.Max(.001,watch.Elapsed.TotalSeconds):0;
            }
            var gpu=await Speed("h264_nvenc");
            if(LocalInference.Recording||VideoCompressService.IsRunning||VideoCompressService.Recognizing)
                return "检测到新的处理任务，已停止测速。";
            var cpu=await Speed("libx264");
            string Fps(double fps)=>fps>0?$"{fps:0.#} 帧/秒":"未通过";
            var advice=gpu<=0&&cpu<=0?"请检查内置编码器。":
                gpu<=0?"显卡测速未通过，可使用处理器。":cpu<=0?"处理器测速未通过，可试显卡。":
                gpu>cpu*1.1?"本次显卡更快。":cpu>gpu*1.1?"本次处理器更快，长片可用显卡减轻处理器负担。":"两种方式的短片耗时接近。";
            return $"720p 合成样片（90 帧，含启动耗时）\n显卡 NVENC {Fps(gpu)}   ·   处理器 {Fps(cpu)}\n"+advice+"仅供参考，不改变压制设置。";
        }
        public ModelPanel()
        {
            var panel=new StackPanel{Margin=new Thickness(24)};
            Content=panel;
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            TextBlock Label(string s,int size){
                var t=new TextBlock{Text=s,FontSize=size,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,8)};
                t.SetResourceReference(TextBlock.ForegroundProperty,"MacTextPrimaryBrush");
                panel.Children.Add(t);return t;
            }
            Label("模型管理",26);
            var light=new CheckBox{Content="低配置模式 · 限制转写线程和显存，空闲 10 秒释放摘要模型",IsChecked=LocalInference.Light,Margin=new Thickness(0,3,0,9)};
            panel.Children.Add(light);
            light.Click+=(_,__)=>{try{LocalInference.SetLight(light.IsChecked==true);}catch(Exception ex){light.IsChecked=LocalInference.Light;MessageBox.Show(ex.Message);}};
            var hardware=Label("检测千问加速设备…",14);
            runtime=Label(LocalInference.Status,13);
            Label("识别优先，后台压制自动等待。小显存显卡优先分担少量层，显存不足或加速失败时改用处理器。连续摘要共用一次加载，默认空闲 30 秒后释放。转写与摘要结果在本机加密缓存 7 天。中断后用相同选区和模型重新识别，可复用已完成的片段。",13);
            var disk=Label("计算本机文件大小…",13);
            var inspect=new Button{Content="重新检测性能与占用",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,5,12,5),Margin=new Thickness(0,0,0,6)};
            panel.Children.Add(inspect);
            async Task InspectHardwareAsync(){
                if(!inspect.IsEnabled)return;
                inspect.IsEnabled=false;
                try{hardware.Text=await Task.Run(LocalInference.Report);disk.Text=await Task.Run(Occupancy);}
                catch(Exception){hardware.Text="设备检测未完成，仍可使用基础转写。";}
                finally{inspect.IsEnabled=true;}
            }
            inspect.Click+=async(_,__)=>await InspectHardwareAsync();
            var speed=new Button{Content="测试压制速度",ToolTip="用内置 720p 样片对比显卡和处理器，不读取你的录像",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,5,12,5)};
            panel.Children.Add(speed);
            var measured=Label("测速只用合成画面，不保存视频。",13);
            CancellationTokenSource? probe=null;
            Unloaded+=(_,__)=>probe?.Cancel();
            speed.Click+=async(_,__)=>{
                if(probe!=null){probe.Cancel();return;}
                using var job=new CancellationTokenSource();
                probe=job;speed.Content="取消测速";measured.Text="正在测试显卡和处理器…";
                try{measured.Text=await MeasureEncoder(job.Token);}
                catch(OperationCanceledException){measured.Text=job.IsCancellationRequested?"测速已取消。":"测速超时。";}
                catch(Exception){measured.Text="测速未完成，请检查内置压制工具。";}
                finally{probe=null;speed.Content="测试压制速度";}
            };
            var clear=new Button{Content="清除识别缓存",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,5,12,5)};
            panel.Children.Add(clear);
            clear.Click+=async(s,e)=>{
                clear.IsEnabled=false;
                try{await Task.Run(RecognitionCache.Clear);clear.Content="已清除识别缓存";disk.Text=await Task.Run(Occupancy);}
                catch(Exception){clear.Content="清除失败，点击重试";}
                finally{clear.IsEnabled=true;}
            };
            Loaded+=async(s,e)=>{
                await InspectHardwareAsync();
            };
            var cores=Environment.ProcessorCount;
            Label($"本机 {cores} 个逻辑处理器  ·  "+(cores<6?"建议使用内置基础转写，精细复听仅用于短片段。":cores<12?"推荐增强转写，复听时再选精细模型。":"推荐增强转写和智能摘要，长录播可分段分析。"),14);
            Label("基础语音识别已内置。录制模式会自动准备离线 Python 环境。观看模式不启动该环境。可选模型保存在当前用户目录，升级后继续使用。",14);
            Label("Whisper 和摘要模型优先使用官方源，连接失败自动尝试国内镜像。人声分离使用 PyTorch 官方源。",13);
            string[] notes={"提高离线语音识别精度","复杂外语、歌词复听，计算量较大","用本机生成精华摘要","分离歌曲伴奏，需录制环境","内置离线安装包，供人声、动作和声纹分析使用"};
            for(int j=0;j<5;j++){
                int i=j;
                var box=new DockPanel{Margin=new Thickness(0,16,0,0)};
                panel.Children.Add(box);
                Button Add(string label){
                    var b=new Button{Content=label,Padding=new Thickness(12,5,12,5),Margin=new Thickness(5,0,0,0)};
                    DockPanel.SetDock(b,Dock.Right);box.Children.Add(b);return b;
                }
                remove[i]=Add("删除");action[i]=Add("下载");
                var name=new TextBlock{Text=ModelDepot.Titles[i],FontSize=16,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
                name.SetResourceReference(TextBlock.ForegroundProperty,"MacTextPrimaryBrush");
                box.Children.Add(name);
                Label(notes[i],13).Opacity=.75;
                status[i]=Label("",13);
                action[i].Click+=async(s,e)=>{
                    if(ModelDepot.Running(i))ModelDepot.Pause(i);
                    else await ModelDepot.Start(i);
                    Refresh();
                };
                remove[i].Click+=async(s,e)=>{
                    if(MessageBox.Show("删除 "+ModelDepot.Titles[i]+"？录播文件不受影响。","模型管理",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                    try{await ModelDepot.DeleteAsync(i);}
                    catch(Exception ex){ModelDepot.State[i]=ex.Message;}
                    Refresh();
                };
            }
            Label(ModelDepot.Home,12).Opacity=.65;
            timer.Tick+=(s,e)=>Refresh();
            Loaded+=async(s,e)=>{Refresh();timer.Start();await InspectHardwareAsync();};
            Unloaded+=(s,e)=>timer.Stop();
        }
        void Refresh(){
            runtime.Text=LocalInference.Status;
            for(int i=0;i<5;i++){
                bool active=ModelDepot.Running(i),installed=ModelDepot.Installed(i);
                bool paused=i!=4&&File.Exists(Path.Combine(ModelDepot.Home,ModelDepot.Names[i]+".partial"));
                status[i].Text=i==4&&!RecordingModeSettings.AutoRecordEnabled?(installed?"观看模式 · 已停用":"切换至录制模式时自动准备"):ModelDepot.State[i]??(installed?"已安装":paused?"已暂停":i==4?"观看模式下不启用":"未下载");
                action[i].Content=active?(i==4?"取消":"暂停"):installed?"已安装":i==4?"准备":paused?"继续":"下载";
                action[i].IsEnabled=active||(!installed&&(i<3||RecordingModeSettings.AutoRecordEnabled));
                remove[i].IsEnabled=!active&&(installed||paused)&&!(i==4&&(RecordingModeSettings.AutoRecordEnabled||ModelDepot.Running(3)));
            }
        }
    }
}

