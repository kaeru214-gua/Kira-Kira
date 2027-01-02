using System;
using System.Windows.Controls;
using kirakira.WPF.Services;

namespace kirakira.WPF.Controls
{
    public sealed class UploadPauseButton : Button
    {
        static event Action? Changed;
        public UploadPauseButton(){
            ToolTip="暂停自动和手动上传。当前请求会完成，已提交的稿件不受影响。重启后恢复。";
            Loaded+=(_,__)=>{Changed-=Refresh;Changed+=Refresh;Refresh();};
            Unloaded+=(_,__)=>Changed-=Refresh;
            Click+=(_,__)=>{
                BiliUploadService.SetPaused(!BiliUploadService.TransfersPaused);
                Changed?.Invoke();
                if(!BiliUploadService.TransfersPaused)BiliUploadQueue.Instance.Wake();
            };
        }
        void Refresh(){
            if(!Dispatcher.CheckAccess()){
                if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(Refresh));
                return;
            }
            Content=BiliUploadService.TransfersPaused?"继续全部上传":"暂停全部上传";
        }
    }
}
