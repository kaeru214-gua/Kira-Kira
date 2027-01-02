#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using kirakira.WPF.Services;
using LibVLCSharp.Shared;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        bool syncingExtras;
        int frameW,frameH;
        string lastCrop="";
        readonly Dictionary<ClipLayer,MediaPlayer> sounds=new();
        readonly HashSet<ClipLayer> failedSounds=new();
        void StopSound(ClipLayer track){
            if(!sounds.TryGetValue(track,out var player))return;
            sounds.Remove(track);
            player.Stop();player.Dispose();
        }
        void StopSounds(){
            foreach(var sound in sounds.Keys.ToList())StopSound(sound);
            failedSounds.Clear();
        }
        void PreviewExtras(double time){
            if(previewPlayer==null||editEngine==null)return;
            string crop="";
            bool running=previewPlayer.IsPlaying&&grip==0&&laneItem==null;
            foreach(ClipLayer layer in LayerList.Items){
                if(layer.Zoom && layer.Visible(time) && frameW>0 && frameH>0){
                    double amt=layer.ZoomAmount(time);
                    if(amt>.001){
                        int w=Math.Max(2,2*(int)Math.Round(frameW*(1-amt)/2));
                        int h=Math.Max(2,2*(int)Math.Round(frameH*(1-amt)/2));
                        crop=$"{w}x{h}+{(int)((frameW-w)*layer.AtX(time))}+{(int)((frameH-h)*layer.AtY(time))}";
                    }
                }
                if(!layer.Sound || failedSounds.Contains(layer))continue;
                try{
                    if(!layer.Included||time<layer.Start || time>=layer.Limit){StopSound(layer);continue;}
                    if(!running){
                        if(sounds.TryGetValue(layer,out var old)&&old.IsPlaying)old.SetPause(true);
                        continue;
                    }
                    long pos=(long)((time-layer.Start+layer.SoundIn)*1000);
                    if(!sounds.TryGetValue(layer,out var audio)){
                        sounds[layer]=audio=new MediaPlayer(editEngine);
                        using var file=new Media(editEngine,layer.FileName,FromType.FromPath);
                        file.AddOption(":no-video");
                        file.AddOption(":start-time="+ClipLayer.N(pos/1000d));
                        if(!audio.Play(file))throw new InvalidDataException("无法试听");
                    }else if(audio.State==VLCState.Error)throw new InvalidDataException("音频格式无法试听");
                    else if(audio.State!=VLCState.Opening&&audio.State!=VLCState.Buffering){
                        if(!audio.IsPlaying)audio.Play();
                        if(Math.Abs(pos-audio.Time)>230)audio.Time=pos;
                    }
                    audio.Volume=(int)Math.Round(editVolume*layer.Envelope(time));
                }catch(Exception ex){
                    StopSound(layer);failedSounds.Add(layer);ClipHint.Text="音轨试听失败 · "+ex.Message;
                }
            }
            if(crop!=lastCrop){previewPlayer.CropGeometry=crop;lastCrop=crop;}
        }

        void SyncExtras(ClipLayer layer){
            syncingExtras=true;
            SoundTools.Visibility=layer.Sound?Visibility.Visible:Visibility.Collapsed;
            FocusTools.Visibility=layer.Zoom?Visibility.Visible:Visibility.Collapsed;
            if(layer.Sound){
                SoundInBox.Text=ClipLayer.N(layer.SoundIn);
                MuteTrack.Content=layer.Gain==0?"恢复":"静音";Gain.Value=layer.Gain*100;SoftAudio.IsChecked=layer.Soften;RampTime.Value=layer.FadeSeconds;
                GainLabel.Text=$"音轨音量  {Gain.Value:0}%";
            }
            if(layer.Zoom){
                Magnify.Value=1/layer.Width;FocusX.Value=100*layer.X;FocusY.Value=100*layer.Y;
                FocusLabel.Text=$"放大  {Magnify.Value:0.0} 倍";
            }
            syncingExtras=false;
        }
        void MuteClick(object sender,RoutedEventArgs e){
            if(exporting || LayerList.SelectedItem is not ClipLayer item || !item.Sound)return;
            Checkpoint();
            if(item.Gain>0){item.RestoreGain=item.Gain;Gain.Value=0;}
            else Gain.Value=item.RestoreGain>0 && item.RestoreGain<=1.5?item.RestoreGain*100:65;
            Checkpoint();
        }
        void GainChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(!syncingExtras && LayerList?.SelectedItem is ClipLayer item && item.Sound){
                StopAudioSample();item.Gain=e.NewValue/100;MuteTrack.Content=item.Gain==0?"恢复":"静音";DrawLanes();GainLabel.Text=$"音轨音量  {e.NewValue:0}%";
            }
        }
        void FadeLength(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(!syncingExtras&&LayerList?.SelectedItem is ClipLayer item&&item.Sound&&!item.Pinned){
                StopAudioSample();item.FadeSeconds=e.NewValue;item.FadeOutSeconds=null;item.Soften=true;SoftAudio.IsChecked=true;DrawLanes();
            }
        }
        void SoftClick(object sender,RoutedEventArgs e){
            if(LayerList.SelectedItem is ClipLayer item && item.Sound){item.Soften=SoftAudio.IsChecked==true;DrawLanes();Checkpoint();}
        }
        void AddMask(object sender,RoutedEventArgs e){
            if(exporting||!ValidRange()||!CommitOpenCue()){ClipHint.Text="请先选择遮挡的时间范围。";return;}
            if(LayerList.Items.Count>=200){ClipHint.Text="图层已满。";return;}
            var shape=new ComboBox{ItemsSource=new[]{"横条 · 4∶1","横框 · 2∶1","方形 · 1∶1","竖框 · 1∶2"},SelectedIndex=1};
            if(!EditorDialog("马赛克形状",shape,"添加到选段"))return;
            double aspect=new[]{4d,2d,1d,.5}[shape.SelectedIndex];
            double width=Math.Min(.27,.6*aspect/Math.Max(.1,Layers.Aspect));
            var item=new ClipLayer{FileName=ClipLayer.MaskId,Aspect=aspect,Width=width,X=.5-width/2,Y=.5-width*Layers.Aspect/aspect/2,Start=left,End=right};
            Checkpoint();Layers.Add(item);LayerList.Items.Add(item);LayerList.SelectedItem=item;
            LayerList.ScrollIntoView(item);previewPlayer?.SetPause(true);Seek(left);Checkpoint();
            ClipHint.Text="灰格表示遮挡范围，拖动定位、滚轮缩放。导出后请逐段核对是否遮全。";
        }
        void EditKey(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||LayerList.SelectedItem is not ClipLayer item||item.Pinned||
               item.Mask||item.Caption)return;
            if(item.PathX!=null||Layers.EndEditor==item){ClipHint.Text="请先结束终点编辑或取消自动跟踪。";return;}
            double end=item.Sound?item.Limit:item.End>0?item.End:source.Duration;
            if(end<=item.Start)return;
            previewPlayer?.SetPause(true);
            double play=cursor,span=end-item.Start,when=(play-item.Start)/span;
            var panel=new StackPanel();
            var list=new ComboBox{Margin=new Thickness(0,4,0,8)};
            list.Items.Add($"当前播放位置 · {play:0.00} 秒");
            foreach(var key in item.Motion)list.Items.Add($"修改 · {item.Start+span*key.When:0.00} 秒");
            panel.Children.Add(list);
            TextBox Field(string title){
                panel.Children.Add(new TextBlock{Text=title,Margin=new Thickness(0,5,0,2)});
                var field=new TextBox();panel.Children.Add(field);return field;
            }
            var x=Field("水平位置（画面左边为 0%，右边为 100%）");
            var y=Field("垂直位置（顶部为 0%，底部为 100%）");
            var a=Field("旋转角度（−720 至 720 度）");
            if(item.Sound)panel.Children.Clear();
            if(item.Sound)panel.Children.Add(list);
            else if(item.Zoom){panel.Children.RemoveAt(panel.Children.Count-1);panel.Children.RemoveAt(panel.Children.Count-1);}
            var z=Field(item.Sound?"音量（基础音量的 0% 至 150%）":item.Zoom?"放大强度（基础的 10% 至 300%，最多放大四倍）":"大小（起始的 10% 至 300%）");
            var ease=new CheckBox{Content="整轨缓入缓出",IsChecked=item.Ease,Margin=new Thickness(0,10,0,0),
                ToolTip="经过关键帧时先减速，再逐渐加速。关闭时匀速过渡。"};
            panel.Children.Add(ease);
            var curve=new Slider{Minimum=.25,Maximum=4,Value=item.Curve,AutoToolTipPlacement=System.Windows.Controls.Primitives.AutoToolTipPlacement.TopLeft,AutoToolTipPrecision=2};
            panel.Children.Add(new TextBlock{Text="速度曲线   先快后慢     1 为原速     先慢后快"});
            panel.Children.Add(curve);
            var remove=new CheckBox{Content="删除选中的关键帧",Margin=new Thickness(0,12,0,0)};
            panel.Children.Add(remove);
            list.SelectionChanged+=(_,__)=>{
                int i=list.SelectedIndex-1;
                var key=i>=0?item.Motion[i]:null;
                x.Text=((key?.X??item.AtX(play))*100).ToString("0.###");
                y.Text=((key?.Y??item.AtY(play))*100).ToString("0.###");
                a.Text=(key?.Angle??item.RotateAt(play)).ToString("0.##");
                z.Text=((key?.Scale??item.ScaleAt(play))*100).ToString("0.##");
                remove.IsEnabled=key!=null;remove.IsChecked=false;
            };
            int nearest=Array.FindIndex(item.Motion,key=>Math.Abs(key.When-when)<Math.Max(.0001,.02/span));
            list.SelectedIndex=nearest+1;
            if(!EditorDialog(item.Sound?"音量关键帧":item.Zoom?"画面关键帧":"贴纸关键帧",panel,"应用")||LayerList.SelectedItem!=item||item.Pinned||exporting)return;
            var keys=item.Motion.ToList();
            int index=list.SelectedIndex-1;
            if(index>=0){when=keys[index].When;keys.RemoveAt(index);}
            if(remove.IsChecked!=true){
                if(!(when>=.0001&&when<=.9999)){ClipHint.Text="请将播放头移到图层起止点之间。";return;}
                if(keys.Count>=12){ClipHint.Text="每层可设 12 个中间关键帧，请选中已有关键帧修改。";return;}
                if(item.Sound){x.Text=y.Text="0";}
                if(!double.TryParse(x.Text,out var px)||!double.TryParse(y.Text,out var py)||
                   !double.TryParse(a.Text,out var angle)||!double.TryParse(z.Text,out var scale)||
                   !(px>=0&&px<=100&&py>=0&&py<=100&&Math.Abs(angle)<=720&&scale>=(item.Sound?0:10)&&scale<=(item.Sound?150:300))){
                    ClipHint.Text="请检查位置、角度和大小范围。";return;
                }
                keys.Add(new ClipLayer.MotionKey{When=when,X=px/100,Y=py/100,Angle=angle,Scale=scale/100});
            }
            Checkpoint();item.End=end;if(!item.Zoom&&!item.Sound){item.ToX??=item.X;item.ToY??=item.Y;}
            item.Curve=curve.Value;item.Ease=keys.Count>0&&ease.IsChecked==true;
            item.Motion=keys.OrderBy(k=>k.When).ToArray();
            Layers.Refresh(item);SyncTiming();Checkpoint();
            Seek(item.Start+span*when);
            ClipHint.Text=remove.IsChecked==true?"已删除关键帧。":"已保存关键帧，播放可预览。";
        }
        void StickerMotion(object sender,RoutedEventArgs e){
            if(exporting||LayerList.SelectedItem is not ClipLayer item||item.Pinned||item.Mask||item.Caption||item.Sound||item.Zoom)return;
            var panel=new StackPanel();
            TextBox Field(string label,double value){
                panel.Children.Add(new TextBlock{Text=label,Margin=new Thickness(0,8,0,3)});
                var field=new TextBox{Text=value.ToString("0.##")};panel.Children.Add(field);return field;
            }
            var a=Field("起始角度（−720 至 720 度）",item.Angle);
            var b=Field("结束角度（顺时针为正）",item.EndAngle);
            var k=Field("结束大小（起始的 10% 至 300%）",item.EndScale*100);
            if(!EditorDialog("贴纸旋转与缩放",panel,"应用"))return;
            if(!double.TryParse(a.Text,out var from)||!double.TryParse(b.Text,out var to)||!double.TryParse(k.Text,out var scale)||
                !(Math.Abs(from)<=720&&Math.Abs(to)<=720&&scale>=10&&scale<=300)){ClipHint.Text="角度或比例超出范围。";return;}
            Checkpoint();if(item.End<=0)item.End=source.Duration;
            item.ToX??=item.X;item.ToY??=item.Y;item.Angle=from;item.EndAngle=to;item.EndScale=scale/100;
            Layers.Refresh(item);SelectLayer(this,null!);Checkpoint();
        }
        void AddFocus(object sender,RoutedEventArgs e){
            if(UsingCamera||CameraBusy){ClipHint.Text="请先关闭镜头跟踪，再使用局部放大。";return;}
            if(!ValidRange()){ClipHint.Text="请先选好放大范围。";return;}
            var item=LayerList.Items.Cast<ClipLayer>().FirstOrDefault(x=>x.Zoom);
            if(item?.Pinned==true){ClipHint.Text="请先解锁镜头位置。";return;}
            if(item==null){
                item=new ClipLayer{FileName=ClipLayer.ZoomId,Width=2d/3,X=.5,Y=.5,Start=left,End=right};
                Layers.Add(item);LayerList.Items.Add(item);
            }
            LayerList.SelectedItem=item;
            LayerList.ScrollIntoView(item);FocusTools.BringIntoView();
            previewPlayer?.SetPause(true);Seek((item.Start+item.End)/2);
            ClipHint.Text="拖动滑杆选择倍数和位置。点「仅选段」可把放大移到新的时间范围。";
            Checkpoint();
        }
        void FocusChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(syncingExtras||!(LayerList?.SelectedItem is ClipLayer item)||!item.Zoom||FocusY==null)return;
            item.Width=1/Magnify.Value;item.X=FocusX.Value/100;item.Y=FocusY.Value/100;
            FocusLabel.Text=$"放大  {Magnify.Value:0.0} 倍";
        }
        async void ImportSound(object sender,RoutedEventArgs e){
            if(exporting||editSession==null)return;
            var dialog=new Microsoft.Win32.OpenFileDialog{Multiselect=true,Filter="音频|*.wav;*.flac;*.mp3;*.aac;*.ogg;*.m4a"};
            if(dialog.ShowDialog()==true)await ReadAssets(dialog.FileNames,null);
        }

        string scopeFolder="";
        void ResetLibraryScope(){
            if(scopeFolder=="")return;
            scopeFolder="";wordsLoaded=false;CorrectionText.Clear();
        }
        string WorkingLibrary=>scopeFolder.Length==0?Path.GetDirectoryName(SettingsFile)!:scopeFolder;
        string FavoritesPath=>Path.Combine(WorkingLibrary,"favorite-assets.txt");
        void ChooseLibrary(){
            if(exporting||projectBusy||captionJob!=null)return;
            var box=new TextBox{Text=selectedFile?.Anchor??_selectedRoom?.Name??"",MaxLength=50};
            var shared=new CheckBox{Content="使用公共素材与改词库",Margin=new Thickness(0,10,0,6)};
            var panel=new StackPanel();
            panel.Children.Add(new TextBlock{Text="输入主播名，可随时切换常用素材与对白改词库。工程菜单可为主播另存剪辑模板。切换前请保存改词。",TextWrapping=TextWrapping.Wrap});
            panel.Children.Add(box);panel.Children.Add(shared);
            if(!EditorDialog("主播工作区",panel,"切换"))return;
            string key=box.Text.Trim();
            if(shared.IsChecked!=true&&(key.Length==0||key.Length>50)){ClipHint.Text="请输入主播名。";return;}
            string folder=shared.IsChecked==true?"":Path.Combine(Path.GetDirectoryName(SettingsFile)!,"creators","c-"+BitConverter.ToString(System.Text.Encoding.UTF8.GetBytes(key)).Replace("-",""));
            try{
                string file=Path.Combine(folder==""?Path.GetDirectoryName(SettingsFile)!:folder,"clip-dictionary.txt");
                string rules=File.Exists(file)?File.ReadAllText(file):"";
                CaptionBook.DictionaryRule(rules);
                scopeFolder=folder;CorrectionText.Text=rules;wordsLoaded=true;
                ShowEditSuccess("已切换到"+(folder==""?"公共":key)+"工作区，现有图层不变。");
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
        void FavoriteMenu(object sender,RoutedEventArgs e){
            try{
                var files=File.Exists(FavoritesPath)?File.ReadLines(FavoritesPath).Where(path=>path.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList():new List<string>();
                var groupFile=Path.ChangeExtension(FavoritesPath,"groups.json");
                var tags=File.Exists(groupFile)?Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string,string>>(File.ReadAllText(groupFile)):null;
                tags??=new Dictionary<string,string>();
                var menu=new ContextMenu{PlacementTarget=(Button)sender};
                void Save(){
                    try{
                        Directory.CreateDirectory(Path.GetDirectoryName(FavoritesPath)!);
                        File.WriteAllLines(FavoritesPath,files);
                        File.WriteAllText(groupFile,Newtonsoft.Json.JsonConvert.SerializeObject(tags));ClipHint.Text="常用素材已更新，保留原文件。";
                    }catch(Exception ex){ClipHint.Text=ex.Message;}
                }
                var selected=Library.SelectedItem as Asset;
                var add=new MenuItem{Header="收藏选中的素材",IsEnabled=selected!=null&&!files.Contains(selected.PathName,StringComparer.OrdinalIgnoreCase)&&files.Count<100};
                add.Click+=(_,__)=>{files.Insert(0,selected!.PathName);Save();};
                menu.Items.Add(add);
                if(files.Count>0)menu.Items.Add(new Separator());
                var folders=new Dictionary<string,MenuItem>();
                foreach(var file in files.ToArray()){
                    var category=tags.TryGetValue(file,out var saved)?saved:"未分组";
                    if(!folders.TryGetValue(category,out var folder)){
                        folder=new MenuItem{Header=category};folders.Add(category,folder);menu.Items.Add(folder);
                        var all=new MenuItem{Header="导入整组"};
                        all.Click+=async (_,__)=>await ReadAssets(files.Where(f=>(tags.TryGetValue(f,out var label)?label:"未分组")==category).ToArray(),null);
                        folder.Items.Add(all);folder.Items.Add(new Separator());
                    }
                    var move=new MenuItem{Header="移动到分组…"};
                    move.Click+=(_,__)=>{
                        var target=new ComboBox{IsEditable=true,ItemsSource=folders.Keys.Concat(new[]{"表情包","音效","贴纸"}).Distinct().ToArray(),Text=category};
                        if(!EditorDialog("选择或输入分组名称",target,"移动"))return;
                        string title=target.Text.Trim();
                        if(title.Length>40||title.Any(char.IsControl)){ClipHint.Text="请使用 40 字以内的分组名。";return;}
                        if(title==""||title=="未分组")tags.Remove(file);else tags[file]=title;
                        Save();
                    };
                    var group=new MenuItem{Header=Path.GetFileName(file),ToolTip=file};
                    var reuse=new MenuItem{Header="导入素材库"};
                    reuse.Click+=async (_,__)=>await ReadAssets(new[]{file},null);
                    var forget=new MenuItem{Header="取消收藏"};
                    forget.Click+=(_,__)=>{files.Remove(file);tags.Remove(file);Save();};
                    group.Items.Add(reuse);group.Items.Add(move);group.Items.Add(forget);folder.Items.Add(group);
                }
                menu.IsOpen=true;
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
    }
}
