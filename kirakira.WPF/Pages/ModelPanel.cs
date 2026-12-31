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
            var hardware=Label("检测千问加速设备…",14);
            runtime=Label(LocalInference.Status,13);
            Label("连续摘要共用一次加载，空闲 30 秒后释放。转写与摘要结果在本机加密缓存 7 天。中断后用相同选区和模型重新识别，可复用已完成的片段。",13);
            var clear=new Button{Content="清除识别缓存",HorizontalAlignment=HorizontalAlignment.Left,Padding=new Thickness(12,5,12,5)};
            panel.Children.Add(clear);
            clear.Click+=async(s,e)=>{
                clear.IsEnabled=false;
                try{await Task.Run(RecognitionCache.Clear);clear.Content="已清除识别缓存";}
                catch(Exception){clear.Content="清除失败，点击重试";}
                finally{clear.IsEnabled=true;}
            };
            Loaded+=async(s,e)=>{
                var plan=await Task.Run(LocalInference.Detect);
                hardware.Text="千问摘要 · "+plan+"（检测时）";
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
            Loaded+=(s,e)=>{Refresh();timer.Start();};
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

