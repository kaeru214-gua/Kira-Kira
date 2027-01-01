#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        void ShiftCaptions(object sender,RoutedEventArgs e){
            if(exporting||projectBusy||cueLayer?.Book==null||!CommitOpenCue())return;
            try{
                var layer=cueLayer;
                if(layer.Pinned){CaptionStatus.Text="请先解锁字幕位置。";return;}
                var next=layer.Book.Copy();
                string action=(string)((Button)sender).Tag;
                double delta;
                if(action=="align")delta=cursor-(layer.Start+next.Lines[cueIndex].Start);
                else{
                    if(!Seconds(CaptionStep.Text,out var step)||step<.001||step>=86400)
                        throw new InvalidDataException("请输入调整秒数，例如 0.5。");
                    delta=action=="earlier"?-step:step;
                }
                if(Math.Abs(delta)<.0005){CaptionStatus.Text="本句已对齐播放头。";return;}
                double first=layer.Start+next.Lines.Min(c=>c.Start);
                double last=layer.Start+next.Lines.Max(c=>c.End);
                if(layer.End>0)last=Math.Min(last,layer.End);
                if(first+delta<-.000001||last+delta>source.Duration+.000001)
                    throw new InvalidDataException("移动后会超出视频范围，请减小调整秒数。");
                // Imported tracks can start at zero but contain a long gap before their first cue.
                double offset=layer.Start+delta;
                if(offset<0){
                    foreach(var line in next.Lines){line.Start=Math.Max(0,line.Start+offset);line.End+=offset;}
                }
                double until=layer.End>0?Math.Min(source.Duration,layer.End+delta):0;
                if(layer.End>0&&until<=Math.Max(0,offset))throw new InvalidDataException("请先延长字幕轨。");
                Checkpoint();
                ReplaceBook(next,cueIndex,Math.Max(0,offset),until);
                Layers.ShowTime(cursor);
                CaptionStatus.Text="整轨已"+(delta<0?"提前":"延后")+Math.Abs(delta).ToString("0.###")+" 秒，可撤销。";
            }catch(Exception ex){CaptionStatus.Text=ex.Message;}
        }

        (double Start,double End)[] CaptionCuts(int scope){
            if(scope==0)return new[]{(0d,source.Duration)};
            if((scope==1||Segments.SelectedIndex>=0)&&!ValidRange())
                throw new InvalidDataException("请检查选段的起止时间。");
            if(scope==1)return new[]{(left,right)};
            if(Segments.Items.Count==0)throw new InvalidDataException("请先将片段加入列表，或改选当前选段。");
            return Segments.Items.Cast<Segment>().Select(r=>(r.Start,r.End)).ToArray();
        }

        static void SaveSubtitle(string path,string text,bool styled){
            if(!Path.GetExtension(path).Equals(styled?".ass":".srt",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请使用所选字幕格式的扩展名。");
            if(File.Exists(path))throw new IOException("请使用新的文件名，以免覆盖已有字幕。");
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,text,new System.Text.UTF8Encoding(false));
                File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }

        bool savingSubtitle;
        async void ExportCaptions(object sender,RoutedEventArgs e){
            if(savingSubtitle||exporting||projectBusy||cueLayer?.Book==null||!CommitOpenCue())return;
            var session=editSession;
            var id=revision;
            var track=cueLayer.Copy();
            bool active()=>session==editSession&&id==revision;
            savingSubtitle=true;
            try{
                bool styled=(string)((Button)sender).Tag=="ass";
                int scope=CaptionScope.SelectedIndex;
                var cuts=CaptionCuts(scope);
                CaptionStatus.Text="正在整理字幕…";
                var text=await Task.Run(()=>track.Book!.ExportText(track,cuts,styled));
                if(!active())return;
                var ext=styled?".ass":".srt";
                var name=scope==0?"原片":scope==1?"选段":"拼接"+cuts.Length+"段";
                var dialog=new SaveFileDialog{
                    Title="另存字幕 · "+name,DefaultExt=ext,AddExtension=true,OverwritePrompt=false,
                    Filter=styled?"ASS 样式字幕|*.ass":"SRT 文字字幕|*.srt",
                    FileName="字幕-"+name+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+ext
                };
                if(dialog.ShowDialog(Window.GetWindow(this))!=true){CaptionStatus.Text="已取消导出。";return;}
                var file=dialog.FileName;
                await Task.Run(()=>SaveSubtitle(file,text,styled));
                if(active())CaptionStatus.Text="已保存 "+Path.GetFileName(file);
            }catch(Exception ex){if(active())CaptionStatus.Text=ex.Message;}
            finally{savingSubtitle=false;}
        }
    }
}
