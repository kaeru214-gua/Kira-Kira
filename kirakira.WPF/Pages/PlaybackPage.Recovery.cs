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
                .Where(x=>x!=ClipLayer.MaskId&&x!=ClipLayer.ZoomId&&x!=CaptionBook.Id).Distinct(StringComparer.OrdinalIgnoreCase);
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
                // Retain spaced snapshots instead of rotating every copy on every autosave.
                if(keepPrior && File.Exists(file) && File.Exists(file+".previous")){
                    try{
                        var last=file+".history1";
                        if(!File.Exists(last)||File.GetLastWriteTimeUtc(last)<DateTime.UtcNow.AddMinutes(-5)){
                            for(int i=4;i>=2;i--){
                                string prior=file+".history"+(i-1);
                                if(File.Exists(prior))File.Copy(prior,file+".history"+i,true);
                            }
                            File.Copy(file+".previous",last,true);
                            File.SetLastWriteTimeUtc(last,DateTime.UtcNow);
                        }
                    }catch(Exception ex)when(ex is IOException || ex is UnauthorizedAccessException){
                        logger.Debug(ex,"无法写入历史草稿，继续保存当前版本");
                    }
                }
                if(File.Exists(file))File.Replace(temp,file,keepPrior?file+".previous":null);
                else File.Move(temp,file);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        sealed class DraftRow {
            internal string File="",Summary="",Video="";
            public override string ToString()=>Summary;
        }
        static DraftRow[] Recent(string root)=>ReadDrafts(root,false);
        static DraftRow[] ReadDrafts(string root,bool includeHistory){
            if(!Directory.Exists(root))return Array.Empty<DraftRow>();
            var rows=new List<DraftRow>();
            var all=new DirectoryInfo(root).EnumerateFiles("*.kkclip*")
                .Where(f=>f.Name.EndsWith(".kkclip",StringComparison.OrdinalIgnoreCase)||f.Name.EndsWith(".kkclip.previous",StringComparison.OrdinalIgnoreCase)||
                    (includeHistory && System.Text.RegularExpressions.Regex.IsMatch(f.Name,@"(?i)\.kkclip\.history[1-4]$")))
                .OrderByDescending(f=>f.LastWriteTimeUtc).Take(40);
            foreach(var f in all){
                try{
                    var d=ReadDocument(f.FullName);
                    var name=Path.GetFileName(d.Video);
                    string tag=f.Name.EndsWith(".previous",StringComparison.OrdinalIgnoreCase)?"上一次保存":f.Extension.StartsWith(".history")?"历史版本":"最新草稿";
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
                var rows=await Task.Run(()=>ReadDrafts(root,true));
                if(session!=editSession||req!=revision||projectBusy||exporting)return;
                if(rows.Length==0){ClipHint.Text="暂无可读取的本地草稿。";return;}
                var list=new ListBox{MaxHeight=390,Style=(Style)Clips.FindResource("EditList"),HorizontalContentAlignment=HorizontalAlignment.Stretch};
                ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
                foreach(var row in rows)list.Items.Add(new ListBoxItem{Content=new TextBlock{Text=row.Summary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4,5,4,5)},ToolTip=row.Video,Tag=row});
                list.SelectedIndex=0;
                if(EditorDialog("最近草稿与历史版本",list,"打开所选")&&list.SelectedItem is ListBoxItem {Tag:DraftRow selected})
                    LoadDocument(selected.File);
            }catch(Exception ex){ClipHint.Text="无法读取草稿，"+ex.Message;}
        }
        static readonly string catalogKey=RecognitionCache.Key("speech-library-v1");
        static readonly object catalogGate=new();
        static void IndexTranscript(string path,KeyValuePair<int,string>[] words){
            if(words.Length==0||!File.Exists(path))return;
            try{
                lock(catalogGate){
                    var version=RecognitionCache.Version(path);
                    var files=RecognitionCache.TryRead(catalogKey,out var raw)?
                        Newtonsoft.Json.JsonConvert.DeserializeObject<List<string>>(raw)??new List<string>():new List<string>();
                    files.RemoveAll(f=>string.Equals(f,path,StringComparison.OrdinalIgnoreCase));files.Insert(0,path);
                    foreach(var group in words.GroupBy(w=>w.Key/1800))
                        RecognitionCache.Save(RecognitionCache.Key("text|"+version+"|"+group.Key),Newtonsoft.Json.JsonConvert.SerializeObject(group.ToDictionary(x=>x.Key,x=>x.Value)));
                    RecognitionCache.Save(catalogKey,Newtonsoft.Json.JsonConvert.SerializeObject(files.Take(100)));
                }
            }catch(Exception ex){logger.Debug(ex,"本机台词检索缓存未写入");}
        }
        sealed class SpokenHit{
            public string File="",Text="",Draft="";
            public double At;
            public override string ToString()=>Path.GetFileName(File)+"  ·  "+Stamp(At)+"\n"+Text;
        }
        static List<SpokenHit> Across(string root,string query,System.Threading.CancellationToken ct){
            var hits=new List<SpokenHit>();
            string plain=SongCut.Clean(query);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string path,double at,string line,string draft){
                if(hits.Count>=100||!Matches(line)||!seen.Add(path+"|"+(int)at))return;
                hits.Add(new SpokenHit{Text=line,At=at,File=path,Draft=draft});
            }
            bool Matches(string s)=>s.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0||plain.Length>0&&SongCut.Clean(s).Contains(plain);
            if(Directory.Exists(root))
            foreach(var f in new DirectoryInfo(root).EnumerateFiles("*.kkclip").OrderByDescending(x=>x.LastWriteTimeUtc).Take(100)){
                ct.ThrowIfCancellationRequested();
                if(hits.Count>=100)break;
                try{
                    var doc=ReadDocument(f.FullName);
                    if(!MatchesVideo(doc,doc.Video))continue;
                    foreach(var layer in doc.Edit.Layers.Where(p=>p.Book!=null))
                        foreach(var c in layer.Book!.Lines)
                            if(layer.End<=0||layer.Start+c.Start<layer.End)Add(doc.Video,layer.Start+c.Start,c.Text,f.FullName);
                }catch(Exception){ }
            }
            if(RecognitionCache.TryRead(catalogKey,out var raw))
            foreach(var path in Newtonsoft.Json.JsonConvert.DeserializeObject<string[]>(raw)??Array.Empty<string>()){
                ct.ThrowIfCancellationRequested();
                if(hits.Count>=100)break;
                try{
                    ValidatePath(path);if(!File.Exists(path))continue;
                    string version=RecognitionCache.Version(path);
                    for(int i=0;i<48&&hits.Count<100;i++)
                        if(RecognitionCache.TryRead(RecognitionCache.Key("text|"+version+"|"+i),out var block))
                            foreach(var row in Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<int,string>>(block)??new Dictionary<int,string>())
                                Add(path,row.Key,row.Value,"");
                }catch(Exception){ }
            }
            return hits;
        }
        (string file,double time)? locateSpeech;
        async Task FindAcrossAsync(){
            if(projectBusy||exporting||!editingLocal||editSession==null||!CommitOpenCue())return;
            var session=editSession;int rev=revision;
            try{
                var field=new TextBox{MaxLength=100};
                if(!EditorDialog("搜索已识别的录播台词",field,"搜索")||field.Text.Trim()=="")return;
                string query=field.Text.Trim();
                Checkpoint();FlushDraft();var token=session.Token;
                ClipHint.Text="正在查找本机草稿和语音分析…";
                var rows=await Task.Run(()=>Across(DraftDirectory,query,token),token);
                if(session!=editSession||rev!=revision||projectBusy||exporting)return;
                if(rows.Count==0){ClipHint.Text="未命中，请先识别对白或分析精华标签。";return;}
                ClipHint.Text="已找到 "+rows.Count+" 处（最多显示 100 处）。";
                var list=new ListBox{Style=(Style)Clips.FindResource("EditList"),MaxHeight=350,ItemsSource=rows,SelectedIndex=0};
                if(!EditorDialog("搜索结果",list,"打开并定位")||list.SelectedItem is not SpokenHit hit)return;
                if(source.Path==hit.File){Seek(hit.At);CenterOn(hit.At);return;}
                if(hit.Draft!=""){LoadDocument(hit.Draft,hit.At);return;}
                if(MessageBox.Show(Window.GetWindow(this),"打开录播并跳至 "+Stamp(hit.At)+"？\n"+hit.File,"打开录播",MessageBoxButton.OKCancel)!=MessageBoxResult.OK)return;
                Checkpoint();FlushDraft();if(dirty&&draftFile!=null){ClipHint.Text="请先保存当前工程。";return;}
                locateSpeech=(hit.File,hit.At);
                var entry=new TimelineClip{PathName=hit.File,Title=Path.GetFileNameWithoutExtension(hit.File),Anchor="本地",Date=File.GetLastWriteTime(hit.File)};
                Sessions.SelectedIndex=-1;Sessions.ItemsSource=new[]{entry}.Concat(Sessions.Items.Cast<TimelineClip>().Where(c=>c.PathName!=entry.PathName)).ToArray();
                Sessions.SelectedIndex=0;
            }catch(OperationCanceledException){}catch(Exception ex){ClipHint.Text="无法搜索 · "+ex.Message;}
        }
        void LoadDocument(string path,double? at=null){
            if(projectBusy||exporting||!editingLocal||!CommitOpenCue())return;
            try{
                var doc=ReadDocument(path);
                if(MessageBox.Show(Window.GetWindow(this),"将打开以下原视频并读取工程引用的本地素材，请只打开可信工程。\n"+doc.Video+
                    "\n当前剪辑将关闭。缺失文件可以重新指定。","打开工程",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                if(!LocateFiles(doc,true)){ClipHint.Text="已取消，当前剪辑保留。";return;}
                Checkpoint();FlushDraft();
                if(dirty&&draftFile!=null){ClipHint.Text="当前草稿未能保存，请先另存工程。";return;}
                var entry=new TimelineClip{PathName=doc.Video,Title=Path.GetFileNameWithoutExtension(doc.Video),Anchor="本地",Date=File.GetLastWriteTime(doc.Video)};
                if(at.HasValue)doc.Position=at.Value;
                requested=doc;
                Sessions.SelectedIndex=-1;
                Sessions.ItemsSource=new[]{entry}.Concat(Sessions.Items.Cast<TimelineClip>().Where(c=>c.PathName!=entry.PathName)).ToArray();
                Sessions.SelectedIndex=0;
            }catch(Exception ex){ClipHint.Text=ex.Message;}
        }
    }
}
