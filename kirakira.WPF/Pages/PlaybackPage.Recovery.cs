#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        static bool MatchesVideo(Project doc,string location){
            ValidatePath(location);
            var info=new FileInfo(location);
            return info.Exists&&info.Length==doc.Bytes&&info.LastWriteTimeUtc.Ticks==doc.Modified
                &&string.Equals(info.Extension,Path.GetExtension(doc.Video),StringComparison.OrdinalIgnoreCase);
        }
        static IEnumerable<string> References(Project doc){
            var edit=doc.Edit;
            if(edit.Library==null||edit.Layers==null||edit.Library.Length>500||edit.Layers.Length>200)
                throw new InvalidDataException("工程素材列表异常。");
            return edit.Library.Concat(edit.Layers.Select(x=>x.File))
                .Where(x=>x!=ClipLayer.ZoomId&&x!=CaptionBook.Id).Distinct(StringComparer.OrdinalIgnoreCase);
        }
        static void Reconnect(Project doc,string oldPath,string next){
            ValidatePath(next);
            if(!File.Exists(next))throw new FileNotFoundException("文件不存在，请重新选择。");
            if(oldPath.Equals(doc.Video,StringComparison.OrdinalIgnoreCase)){
                if(!MatchesVideo(doc,next))throw new InvalidDataException("原视频的大小、修改时间或扩展名不符，请选择未经修改的原片。");
                doc.Video=next;
                return;
            }
            if(!References(doc).Contains(oldPath,StringComparer.OrdinalIgnoreCase)||
               !Path.GetExtension(oldPath).Equals(Path.GetExtension(next),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请指定相同格式的素材。");
            if(References(doc).Contains(next,StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException("这份素材已关联到另一个文件，请选择对应的原素材。");
            for(int i=0;i<doc.Edit.Library.Length;i++)
                if(string.Equals(doc.Edit.Library[i],oldPath,StringComparison.OrdinalIgnoreCase))doc.Edit.Library[i]=next;
            foreach(var layer in doc.Edit.Layers)
                if(string.Equals(layer.File,oldPath,StringComparison.OrdinalIgnoreCase))layer.File=next;
        }

        bool LocateFiles(Project doc,bool locateVideo){
            string? lastFolder=null;
            bool Choose(string old,bool video){
                string ext=Path.GetExtension(old);
                if(!System.Text.RegularExpressions.Regex.IsMatch(ext,@"^\.[a-zA-Z0-9]{1,6}$"))
                    throw new InvalidDataException("无法识别原文件格式。");
                var dialog=new OpenFileDialog{Title=(video?"重新指定原片 · ":"重新指定素材 · ")+Path.GetFileName(old),
                    Filter="原文件 (*"+ext+")|*"+ext,FileName=Path.GetFileName(old),CheckFileExists=true};
                if(lastFolder!=null)dialog.InitialDirectory=lastFolder;
                while(dialog.ShowDialog(Window.GetWindow(this))==true){
                    try{
                        Reconnect(doc,old,dialog.FileName);
                        lastFolder=Path.GetDirectoryName(dialog.FileName);return true;
                    }catch(InvalidDataException ex){MessageBox.Show(Window.GetWindow(this),ex.Message,"重新指定文件");}
                }
                return false;
            }
            if(locateVideo&&!MatchesVideo(doc,doc.Video)&&!Choose(doc.Video,true))return false;
            var missing=References(doc).Where(path=>{ValidatePath(path);return !File.Exists(path);}).ToArray();
            if(missing.Length==0)return true;
            if(MessageBox.Show(Window.GetWindow(this),"有 "+missing.Length+" 份素材找不到了。请逐一选择原文件，同一素材用到的所有图层会一起更新。\n"+
                string.Join("\n",missing.Take(5))+(missing.Length>5?"\n…":""),
                "重新关联素材",MessageBoxButton.OKCancel,MessageBoxImage.Question)!=MessageBoxResult.OK)return false;
            foreach(var path in missing)if(!Choose(path,false))return false;
            return true;
        }
        static void AtomicSave(string file,string json,bool keepPrior){
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                File.WriteAllText(temp,json);
                if(File.Exists(file))File.Replace(temp,file,keepPrior?file+".previous":null);
                else File.Move(temp,file);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        sealed class DraftRow {
            internal string File="",Summary="",Video="";
            public override string ToString()=>Summary;
        }
        static DraftRow[] Recent(string root){
            if(!Directory.Exists(root))return Array.Empty<DraftRow>();
            var rows=new List<DraftRow>();
            var all=new DirectoryInfo(root).EnumerateFiles("*.kkclip*")
                .Where(f=>f.Name.EndsWith(".kkclip",StringComparison.OrdinalIgnoreCase)||f.Name.EndsWith(".kkclip.previous",StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(40);
            foreach(var f in all){
                try{
                    var d=ReadDocument(f.FullName);
                    var name=Path.GetFileName(d.Video);
                    string tag=f.Name.EndsWith(".previous",StringComparison.OrdinalIgnoreCase)?"上一次保存":"最新草稿";
                    rows.Add(new DraftRow{File=f.FullName,Video=d.Video,Summary=tag+"  ·  "+f.LastWriteTime.ToString("MM-dd HH:mm")+
                        "  ·  "+d.Edit.Ranges.Length+" 段  ·  "+d.Edit.Layers.Length+" 层\n"+name});
                }catch(Exception ex){logger.Debug(ex,"草稿无法读取，保留原文件");}
            }
            return rows.ToArray();
        }
        async Task RecentDraftsAsync(){
            if(projectBusy||exporting||!editingLocal||editSession==null||!CommitOpenCue())return;
            var session=editSession;var req=revision;
            try{
                Checkpoint();FlushDraft();
                var root=DraftDirectory;
                var rows=await Task.Run(()=>Recent(root));
                if(session!=editSession||req!=revision||projectBusy||exporting)return;
                if(rows.Length==0){ClipHint.Text="暂无可读取的本地草稿。";return;}
                var list=new ListBox{MaxHeight=390,Style=(Style)Clips.FindResource("EditList"),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
                foreach(var row in rows)list.Items.Add(new ListBoxItem{Content=new TextBlock{Text=row.Summary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,5,4,5)},ToolTip=row.Video,Tag=row});
                list.SelectedIndex=0;
                if(EditorDialog("最近草稿和上一次保存",list,"打开所选")&&list.SelectedItem is ListBoxItem {Tag:DraftRow selected})
                    LoadDocument(selected.File);
            }catch(Exception ex){ClipHint.Text="无法读取草稿，"+ex.Message;}
        }
        void LoadDocument(string path){
            if(projectBusy||exporting||!editingLocal||!CommitOpenCue())return;
            try{
                var doc=ReadDocument(path);
                if(MessageBox.Show(Window.GetWindow(this),"将打开以下原视频并读取工程引用的本地素材，请只打开可信工程。\n"+doc.Video+
                    "\n当前剪辑将关闭。缺失文件可以重新指定。","打开工程",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                if(!LocateFiles(doc,true)){ClipHint.Text="已取消，当前剪辑保留。";return;}
                Checkpoint();FlushDraft();
                if(dirty&&draftFile!=null){ClipHint.Text="当前草稿未能保存，请先另存工程。";return;}
                var entry=new TimelineClip{PathName=doc.Video,Title=Path.GetFileNameWithoutExtension(doc.Video),Anchor="本地",Date=File.GetLastWriteTime(doc.Video)};
                requested=doc;
                Sessions.SelectedIndex=-1;
                Sessions.ItemsSource=new[]{entry}.Concat(Sessions.Items.Cast<TimelineClip>().Where(c=>c.PathName!=entry.PathName)).ToArray();
                Sessions.SelectedIndex=0;
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
    }
}
