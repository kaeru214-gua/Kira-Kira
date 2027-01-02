#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using kirakira.WPF.Services;
using Microsoft.Win32;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        void ResetLayers()
        {
            laneItem=null;
            if(LaneSurface.IsMouseCaptured)LaneSurface.ReleaseMouseCapture();
            StopSounds();Layers.EndEditor=null;
            Layers.ClearLayers();
            Layers.Error=message=>ClipHint.Text=message;
            Layers.Selected=item=>{LayerList.SelectedItem=item;LayerList.ScrollIntoView(item);};
            Layers.Scaled=SyncScale;
            dragging=null;
            LayerList.Items.Clear();
            LayerTools.Visibility=Visibility.Collapsed;
            LayerTip.Text="从素材库拖到预览中";
        }

        async void ImportVideo(object sender,RoutedEventArgs e)
        {
            if(editSession==null || exporting)return;
            var dialog=new OpenFileDialog{Filter="本地视频|*.mp4;*.flv;*.mkv;*.mov;*.webm;*.ts;*.m4v;*.avi"};
            if(dialog.ShowDialog()!=true)return;
            await ImportSourceAsync(dialog.FileName);
        }

        bool importingSource;
        async Task ImportSourceAsync(string path){
            if(importingSource||exporting||projectBusy||editSession==null||songEdit!=null)return;
            if(source.Duration>0 && MessageBox.Show("切换视频会关闭当前剪辑。请确认已保存所需内容，继续吗？","打开本地视频",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
            var session=editSession;
            try{
                importingSource=true;
                var original=selectedFile;
                var meta=await Task.Run(()=>MediaProbe.Probe(path));
                if(editSession!=session || exporting || projectBusy || original!=selectedFile)return;
                if(meta==null || meta.Width<=0 || meta.DurationSec<1)throw new InvalidDataException("无法读取视频或视频不足 1 秒。");
                var file=new TimelineClip{Anchor="本地",Title=Path.GetFileNameWithoutExtension(path),Date=File.GetLastWriteTime(path),PathName=path};
                if(!editingLocal){editingLocal=true;fromTools=false;EditorTitle.Text="本地剪辑";}
                Sessions.Visibility=Visibility.Visible;
                Sessions.ItemsSource=new[]{file}.Concat(Sessions.Items.OfType<TimelineClip>().Where(x=>x.PathName!=path)).ToArray();
                Sessions.SelectedIndex=0;
            }catch(Exception ex){if(editSession==session)ClipHint.Text=ex.Message;}
            finally{importingSource=false;}
        }

        const string AssetFormat="KiraKira.ClipAsset";
        sealed class Asset {
            internal readonly ClipLayer Data;
            public string PathName=>Data.FileName;
            public string Name=>Data.ToString();
            public string Badge=>Poster==null?Path.GetExtension(PathName).TrimStart('.').ToUpperInvariant():"";
            public System.Windows.Media.Imaging.BitmapSource? Poster { get; }
            internal Asset(ClipLayer data):this(data,true){}
            internal Asset(ClipLayer data,bool thumbnail){Data=data;if(thumbnail)Poster=LayerCanvas.Thumbnail(data);}
        }
        Asset? dragging;
        Point press;
        bool scaling;

        async void ImportLayers(object sender,RoutedEventArgs e)
        {
            if(exporting || editSession==null)return;
            var dialog=new OpenFileDialog{Multiselect=true,Filter=(sender as Button)?.Tag as string=="pip"?"画中画视频|*.mp4;*.mkv;*.mov;*.webm;*.flv;*.ts;*.m4v;*.avi":(sender as Button)?.Tag as string=="sub"?
                "字幕文件|*.ass;*.srt":"图片、动图和贴纸|*.gif;*.png;*.jpg;*.jpeg;*.webp;*.bmp"};
            if(dialog.ShowDialog()==true)await ReadAssets(dialog.FileNames,null);
        }

        async Task ReadAssets(string[] files,Point? drop){
            var session=editSession;
            int req=revision;
            if(session==null || exporting)return;
            int failed=0;
            foreach(var path in files){
                try{
                    if(!File.Exists(path))throw new IOException("请拖入文件，不能拖入文件夹。");
                    var asset=Library.Items.OfType<Asset>().FirstOrDefault(a=>a.PathName.Equals(path,StringComparison.OrdinalIgnoreCase));
                    if(asset==null){
                        asset=await Task.Run(()=>new Asset(ClipLayer.Read(path)));
                        if(session!=editSession || exporting || req!=revision)return;
                        Library.Items.Add(asset);
                    }
                    Library.SelectedItem=asset;Library.ScrollIntoView(asset);
                    LibraryTip.Text="拖到画面，或点 ＋ 添加";
                    if(drop.HasValue)PlaceAsset(asset,drop);
                }catch(Exception ex){
                    if(editSession!=session || req!=revision)return;
                    failed++;ClipHint.Text=Path.GetFileName(path)+" · "+ex.Message;
                }
            }
            if(failed==0 && !drop.HasValue)ClipHint.Text="已导入素材库。拖到画面或点 ＋ 后才会加入成片。";
        }

        void PlaceAsset(Asset asset,Point? point){
            if(editSession==null || exporting)return;
            if(source.Duration<=0){ClipHint.Text="请先打开视频或选择场次。";return;}
            var data=asset.Data.Copy();
            if(!File.Exists(data.FileName)){ClipHint.Text="找不到素材，请重新导入。";return;}
            if(data.Caption && WithComments.IsChecked==true && data.FileName.Equals(commentFile,StringComparison.OrdinalIgnoreCase)){
                ClipHint.Text="该文件已作为弹幕加载。";return;
            }
            if(data.Sound){
                data.Start=Math.Min(left,Math.Max(0,source.Duration-.1));
                data.End=Math.Min(source.Duration,data.Start+data.SoundLength);
            }else if(!data.Caption){
                if(data.VideoOverlay){
                    data.Start=left;
                    data.End=Math.Min(source.Duration,left+data.Loop);
                }
                data.X+=.045*(LayerList.Items.Count%7);data.Y+=.04*(LayerList.Items.Count%7);
                Layers.Resize(data,data.Width);
            }
            if(point.HasValue)Layers.PutAt(data,point.Value);
            Layers.Add(data);LayerList.Items.Add(data);LayerList.SelectedItem=data;
            LayerList.ScrollIntoView(data);
            ClipHint.Text=data.VideoOverlay?"画中画默认静音，从选段起点播放，拉长后循环。可拖动、缩放或置前。":data.Sound?"音频从选段起点开始。专业模式下可调整音量、淡入淡出和时间。":data.Caption?"字幕按原视频时间显示。点「从入点」可从片段起点计时，出现后可拖动。":"拖动画面中的素材定位，滚轮缩放。选中图层按 Delete 只删这一层。";
        }
        void InsertAsset(object sender,RoutedEventArgs e){
            if(sender is Button button && button.DataContext is Asset asset)PlaceAsset(asset,null);
            else if(sender==Library && Library.SelectedItem is Asset selected && e.OriginalSource is FrameworkElement view && view.DataContext==selected && !FromButton(view))PlaceAsset(selected,null);
        }
        static bool FromButton(DependencyObject? node){
            while(node is System.Windows.Media.Visual){
                if(node is Button)return true;
                if(node is ListBoxItem)break;
                node=System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            return false;
        }
        void AssetDown(object sender,MouseButtonEventArgs e){
            press=e.GetPosition(Library);
            dragging=e.OriginalSource is FrameworkElement fe && !FromButton(fe)?fe.DataContext as Asset:null;
        }
        void AssetMove(object sender,MouseEventArgs e){
            if(e.LeftButton!=MouseButtonState.Pressed){dragging=null;return;}
            if(dragging==null || exporting)return;
            var delta=e.GetPosition(Library)-press;
            if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            var asset=dragging;dragging=null;
            try{DragDrop.DoDragDrop(Library,new DataObject(AssetFormat,asset.PathName),DragDropEffects.Copy);}
            catch(System.Runtime.InteropServices.COMException){ClipHint.Text="拖动中断，可点素材旁的 ＋ 添加。";}
        }
        void AssetOver(object sender,DragEventArgs e){
            bool ok=!exporting && editSession!=null && (e.Data.GetDataPresent(DataFormats.FileDrop) ||
                (sender==PreviewArea && e.Data.GetDataPresent(AssetFormat)));
            e.Effects=ok?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        }
        async void AssetDrop(object sender,DragEventArgs e){
            e.Handled=true;
            if(exporting||editSession==null)return;
            Point? point=sender==PreviewArea?e.GetPosition(Layers):null;
            if(e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            {
                if(projectBusy||importingSource)return;
                var videos=paths.Where(p=>TimelineInput.Kind(p)=="video").ToArray();
                if(paths.Any(p=>TimelineInput.Kind(p)=="mix")){
                    if(paths.Length!=1||!editingLocal||songEdit!=null)ClipHint.Text="请在本地剪辑中单独拖入一个混剪工程。";
                    else MultiVideo(paths);
                    return;
                }
                if(paths.Any(p=>TimelineInput.Kind(p)=="project")){
                    if(paths.Length!=1||!editingLocal||songEdit!=null)ClipHint.Text="请在本地剪辑中单独拖入一个工程。";
                    else if(CommitOpenCue())LoadDocument(paths[0]);
                    return;
                }
                if(videos.Length>0){
                    if(songEdit!=null||!editingLocal){ClipHint.Text="请从工具箱打开时间轴剪辑导入原视频。";return;}
                    if(videos.Length!=paths.Length){ClipHint.Text="先单独拖入视频，再添加字幕或贴纸。";return;}
                    if(videos.Length>12){ClipHint.Text="混剪每次最多 12 段。";return;}
                    if(videos.Length==1)await ImportSourceAsync(videos[0]);
                    else MultiVideo(videos);
                    return;
                }
                if(source.Duration<=0){ClipHint.Text="先拖入原视频，再添加图片、音频或字幕。";return;}
                await ReadAssets(paths,point);
            }
            else if(point!=null && e.Data.GetData(AssetFormat) is string path &&
                    Library.Items.OfType<Asset>().FirstOrDefault(a=>a.PathName==path) is Asset asset)
                PlaceAsset(asset,point);
        }
        void RemoveAsset(object sender,RoutedEventArgs e){
            if(sender is Button {DataContext:Asset asset})ForgetAsset(asset);
        }
        void ForgetAsset(Asset asset){
            if(exporting)return;
            Checkpoint();
            Library.Items.Remove(asset);
            Checkpoint();
            if(Library.Items.Count==0)LibraryTip.Text="拖入文件，或点上方导入";
            ShowEditSuccess("已移除，按 Ctrl+Z 撤销。原文件和画面图层仍保留。");
        }
        void LibraryKey(object sender,KeyEventArgs e){
            if(exporting||Library.SelectedItem is not Asset asset)return;
            if(e.Key==Key.Enter){PlaceAsset(asset,null);e.Handled=true;}
            if(e.Key==Key.Delete){
                ForgetAsset(asset);e.Handled=true;
            }
        }
        void LayerKey(object sender,KeyEventArgs e){
            if(Keyboard.Modifiers==ModifierKeys.Control&&(e.Key==Key.Up||e.Key==Key.Down)&&
               !exporting&&!projectBusy&&LayerList.SelectedItem is ClipLayer moving){
                e.Handled=true;
                int index=LayerList.SelectedIndex,to=index+(e.Key==Key.Up?-1:1);
                if(to<0||to>=LayerList.Items.Count||moving.Pinned||moving.Mask||moving.Zoom||!CommitOpenCue())return;
                Checkpoint();Layers.MoveLayer(index,to);
                LayerList.Items.RemoveAt(index);LayerList.Items.Insert(to,moving);
                LayerList.SelectedItem=moving;LayerList.ScrollIntoView(moving);DrawLanes();Checkpoint();return;
            }
            if(e.Key==Key.Delete && !exporting && LayerList.SelectedItem is ClipLayer item){RemoveLayer(item);e.Handled=true;}
        }
        void RemoveLayer(ClipLayer item){
            if(item.Pinned){ClipHint.Text="请先解锁图层再移除。";return;}
            int index=LayerList.Items.IndexOf(item);
            if(index<0)return;
            if(item==cueLayer)ClearCueSelection();
            StopSound(item);Layers.Remove(item);LayerList.Items.RemoveAt(index);DrawLanes();
            if(LayerList.SelectedIndex<0 && LayerList.Items.Count>0)LayerList.SelectedIndex=Math.Min(index,LayerList.Items.Count-1);
            ShowEditSuccess("已移除图层，素材库和原文件仍保留。");
        }
        void SyncScale(ClipLayer item){
            scaling=true;LayerScale.Value=item.Width*100;scaling=false;
        }
        void ScaleLayer(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(!scaling && !exporting && LayerList?.SelectedItem is ClipLayer item && !item.Caption && !item.Sound && !item.Zoom)
                Layers.ScaleAtCenter(item,e.NewValue/100);
        }

        void SelectLayer(object sender,SelectionChangedEventArgs e)
        {
            if(Layers.EndEditor!=LayerList.SelectedItem)Layers.EndEditor=null;
            Layers.Highlight(LayerList.SelectedItem as ClipLayer);
            SyncCaptionSelection();
            SyncTiming();DrawLanes();
            if(!(LayerList.SelectedItem is ClipLayer item)){
                TrackCommands.Visibility=LayerTools.Visibility=Visibility.Collapsed;LayerTip.Text="从素材库拖到预览中";return;
            }
            TrackCommands.Visibility=LayerTools.Visibility=Visibility.Visible;
            ToggleLayerButton.IsEnabled=!item.Mask&&!item.Pinned;
            ToggleLayerButton.Content=item.Hidden?"恢复显示":"隐藏图层";
            PinLayer.Content=item.Pinned?"解锁位置":"锁定位置";
            LayerTools.IsEnabled=!item.Pinned;
            WholeLayer.Visibility=ResetLayer.Visibility=item.Zoom||item.Sound?Visibility.Collapsed:Visibility.Visible;
            ScaleRow.Visibility=item.Caption||item.Zoom||item.Sound?Visibility.Collapsed:Visibility.Visible;
            SyncScale(item);
            OnlyRange.Visibility=item.Caption?Visibility.Collapsed:Visibility.Visible;
            StartCaption.Visibility=item.Caption?Visibility.Visible:Visibility.Collapsed;
            LayerTip.Text=item.End>0?FineTime(item.Start)+" – "+FineTime(item.End):item.Start>0?"从 "+FineTime(item.Start)+" 开始":"全程 · 原视频时间";
        }

        void BringForward(object sender,RoutedEventArgs e)=>ReorderLayer(true);
        void SendBack(object sender,RoutedEventArgs e)=>ReorderLayer(false);
        void ReorderLayer(bool front){
            if(exporting||projectBusy||LayerList.SelectedItem is not ClipLayer layer||!CommitOpenCue())return;
            if(layer.Pinned||layer.Zoom||layer.Mask){ClipHint.Text="请选择未锁定的文字、声音或贴纸。";return;}
            int index=front?LayerList.Items.Count-1:0;
            if(LayerList.SelectedIndex==index&&layer.StackMove==(front?1:-1))return;
            Checkpoint();
            Layers.Reorder(layer,front);LayerList.Items.Remove(layer);LayerList.Items.Insert(index,layer);
            LayerList.SelectedItem=layer;LayerList.ScrollIntoView(layer);DrawLanes();Checkpoint();
        }
        void ToggleLayer(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||LayerList.SelectedItem is not ClipLayer item||item.Pinned||item.Mask||!CommitOpenCue())return;
            Checkpoint();StopAudioSample();
            item.Hidden=!item.Hidden;
            if(item.Hidden&&item.Sound)StopSound(item);
            Layers.EndEditor=null;
            LayerList.Items.Refresh();LayerList.SelectedItem=item;
            SelectLayer(sender,null!);Layers.ShowTime(cursor);PreviewExtras(cursor);Checkpoint();
            ClipHint.Text=item.Hidden?"已隐藏，预览和导出均不包含这一层。":"已恢复显示和导出。";
        }
        ClipLayer? motionSource;
        void CopyMotion(ClipLayer item){
            motionSource=item.Copy();
            motionSource.Motion=item.Motion.Select(k=>new ClipLayer.MotionKey{When=k.When,X=k.X,Y=k.Y,Angle=k.Angle,Scale=k.Scale}).ToArray();
            ShowEditSuccess("已复制运动。右键其他贴纸，选择「套用贴纸运动」。");
        }
        void ApplyMotion(ClipLayer item){
            var from=motionSource;
            if(from==null||item.Pinned||item.PathX!=null||Layers.EndEditor!=null||!CommitOpenCue())return;
            if(!EditorDialog("套用贴纸运动",new TextBlock{TextWrapping=TextWrapping.Wrap,
                Text="替换此贴纸的位置、大小、角度和运动关键帧。保留素材、开始与结束时间。"},"套用"))return;
            Checkpoint();
            item.X=from.X;item.Y=from.Y;item.Width=from.Width;item.Angle=from.Angle;
            item.ToX=from.ToX;item.ToY=from.ToY;item.EndAngle=from.EndAngle;item.EndScale=from.EndScale;item.Curve=from.Curve;item.Ease=from.Ease;
            item.Motion=from.Motion.Select(k=>new ClipLayer.MotionKey{When=k.When,X=k.X,Y=k.Y,Angle=k.Angle,Scale=k.Scale}).ToArray();
            SelectLayer(this,null!);Layers.ShowTime(cursor);Checkpoint();
            ShowEditSuccess("已套用运动，请预览检查位置。");
        }
        void ManageSegments(object sender,RoutedEventArgs e)=>BatchSegments();
        void BatchSegments(){
            if(exporting||projectBusy||!CommitOpenCue())return;
            var all=Segments.Items.Cast<Segment>().ToArray();
            if(all.Length==0){ClipHint.Text="先加入要整理的片段。";return;}
            var panel=new StackPanel();
            var mode=new ComboBox{ItemsSource=new[]{"移除勾选的片段","只保留勾选的片段"},SelectedIndex=0};
            panel.Children.Add(mode);
            panel.Children.Add(new TextBlock{Text="按原顺序保留，支持撤销。不会删除原文件。",Margin=new Thickness(0,8,0,4)});
            var choices=all.Select((x,i)=>new CheckBox{Content=$"{i+1}   {x.Label}",Margin=new Thickness(0,4,0,4)}).ToArray();
            foreach(var box in choices)panel.Children.Add(box);
            if(!EditorDialog("整理片段",panel,"应用")||exporting||!all.SequenceEqual(Segments.Items.Cast<Segment>()))return;
            if(!choices.Any(x=>x.IsChecked==true)){ClipHint.Text="未勾选，片段保持不变。";return;}
            var keep=all.Where((x,i)=>(choices[i].IsChecked==true)==(mode.SelectedIndex==1)).ToArray();
            if(keep.Length==all.Length)return;
            Checkpoint();
            bool join=Joining,fade=FadeParts.IsChecked==true;
            Segments.SelectedIndex=-1;Segments.Items.Clear();
            foreach(var part in keep)Segments.Items.Add(part);
            JoinParts.IsChecked=join&&keep.Length>1;FadeParts.IsChecked=fade&&join&&keep.Length>1;
            UpdateOutput();Checkpoint();
            ClipHint.Text=$"保留 {keep.Length} 段，已移除 {all.Length-keep.Length} 段。Ctrl+Z 可撤销。";
        }
        void PinClick(object sender,RoutedEventArgs e){
            if(exporting || LayerList.SelectedItem is not ClipLayer item || !CommitOpenCue())return;
            Checkpoint();
            item.Pinned=!item.Pinned;
            Layers.EndEditor=null;
            SelectLayer(sender,null!);Layers.ShowTime(cursor);Checkpoint();
            ClipHint.Text=item.Pinned?"位置和时间已锁定，不能拖动或移除。":"已解锁。";
        }
        void ShiftLayers(object sender,RoutedEventArgs e){
            if(exporting||source.Duration<=0||!CommitOpenCue())return;
            var items=LayerList.Items.Cast<ClipLayer>().ToArray();
            var pane=new StackPanel();
            var delta=new TextBox{Text="0.5",Margin=new Thickness(0,6,0,12)};
            pane.Children.Add(new TextBlock{Text="平移秒数，正数延后，负数提前。已锁定的图层不可选。",TextWrapping=TextWrapping.Wrap});
            pane.Children.Add(delta);
            var boxes=items.Select((item,i)=>new CheckBox{Content=$"{i+1}  {item} · {FineTime(item.Start)}",IsEnabled=!item.Pinned,
                IsChecked=!item.Pinned&&item==LayerList.SelectedItem,Margin=new Thickness(0,4,0,4)}).ToArray();
            foreach(var box in boxes)pane.Children.Add(box);
            if(!EditorDialog("批量平移",pane,"应用"))return;
            var chosen=items.Where((l,i)=>boxes[i].IsChecked==true).ToArray();
            if(!double.TryParse(delta.Text,out var shift)||!ShiftGroup(chosen,shift))
                ClipHint.Text="请选择可移动的图层并检查秒数。整组不能超出视频范围。";
        }
        bool ShiftGroup(ClipLayer[] items,double shift){
            if(exporting||items.Length==0||!(Math.Abs(shift)>=.001&&Math.Abs(shift)<source.Duration))return false;
            if(items.Any(l=>l.Pinned||!LayerList.Items.Contains(l)||l.Start+shift<0||l.Start+shift>source.Duration-.1||
                (l.End>0&&l.End+shift>source.Duration)||
                (l.End==0&&l.Book!=null&&l.Book.Lines.Any(line=>line.End+l.Start+shift>source.Duration))))return false;
            Checkpoint();StopSounds();
            foreach(var l in items){l.Start+=shift;if(l.End>0)l.End+=shift;Layers.Refresh(l);}
            SelectLayer(LayerList,null!);Layers.ShowTime(cursor);Checkpoint();
            ShowEditSuccess($"已平移 {items.Length} 个图层，按 Ctrl+Z 可一起撤销。");
            return true;
        }
        void LayerAction(object sender,RoutedEventArgs e)
        {
            if(exporting)return;
            if(sender is Button {Tag:"remove",DataContext:ClipLayer row}){RemoveLayer(row);return;}
            if(!(LayerList.SelectedItem is ClipLayer item))return;
            if(!CommitOpenCue())return;
            switch(((Button)sender).Tag){
                case "range":
                    if(!ValidRange()){ClipHint.Text="请先选好起止点。";return;}
                    item.Start=left;item.End=item.Sound?Math.Min(right,left+item.SoundLength):right;break;
                case "offset":item.Start=left;item.End=0;break;
                case "all":item.Start=item.End=0;break;
                case "reset":
                    item.X=item.Caption?0:.06;item.Y=item.Caption?0:.08;
                    if(!item.Caption)Layers.Resize(item,.22);
                    break;
            }
            if(item.End<=0 || ((Button)sender).Tag as string=="reset"){
                item.Motion=System.Array.Empty<ClipLayer.MotionKey>();item.PathX=item.PathY=null;item.ToX=item.ToY=null;item.Angle=item.EndAngle=0;item.EndScale=1;
            }
            Layers.EndEditor=null;
            Layers.Refresh(item);
            SelectLayer(sender,null!);
        }
    }
}
