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
