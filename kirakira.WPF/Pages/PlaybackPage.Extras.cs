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
                        crop=$"{w}x{h}+{(int)((frameW-w)*layer.X)}+{(int)((frameH-h)*layer.Y)}";
                    }
                }
                if(!layer.Sound || failedSounds.Contains(layer))continue;
                try{
                    if(time<layer.Start || time>=layer.Limit){StopSound(layer);continue;}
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
                Gain.Value=layer.Gain*100;SoftAudio.IsChecked=layer.Soften;
                GainLabel.Text=$"音轨音量  {Gain.Value:0}%";
            }
            if(layer.Zoom){
                Magnify.Value=1/layer.Width;FocusX.Value=100*layer.X;FocusY.Value=100*layer.Y;
                FocusLabel.Text=$"放大  {Magnify.Value:0.0} 倍";
            }
            syncingExtras=false;
        }
        void GainChanged(object sender,RoutedPropertyChangedEventArgs<double> e){
            if(!syncingExtras && LayerList?.SelectedItem is ClipLayer item && item.Sound){
                StopAudioSample();item.Gain=e.NewValue/100;GainLabel.Text=$"音轨音量  {e.NewValue:0}%";
            }
        }
        void SoftClick(object sender,RoutedEventArgs e){
            if(LayerList.SelectedItem is ClipLayer item && item.Sound)item.Soften=SoftAudio.IsChecked==true;
        }
        void AddFocus(object sender,RoutedEventArgs e){
            if(!ValidRange()){ClipHint.Text="请先选好放大范围。";return;}
            var item=LayerList.Items.Cast<ClipLayer>().FirstOrDefault(x=>x.Zoom);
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

        static string FavoritesPath=>Path.Combine(Path.GetDirectoryName(SettingsFile)!,"favorite-assets.txt");
        void FavoriteMenu(object sender,RoutedEventArgs e){
            try{
                var files=File.Exists(FavoritesPath)?File.ReadLines(FavoritesPath).Where(path=>path.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList():new List<string>();
                var menu=new ContextMenu{PlacementTarget=(Button)sender};
                void Save(){
                    try{
                        Directory.CreateDirectory(Path.GetDirectoryName(FavoritesPath)!);
                        File.WriteAllLines(FavoritesPath,files);ClipHint.Text="常用素材已更新，保留原文件。";
                    }catch(Exception ex){ClipHint.Text=ex.Message;}
                }
                var selected=Library.SelectedItem as Asset;
                var add=new MenuItem{Header="收藏选中的素材",IsEnabled=selected!=null&&!files.Contains(selected.PathName,StringComparer.OrdinalIgnoreCase)&&files.Count<100};
                add.Click+=(_,__)=>{files.Insert(0,selected!.PathName);Save();};
                menu.Items.Add(add);
                if(files.Count>0)menu.Items.Add(new Separator());
                foreach(var file in files.ToArray()){
                    var group=new MenuItem{Header=Path.GetFileName(file),ToolTip=file};
                    var reuse=new MenuItem{Header="导入素材库"};
                    reuse.Click+=async (_,__)=>await ReadAssets(new[]{file},null);
                    var forget=new MenuItem{Header="取消收藏"};
                    forget.Click+=(_,__)=>{files.Remove(file);Save();};
                    group.Items.Add(reuse);group.Items.Add(forget);menu.Items.Add(group);
                }
                menu.IsOpen=true;
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
    }
}
