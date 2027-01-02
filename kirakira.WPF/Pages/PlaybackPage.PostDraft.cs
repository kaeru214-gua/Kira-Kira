#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using kirakira.WPF.Services;

namespace kirakira.WPF.Pages
{
    public partial class PlaybackPage
    {
        // A waiting post is only a draft. Neither a cookie nor consent crosses a restart.
        sealed class PostDraft
        {
            public int Version=1;
            public DateTime When;
            public long Uid;
            public string Title="",Description="",Tags="",Source="";
            public string[] Files=Array.Empty<string>();
            public long[] Bytes=Array.Empty<long>(),Modified=Array.Empty<long>();
            public byte[] Cover=Array.Empty<byte>();

            internal static PostDraft Capture(DateTime when,long uid,UploadOverrides post,string[] paths){
                var items=paths.Select(p=>new FileInfo(p)).ToArray();
                var cover=new FileInfo(post.CoverPath!);
                if(cover.Length>8*1024*1024)throw new IOException("封面超过 8 MB，请先缩小封面。");
                var doc=new PostDraft{When=when,Uid=uid,Title=post.Title??"",Description=post.Desc??"",
                    Tags=post.Tags??"",Source=post.Source??"",Files=items.Select(f=>f.FullName).ToArray(),
                    Bytes=items.Select(f=>f.Length).ToArray(),Modified=items.Select(f=>f.LastWriteTimeUtc.Ticks).ToArray(),
                    Cover=File.ReadAllBytes(cover.FullName)};
                doc.Validate();
                return doc;
            }

            void Validate(){
                if(Version!=1||Uid<=0||When==default||string.IsNullOrWhiteSpace(Title)||Title.Length>80||
                   Description==null||Description.Length>2000||string.IsNullOrWhiteSpace(Tags)||Tags.Length>4096||
                   string.IsNullOrWhiteSpace(Source)||Source.Length>200||Files==null||Bytes==null||Modified==null||
                   Files.Length==0||Files.Length>500||Bytes.Length!=Files.Length||Modified.Length!=Files.Length||
                   Cover==null||Cover.Length==0||Cover.Length>8*1024*1024)
                    throw new InvalidDataException("定时记录不完整，请回剪辑页重新核对。");
                foreach(var file in Files){
                    ValidatePath(file);
                    if(!file.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("定时记录中的成片格式无效。");
                }
            }
            internal void Check(long uid,ClipReceipt receipt){
                Validate();
                if(receipt.Pending||!string.IsNullOrWhiteSpace(receipt.Bvid))
                    throw new InvalidOperationException("这份稿件已提交或结果待核实，请先查 B 站创作中心。");
                if(uid!=Uid)throw new InvalidOperationException("请先登录原投稿账号，UID "+Uid+"。");
                if(receipt.Files==null||!Files.SequenceEqual(receipt.Files,StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("分段文件或顺序已变化，请回剪辑页重新核对。");
                for(int i=0;i<Files.Length;i++){
                    var f=new FileInfo(Files[i]);
                    if(!f.Exists||f.Length!=Bytes[i]||f.LastWriteTimeUtc.Ticks!=Modified[i])
                        throw new IOException("成片丢失或已改变，请先检查 "+f.Name);
                }
            }
            internal void Write(string path,bool replace){
                Validate();
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    File.WriteAllText(temp,JsonConvert.SerializeObject(this));
                    if(replace)File.Replace(temp,path,null);else File.Move(temp,path);
                    PostListChanged++;
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
            internal static PostDraft Read(string path){
                if(new FileInfo(path).Length>16*1024*1024)throw new IOException("定时记录异常。");
                var data=JsonConvert.DeserializeObject<PostDraft>(File.ReadAllText(path),new JsonSerializerSettings{
                    TypeNameHandling=TypeNameHandling.None,MaxDepth=6,CheckAdditionalContent=true
                })??throw new InvalidDataException("定时记录为空。");
                data.Validate();return data;
            }
        }
        internal static int PostListChanged;
        internal static System.Threading.Tasks.Task<TaskBoard.Row[]> ListPostsAsync(){
            var active=new HashSet<string>(Submitting,StringComparer.OrdinalIgnoreCase);
            return System.Threading.Tasks.Task.Run(()=>InterruptedPosts(active).ToArray());
        }
        static string PostDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            kirakiraVersion.ProfileName,"ClipSchedule");
        static string PostFile(string receipt)=>Path.Combine(PostDirectory,Path.GetFileName(receipt));
        static string ReceiptFor(string draft){
            var name=Path.GetFileName(draft);
            if(!Regex.IsMatch(name,@"\A[A-F0-9]{64}\.json\z")||
                !string.Equals(Path.GetFullPath(draft),Path.Combine(PostDirectory,name),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("定时记录路径异常。");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName,"clip-receipts",name);
        }
        static FileStream ReservePost(string file){
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            return new FileStream(file+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        internal static (DateTime when,string title)[] ScheduleFor(long uid){
            var items=new List<(DateTime when,string title)>();
            if(Directory.Exists(PostDirectory))
                foreach(var file in Directory.EnumerateFiles(PostDirectory,"*.json")){
                    try{
                        var post=PostDraft.Read(file);
                        if(post.Uid==uid)items.Add((post.When,post.Title));
                    }catch(Exception ex){logger.Debug(ex,"无法读取定时稿件");}
                }
            return items.OrderBy(x=>x.when).ToArray();
        }
        internal static IEnumerable<TaskBoard.Row> InterruptedPosts(HashSet<string> active){
            if(!Directory.Exists(PostDirectory))return Array.Empty<TaskBoard.Row>();
            var result=new List<TaskBoard.Row>();
            foreach(var path in Directory.EnumerateFiles(PostDirectory,"*.json")){
                string receipt;
                try{receipt=ReceiptFor(path);}catch(InvalidDataException){continue;}
                if(active.Contains(receipt))continue;
                string label="定时记录无法打开",status="可移除此记录，保留视频";
                try{
                    var d=PostDraft.Read(path);
                    label=d.Title;
                    status="等待重新确认 · "+d.When.ToString("yyyy-MM-dd HH:mm")+" · "+d.Files.Length+" P";
                }catch(Exception ex){logger.Debug(ex,"读取待恢复投稿失败");}
                result.Add(new TaskBoard.Row("待恢复",label,status,null,false){PostPath=path});
            }
            return result;
        }
        internal static async System.Threading.Tasks.Task ReviewQueue(System.Windows.Window owner){
            var active=new HashSet<string>(Submitting,StringComparer.OrdinalIgnoreCase);
            var rows=await System.Threading.Tasks.Task.Run(()=>{
                var items=new List<(string label,string path,bool draft)>();
                foreach(var row in InterruptedPosts(new HashSet<string>())){
                    string path=row.PostPath!;
                    items.Add(((active.Contains(ReceiptFor(path))?"定时中  ·  ":"待恢复  ·  ")+row.Title,path,false));
                }
                if(Directory.Exists(DraftDirectory)){
                    foreach(var f in new DirectoryInfo(DraftDirectory).EnumerateFiles("*.kkclip").OrderByDescending(x=>x.LastWriteTimeUtc).Take(30)){
                        try{
                            var doc=ReadDocument(f.FullName);
                            if(doc.Edit.Ranges.Length==0)continue;
                            var label=string.IsNullOrWhiteSpace(doc.Title)?Path.GetFileName(doc.Video):doc.Title;
                            items.Add(("草稿  ·  "+f.LastWriteTime.ToString("MM-dd HH:mm")+"  "+label,f.FullName,true));
                        }catch(Exception ex){logger.Debug(ex,"剪辑草稿读取失败");}
                    }
                }
                return items;
            });
            var panel=new System.Windows.Controls.StackPanel{Margin=new System.Windows.Thickness(14)};
            var dialog=new System.Windows.Window{Owner=owner,Title="批量核对 · 仅查看，恢复需分别确认",Width=590,Height=Math.Min(620,System.Windows.SystemParameters.WorkArea.Height-60),
                WindowStartupLocation=System.Windows.WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
            dialog.SetResourceReference(System.Windows.Window.BackgroundProperty,"MacCardBrush");dialog.SetResourceReference(System.Windows.Window.ForegroundProperty,"MacTextPrimaryBrush");
            var list=new System.Windows.Controls.ListBox{MaxHeight=170};
            foreach(var item in rows)list.Items.Add(item.label);
            var add=new System.Windows.Controls.Button{Content="选择多个剪辑工程…",Margin=new System.Windows.Thickness(0,0,0,8),HorizontalAlignment=System.Windows.HorizontalAlignment.Left};
            add.SetResourceReference(System.Windows.Controls.Control.StyleProperty,"MacQuietButtonStyle");
            add.Click+=(_,__)=>{
                var pick=new Microsoft.Win32.OpenFileDialog{Filter="剪辑工程|*.kkclip",Multiselect=true};
                if(pick.ShowDialog(dialog)!=true)return;
                int first=rows.Count;
                foreach(var path in pick.FileNames.Distinct(StringComparer.OrdinalIgnoreCase)){
                    if(rows.Any(x=>string.Equals(x.path,path,StringComparison.OrdinalIgnoreCase)))continue;
                    var label="工程  ·  "+Path.GetFileName(path);
                    rows.Add((label,path,true));list.Items.Add(label);
                }
                if(rows.Count>first){list.SelectedIndex=first;list.ScrollIntoView(list.SelectedItem);}
            };
            panel.Children.Add(add);
            var details=new System.Windows.Controls.TextBlock{TextWrapping=System.Windows.TextWrapping.Wrap,Margin=new System.Windows.Thickness(0,9,0,6)};
            var preview=new System.Windows.Controls.Image{MaxHeight=178};
            panel.Children.Add(list);panel.Children.Add(details);panel.Children.Add(preview);
            list.SelectionChanged+=(_,__)=>{
                preview.Source=null;int index=list.SelectedIndex;if(index<0)return;
                try{
                    byte[] image;
                    if(rows[index].draft){
                        var project=ReadDocument(rows[index].path);
                        details.Text=(string.IsNullOrWhiteSpace(project.Title)?"尚未填写标题":project.Title)+
                            "\n标签  "+project.Tags+"\n来源  "+project.Origin+"\n简介  "+project.Intro+
                            "\n"+project.Edit.Ranges.Length+" 个选段"+(MatchesVideo(project,project.Video)?"":" · 原片缺失或已修改");
                        if(project.Template){details.Text+="\n自动封面将在导出时生成，请在投稿前核对。";return;}
                        if(string.IsNullOrEmpty(project.Cover)){details.Text+="\n尚未指定封面";return;}
                        image=Convert.FromBase64String(project.Cover!);
                    }else{
                    var doc=PostDraft.Read(rows[index].path);
                    details.Text=doc.Title+"\n"+doc.When.ToString("yyyy-MM-dd HH:mm")+"  /  UID "+doc.Uid+"\n标签  "+doc.Tags+
                        "\n来源  "+doc.Source+"\n"+doc.Files.Length+" 个文件"+(doc.Files.Any(f=>!File.Exists(f))?" · 有文件缺失":"");
                    image=doc.Cover;
                    }
                    using var bytes=new MemoryStream(image);
                    var bmp=new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();bmp.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;bmp.DecodePixelWidth=360;
                    bmp.StreamSource=bytes;bmp.EndInit();preview.Source=bmp;
                }catch(Exception ex){details.Text="记录或封面无法读取 · "+ex.Message;}
            };
            if(rows.Count>0)list.SelectedIndex=0;
            else details.Text="可选择多个已保存的工程，逐个核对封面、标题和标签。不会提交或改变定时任务。";
            dialog.Content=new System.Windows.Controls.ScrollViewer{Content=panel};dialog.ShowDialog();
        }
        internal static void ForgetPost(string path){
            if(Submitting.Contains(ReceiptFor(path)))throw new IOException("任务正在运行，请使用取消定时。");
            using var lease=ReservePost(path);
            File.Delete(path);PostListChanged++;
        }
        static ClipReceipt CheckPostRecord(string receiptPath,PostDraft doc,UserSession? session){
            if(session==null||string.IsNullOrWhiteSpace(session.Cookie))throw new InvalidOperationException("请先在「我的」登录原投稿账号。");
            if(!File.Exists(receiptPath)||new FileInfo(receiptPath).Length>2*1024*1024)
                throw new InvalidDataException("缺少投稿记录，无法确认提交状态，请先查创作中心。");
            var receipt=JsonConvert.DeserializeObject<ClipReceipt>(File.ReadAllText(receiptPath),new JsonSerializerSettings{
                TypeNameHandling=TypeNameHandling.None,MaxDepth=6,CheckAdditionalContent=true
            })??throw new InvalidDataException("无法读取原投稿记录。");
            doc.Check(session.Uid,receipt);return receipt;
        }
    }
}
