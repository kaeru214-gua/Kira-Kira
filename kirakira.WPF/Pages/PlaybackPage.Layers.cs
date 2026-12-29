#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;
using Microsoft.Win32;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        void ResetLayers()
        {
            Layers.ClearLayers();
            Layers.Error=message=>ClipHint.Text=message;
            Layers.Selected=item=>LayerList.SelectedItem=item;
            LayerList.Items.Clear();
            LayerTools.Visibility=Visibility.Collapsed;
            LayerTip.Text="在预览中拖动，滚轮缩放贴纸";
        }

        async void ImportVideo(object sender,RoutedEventArgs e)
        {
            if(editSession==null || exporting)return;
            var dialog=new OpenFileDialog{Filter="本地视频|*.mp4;*.flv;*.mkv;*.mov;*.webm;*.ts;*.m4v;*.avi"};
            if(dialog.ShowDialog()!=true)return;
            if(source.Duration>0 && MessageBox.Show("换视频会清空当前选段和贴纸，继续吗？","打开本地视频",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
            var session=editSession;
            try{
                var path=dialog.FileName;
                var meta=await Task.Run(()=>MediaProbe.Probe(path));
                if(editSession!=session || exporting)return;
                if(meta==null || meta.Width<=0 || meta.DurationSec<1)throw new InvalidDataException("无法读取视频或视频不足 1 秒。");
                var file=new TimelineClip{Anchor="本地",Title=Path.GetFileNameWithoutExtension(path),Date=File.GetLastWriteTime(path),PathName=path};
                if(!editingLocal){editingLocal=true;fromTools=false;EditorTitle.Text="本地剪辑";}
                Sessions.Visibility=Visibility.Visible;
                Sessions.ItemsSource=new[]{file}.Concat(Sessions.Items.OfType<TimelineClip>().Where(x=>x.PathName!=path)).ToArray();
                Sessions.SelectedIndex=0;
            }catch(Exception ex){if(editSession==session)ClipHint.Text=ex.Message;}
        }

        async void ImportLayers(object sender,RoutedEventArgs e)
        {
            if(exporting || editSession==null)return;
            if(source.Duration<=0){ClipHint.Text="请先打开视频或选择场次。";return;}
            var dialog=new OpenFileDialog{Multiselect=true,Filter=(sender as Button)?.Tag as string=="sub"?
                "字幕文件|*.ass;*.srt":"图片、动图和贴纸|*.gif;*.png;*.jpg;*.jpeg;*.webp;*.bmp"};
            if(dialog.ShowDialog()!=true)return;
            int req=revision;
            foreach(var path in dialog.FileNames){
                try{
                    var data=await Task.Run(()=>ClipLayer.Read(path));
                    if(req!=revision || exporting)return;
                    if(data.Caption && WithComments.IsChecked==true && path.Equals(commentFile,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("该文件已作为弹幕加载。");
                    if(!data.Caption){
                        data.X+=.045*(LayerList.Items.Count%7);
                        data.Y+=.04*(LayerList.Items.Count%7);
                        Layers.Resize(data,data.Width);
                    }
                    Layers.Add(data);LayerList.Items.Add(data);
                    LayerTools.Visibility=Visibility.Visible;LayerList.SelectedItem=data;
                    ClipHint.Text=data.Caption?"按原视频时间显示字幕。字幕以切片为起点时，点「从入点」。":"在预览中拖动贴纸，用滚轮调整大小。";
                }catch(Exception ex){if(req==revision)ClipHint.Text=ex.Message;return;}
            }
        }

        void SelectLayer(object sender,SelectionChangedEventArgs e)
        {
            if(!(LayerList.SelectedItem is ClipLayer item))return;
            OnlyRange.Visibility=item.Caption?Visibility.Collapsed:Visibility.Visible;
            StartCaption.Visibility=item.Caption?Visibility.Visible:Visibility.Collapsed;
            LayerTip.Text=item.End>0?FineTime(item.Start)+" – "+FineTime(item.End):item.Start>0?"从 "+FineTime(item.Start)+" 开始":"全程 · 原视频时间";
        }

        void LayerAction(object sender,RoutedEventArgs e)
        {
            if(exporting || !(LayerList.SelectedItem is ClipLayer item))return;
            switch(((Button)sender).Tag){
                case "range":
                    if(!ValidRange()){ClipHint.Text="请先选好起止点。";return;}
                    item.Start=left;item.End=right;break;
                case "offset":item.Start=left;item.End=0;break;
                case "all":item.Start=item.End=0;break;
                case "reset":
                    item.X=item.Caption?0:.06;item.Y=item.Caption?0:.08;
                    if(!item.Caption)Layers.Resize(item,.22);
                    break;
                case "remove":
                    Layers.Remove(item);LayerList.Items.Remove(item);
                    if(LayerList.Items.Count>0)LayerList.SelectedIndex=LayerList.Items.Count-1;
                    else ResetLayers();
                    return;
            }
            Layers.Refresh(item);
            SelectLayer(sender,null!);
        }
    }
}
