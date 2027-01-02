#nullable disable
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace kirakira.WPF.Services {
    internal static class PostingDesk {
        internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"PostingDesk");
        internal sealed class Item {
            public string File="",Name="",Key="",Kind="";
            public UploadOverrides Fields;
        }
        static readonly object Gate=new object();
        internal static string Draft(long uid,string file)=>RecognitionCache.Key("manual-1|"+uid+"|"+RecognitionCache.Version(file));
        static string Folder(long uid,bool preset)=>Path.Combine(Root,uid.ToString(),preset?"Templates":"Drafts");
        static string Preset(string kind,string name)=>RecognitionCache.Key("profile|"+kind+"|"+name.Trim().ToUpperInvariant());
        static string Location(long uid,bool preset,string key){
            if(uid<=0||!Regex.IsMatch(key,@"\A[a-fA-F0-9]{64}\z"))throw new InvalidDataException("投稿草稿标识无效");
            return Path.Combine(Folder(uid,preset),key+".bin");
        }
        static byte[] Salt(long uid,string key)=>Encoding.UTF8.GetBytes(uid+"|"+key);
        internal static void Save(long uid,Item item,bool preset=false){
            if(preset){
                if(item.Kind!="录播"&&item.Kind!="普通切片"&&item.Kind!="歌舞")throw new InvalidDataException("请选择投稿类型");
                if(item.Name.Length>100||item.Fields.Title.Length>80||item.Fields.Tags.Length>512||item.Fields.Desc.Length>2000)
                    throw new InvalidDataException("模板内容过长");
                item.Name=item.Name.Trim();item.Key=Preset(item.Kind,item.Name);
            }else if(item.Key!=Draft(uid,item.File))throw new InvalidDataException("录播文件已变化，请重新选择。");
            var dest=Location(uid,preset,item.Key);
            byte[] blob=ProtectedData.Protect(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(item)),Salt(uid,item.Key),DataProtectionScope.CurrentUser);
            lock(Gate){
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                string tmp=dest+"."+Guid.NewGuid().ToString("N");
                try{
                    File.WriteAllBytes(tmp,blob);
                    if(File.Exists(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);
                }finally{if(File.Exists(tmp))File.Delete(tmp);}
            }
        }
        internal static void Remove(long uid,string key,bool preset=false){lock(Gate)File.Delete(Location(uid,preset,key));}
        internal static Item Read(long uid,string key,bool preset=false){
            var file=Location(uid,preset,key);
            if(!File.Exists(file))return null;
            if(new FileInfo(file).Length>1048576)throw new InvalidDataException("草稿过大");
            var bytes=ProtectedData.Unprotect(File.ReadAllBytes(file),Salt(uid,key),DataProtectionScope.CurrentUser);
            var data=JsonConvert.DeserializeObject<Item>(Encoding.UTF8.GetString(bytes));
            if(data?.Key!=key||data.Fields==null)throw new InvalidDataException("草稿无法读取");
            return data;
        }
        internal static Item[] Items(long uid,bool preset=false){
            var path=Folder(uid,preset);
            if(uid<=0||!Directory.Exists(path))return Array.Empty<Item>();
            return new DirectoryInfo(path).EnumerateFiles("*.bin").OrderByDescending(x=>x.LastWriteTimeUtc).Take(300)
                .Select(f=>{try{return Read(uid,Path.GetFileNameWithoutExtension(f.Name),preset);}catch{return null;}})
                .Where(x=>x!=null).ToArray();
        }
        internal static string Expand(string pattern,string name,string title)=>
            Regex.Replace(pattern,@"\{(主播|标题)\}",m=>m.Groups[1].Value=="主播"?name??"":title??"");
        internal static UploadOverrides Apply(long uid,string kind,string name,string title,UploadOverrides fields){
            if(uid<=0)return fields;
            var item=Read(uid,Preset(kind,name??""),true)??Read(uid,Preset(kind,""),true);
            if(item==null)return fields;
            var p=item.Fields;
            if(!string.IsNullOrWhiteSpace(p.Title))fields.Title=Expand(p.Title,name,title);
            if(!string.IsNullOrWhiteSpace(p.Tags))fields.Tags=Expand(p.Tags,name,title);
            if(!string.IsNullOrWhiteSpace(p.Desc))fields.Desc=Expand(p.Desc,name,title);
            return fields;
        }
        internal static string State(UploadHistoryStore.Receipt r){
            string s=r.Status??"";
            if(r.Pending||s.Contains("待核实")||s.Contains("待核对"))return "待核实";
            if(s.Contains("退回")||s.Contains("未通过")||s.Contains("失败")||s.Contains("被拒"))return "需处理";
            if(r.Checked&&r.Aid>0)return "已完成";
            if(r.Aid>0||!string.IsNullOrEmpty(r.BV))return "审核中 / 待复核";
            return "待投稿";
        }
        internal static string Advice(Exception e){
            if(e is FileNotFoundException||e is DirectoryNotFoundException||e is InvalidDataException||e is UnauthorizedAccessException)
                return "请检查源文件、封面及访问权限。";
            if(e is System.Net.Http.HttpRequestException||e is TimeoutException||e is System.Threading.Tasks.TaskCanceledException)
                return "网络异常，请检查连接。若已经提交，请先核对创作中心。";
            if(e.Message.Contains("登录")||e.Message.Contains("账号"))return "请在「我的」重新登录并核对账号。";
            return "请核对分区、标签及账号状态。";
        }
    }
}
