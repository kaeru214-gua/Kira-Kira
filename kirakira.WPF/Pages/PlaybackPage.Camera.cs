#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        CameraPath? cameraPath,patchBase;
        int cameraGap;
        void NextCameraGap(object sender,RoutedEventArgs e){
            var gaps=cameraPath?.Gaps;
            if(gaps==null||gaps.Length<2||CameraBusy||exporting||projectBusy)return;
            previewPlayer?.SetPause(true);
            double t=gaps[cameraGap];
            Seek(t);CenterOn(t);
            CameraMessage("待检查 "+(cameraGap/2+1)+" / "+(gaps.Length/2)+" · "+FineTime(t)+" 至 "+FineTime(gaps[cameraGap+1])+"，人物出现后点「从这里补跟」。");
            cameraGap=(cameraGap+2)%gaps.Length;
        }
        ClipLayer? cameraCurve;
        CancellationTokenSource? cameraJob;
        Point? cameraOrigin;
        bool PickingCamera=>CameraPicker.Visibility==Visibility.Visible;
        bool CameraBusy=>PickingCamera||cameraJob!=null;
        bool UsingCamera=>cameraPath!=null&&Portrait.IsChecked==true&&FollowPortrait.IsChecked==true;

        void CameraMessage(string message){
            CameraStatus.Text=message;
            CameraStatus.Visibility=message.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
        void RestoreCamera(CameraPath? path){
            cameraJob?.Cancel();
            cameraJob=null;
            cameraOrigin=null;
            if(CameraPicker.IsMouseCaptured)CameraPicker.ReleaseMouseCapture();
            CameraPicker.Visibility=Visibility.Collapsed;
            patchBase=null;
            cameraGap=0;
            cameraPath=path;
            cameraCurve=path?.AsLayer();
            PickCamera.Content=path==null?"镜头跟踪":"重新框选";
            CheckCamera.Visibility=path!=null&&path.Gaps.Length>0?Visibility.Visible:Visibility.Collapsed;
            PatchCamera.Visibility=ClearCamera.Visibility=path==null?Visibility.Collapsed:Visibility.Visible;
            PortraitHint.Visibility=Portrait.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            PortraitHint.Text=UsingCamera?"亮框内为竖屏成片范围，检查两侧字幕。":FollowPortrait.IsChecked==true?
                "优先跟随已跟踪图层，否则尝试人脸及运动区域。":"1080 × 1920 · 居中保留原画，模糊填充背景";
            string Stamp(double t)=>FineTime(t).TrimEnd('0').TrimEnd('.');
            string note="";
            if(path!=null){
                note=(UsingCamera?"跟踪中 ":"已暂停跟踪 ")+Stamp(path.Start)+" – "+Stamp(path.End)+"。选段外保持边界位置。";
                if(path.LostBefore.HasValue)note+=" 往前至 "+Stamp(path.LostBefore.Value)+" 跟丢。";
                if(path.LostAfter.HasValue)note+=" 往后至 "+Stamp(path.LostAfter.Value)+" 跟丢。";
                if(path.LostBefore.HasValue||path.LostAfter.HasValue)note+=" 未找到时保持原位，请回放检查。";
            }
            if(path!=null&&path.Recoveries>0)note+=" 已找回目标 "+path.Recoveries+" 次。";
            if(path!=null&&path.Gaps.Length>0)
                note=(UsingCamera?"跟踪":"暂停")+" · "+path.Gaps.Length/2+" 处请检查。跟丢时先停住，已找回 "+path.Recoveries+" 次。";
            CameraMessage(note);
            UpdateCameraGuide(cursor);
        }
        void ForgetCamera(object sender,RoutedEventArgs e){
            if(exporting||projectBusy)return;
            FollowPortrait.IsChecked=false;
            RestoreCamera(null);
            Checkpoint();UpdateOutput();
        }
        static void PlaceCameraRect(FrameworkElement item,Rect r){
            Canvas.SetLeft(item,r.Left);Canvas.SetTop(item,r.Top);
            item.Width=r.Width;item.Height=r.Height;
        }
        void UpdateCameraGuide(double time){
            if(!UsingCamera||cameraCurve==null||PickingCamera||Layers.Aspect<=0){
                CameraGuide.Visibility=Visibility.Collapsed;return;
            }
            Rect r=Layers.Picture;
            double width=Math.Min(r.Width,r.Height*9/16);
            double x=r.Left+Math.Max(0,Math.Min(r.Width-width,r.Width*cameraCurve.AtX(time)-width/2));
            CameraGuide.Visibility=Visibility.Visible;
            PlaceCameraRect(CameraView,new Rect(x,r.Top,width,r.Height));
            PlaceCameraRect(CameraLeft,new Rect(r.Left,r.Top,Math.Max(0,x-r.Left),r.Height));
            PlaceCameraRect(CameraRight,new Rect(x+width,r.Top,Math.Max(0,r.Right-x-width),r.Height));
        }
        void BeginCamera(object sender,RoutedEventArgs e){
            if(CameraBusy){RestoreCamera(cameraPath);return;}
            if(exporting||projectBusy)return;
            if(previewPlayer==null||editSession==null||!ValidRange()){
                CameraMessage("请先选择至少 0.5 秒的视频。");return;
            }
            if(Layers.Aspect<=9d/16){CameraMessage("请选择比 9∶16 更宽的原片。");return;}
            if(LayerList.Items.Cast<ClipLayer>().Any(l=>l.Zoom)){
                CameraMessage("当前工程有局部放大，请先移除放大图层再框选原画。");return;
            }
            patchBase=sender==PatchCamera?cameraPath:null;
            if(patchBase!=null&&(cursor<patchBase.Start||cursor>patchBase.End-.5||cursor<left||cursor>=right)){
                patchBase=null;
                CameraMessage("请将播放头移到原跟踪范围内，结尾至少留 0.5 秒。");return;
            }
            StopAudioSample();queuePreview=null;rangePlaying=false;cueStop=null;repeatFrom=null;
            previewPlayer.SetPause(true);
            if(cursor<left||cursor>=right)Seek(left);
            PatchCamera.Visibility=CheckCamera.Visibility=CameraGuide.Visibility=CameraBox.Visibility=ClearCamera.Visibility=Visibility.Collapsed;
            CameraPicker.Visibility=Visibility.Visible;
            CameraPicker.Focus();
            PickCamera.Content="取消框选";
            CameraMessage(patchBase!=null?"请重新框选人物，会保留播放头之前的轨迹。":"在预览里拖框，框住一个人的脸和头发。松开后自动向前后跟踪。");
        }
        void CameraDown(object sender,MouseButtonEventArgs e){
            e.Handled=true;
            var p=e.GetPosition(CameraPicker);
            if(!Layers.Picture.Contains(p)||previewPlayer==null)return;
            if(previewPlayer.IsPlaying){previewPlayer.SetPause(true);CameraMessage("画面已暂停，请重新框选。");return;}
            if(seekPending!=null||lastCrop.Length!=0){CameraMessage("请等画面定位完成后再框选原画。");return;}
            if(CameraPicker.CaptureMouse()){
                cameraOrigin=p;
                CameraBox.Visibility=Visibility.Visible;
                PlaceCameraRect(CameraBox,new Rect(p,p));
            }
        }
        Rect SelectionOnCamera(MouseEventArgs e)=>Rect.Intersect(new Rect(cameraOrigin!.Value,e.GetPosition(CameraPicker)),Layers.Picture);
        void CameraMove(object sender,MouseEventArgs e){
            if(!cameraOrigin.HasValue)return;
            var box=SelectionOnCamera(e);
            if(!box.IsEmpty)PlaceCameraRect(CameraBox,box);
        }
        void CameraLostCapture(object sender,MouseEventArgs e){
            cameraOrigin=null;CameraBox.Visibility=Visibility.Collapsed;
        }
        async void CameraUp(object sender,MouseButtonEventArgs e){
            e.Handled=true;
            if(!cameraOrigin.HasValue)return;
            var box=SelectionOnCamera(e);
            var picture=Layers.Picture;
            CameraPicker.ReleaseMouseCapture();
            if(box.IsEmpty||box.Width<6||box.Height<6){
                CameraMessage("按住鼠标左键拖出一个框，圈住人物的脸和头发。");return;
            }
            var session=editSession;
            if(session==null||projectBusy||exporting||!ValidRange()||previewPlayer==null||previewPlayer.IsPlaying||
                seekPending!=null||cursor<left||cursor>right||lastCrop.Length!=0){
                RestoreCamera(cameraPath);CameraMessage("选段或画面已变动，请重新框选。");return;
            }
            double from=left,until=right,seed=cursor;
            var original=patchBase;
            if(original!=null&&(seed<original.Start||seed>original.End-.5)){
                RestoreCamera(cameraPath);CameraMessage("当前位置不在可补跟的范围内。");return;
            }
            double x=(box.Left-picture.Left)/picture.Width,y=(box.Top-picture.Top)/picture.Height;
            double w=box.Width/picture.Width,h=box.Height/picture.Height;
            var input=source;var server=_playbackServer;var rev=revision;
            CameraPicker.Visibility=Visibility.Collapsed;
            PickCamera.Content="取消跟踪";
            CameraMessage("正在分析人物移动，可随时取消…");
            using var job=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            cameraJob=job;
            var progress=new Progress<int>(percent=>{
                if(cameraJob==job&&session==editSession&&rev==revision)
                    CameraMessage("镜头跟踪 "+percent+"% · 可随时取消");
            });
            CameraPath? found=null;
            string? error=null;
            try{
                found=await Task.Run(()=>{
                    var clip=input.Dvr&&server!=null?server.EditorSource():input;
                    try{
                        if(original==null)return CameraPath.Analyze(clip.Path,from,until,seed,x,y,w,h,job.Token,progress);
                        var tail=CameraPath.Analyze(clip.Path,seed,original.End,seed,x,y,w,h,job.Token,progress);
                        return original.ReplaceTail(tail);
                    }
                    finally{if(clip.Path!=input.Path)RemoveSnapshot(clip);}
                },job.Token);
            }catch(Exception ex){error=ex.Message;}
            if(cameraJob!=job)return;
            cameraJob=null;
            if(job.IsCancellationRequested||editSession!=session||rev!=revision||projectBusy||exporting||left!=from||right!=until){
                RestoreCamera(cameraPath);return;
            }
            if(LayerList.Items.Cast<ClipLayer>().Any(l=>l.Zoom)){
                RestoreCamera(cameraPath);CameraMessage("工程有局部放大，请先移除放大图层。");return;
            }
            if(found==null){
                RestoreCamera(cameraPath);CameraMessage((cameraPath==null?"":"保留原轨迹。")+error);return;
            }
            Portrait.IsChecked=FollowPortrait.IsChecked=true;
            RestoreCamera(found);
            Checkpoint();UpdateOutput();
        }
    }
}
