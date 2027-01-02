using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>已成功投稿的本地录制，避免启动扫描时重复上传。</summary>
    public static class UploadHistoryStore
    {
        private static readonly ILogger Logger = Log.ForContext(typeof(UploadHistoryStore));
        private static readonly object Gate = new object();

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            kirakiraVersion.ProfileName, "uploaded_history.json");

        public static string Key(long roomId, string directory, string baseName)
            => roomId + "|" + Path.GetFullPath(directory).ToLowerInvariant() + "|" + baseName.ToLowerInvariant();

        internal sealed class Receipt{
            public string ArchiveFolder="",SourceFolder="",OutputFolder="";
            public string Quality="",ContentKey="",VisualKey="",PreviousVisual="",PreviousKey="";
            public string Title="",Session="",BV="",Cover="",Status="",Recording="",Remux="",Compression="",Archive="";
            [JsonIgnore] internal string ReceiptName="";
            public long Aid;
            public bool Pending,Checked,PreviousPending;
            public string PreviousTitle="",PreviousCover="";
            public DateTime Updated,LastCheck;
            [JsonIgnore] internal bool NeedsAttention => Pending || (Aid>0||!string.IsNullOrWhiteSpace(BV))&&!Checked ||
                new[]{Status,Recording,Remux,Compression,Archive,Quality}.Any(x=>!string.IsNullOrEmpty(x)&&
                    new[]{"失败","退回","未通过","异常中断","待处理","损坏","缺少","不完整"}.Any(x.Contains));
            static string Stage(string text)=>string.IsNullOrWhiteSpace(text)?"暂无记录":text;
            public override string ToString()=>Updated.ToString("MM-dd HH:mm")+"  "+(Title.Length>0?Title:Session)+"  "+BV+"\n"+
                $"录制 {Stage(Recording)}  →  转封装 {Stage(Remux)}  →  压制 {Stage(Compression)}\n投稿 {Stage(Status)}  →  归档 {Stage(Archive)}"+
                (Quality.Length>0?"\n"+Quality:"")+
                (Cover.Length>0?"\n封面  "+Cover:"");
        }
        static readonly string ReceiptDir=Path.Combine(Path.GetDirectoryName(FilePath)!,"session-history");
        static string ReceiptFile(string source){
            string key=Path.ChangeExtension(Path.GetFullPath(source),null).ToUpperInvariant();
            using var hash=System.Security.Cryptography.SHA256.Create();
            return Path.Combine(ReceiptDir,BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-","")+".json");
        }
        static Receipt ReadReceipt(string file)=>File.Exists(file)?
            JsonConvert.DeserializeObject<Receipt>(File.ReadAllText(file))??throw new InvalidDataException("场次记录为空"):new Receipt();
        internal static void Record(string path,Action<Receipt> change,bool required=false){
            try{ChangeFile(ReceiptFile(path),r=>{r.Session=Path.GetFileNameWithoutExtension(path);r.SourceFolder=Path.GetDirectoryName(Path.GetFullPath(path))??"";change(r);},required);}
            catch(Exception ex)when(!required){Logger.Warning(ex,"场次记录路径无法读取");}
        }
        static void ChangeFile(string file,Action<Receipt> change,bool required){
            try{
                lock(Gate){
                    Directory.CreateDirectory(ReceiptDir);
                    var row=ReadReceipt(file);
                    var before=JsonConvert.SerializeObject(row);
                    change(row);
                    if(File.Exists(file)&&before==JsonConvert.SerializeObject(row))return;
                    row.Updated=DateTime.Now;
                    string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{
                        File.WriteAllText(tmp,JsonConvert.SerializeObject(row));
                        if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
                    }finally{if(File.Exists(tmp))File.Delete(tmp);}
                }
            }catch(Exception ex){if(required)throw;Logger.Warning(ex,"保存场次进度失败");}
        }
        internal static void Waiting(string path,string reason){
            try{
                lock(Gate){
                    var r=ReadReceipt(ReceiptFile(path));
                    if(!r.Pending&&r.Aid==0&&r.Status!=reason)
                        Record(path,row=>row.Status=reason);
                }
            }catch(Exception ex){Logger.Debug(ex,"等待状态写入失败");}
        }
        internal static bool RecoverMark(long room,string dir,string stem){
            var path=Path.Combine(dir,stem+".mp4");
            try{
                lock(Gate){
                    var row=ReadReceipt(ReceiptFile(path));
                    if(row.Pending||row.Aid<=0||string.IsNullOrEmpty(row.BV))return false;
                    Mark(room,dir,stem);return Contains(room,dir,stem);
                }
            }catch{return false;}
        }
        // FLV and MP4 for a session share one receipt. Claim it before any transfer,
        // including the manual path and the final archive cleanup.
        static readonly HashSet<string> active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        sealed class Claim:IDisposable{
            string? key;
            internal Claim(string file){key=file;}
            public void Dispose(){lock(Gate){if(key!=null)active.Remove(key);key=null;}}
        }
        internal static IDisposable? Reserve(string path){
            var file=ReceiptFile(path);
            lock(Gate)return active.Add(file)?new Claim(file):null;
        }
        static string Revision(Receipt row)=>row.Aid+"|"+row.BV+"|"+row.Pending+"|"+row.Updated.Ticks;
        internal static string? Confirmation(string path){
            lock(Gate){
                var row=ReadReceipt(ReceiptFile(path));
                return row.Pending||row.Aid>0?Revision(row):null;
            }
        }
        internal static bool Protected(string path){
            try{lock(Gate){var r=ReadReceipt(ReceiptFile(path));return r.Pending||r.Aid>0;}}
            catch{return true;}
        }
        internal static Receipt[] Recent(){
            lock(Gate){
                if(!Directory.Exists(ReceiptDir))return Array.Empty<Receipt>();
                var list=new List<Receipt>();
                foreach(var file in new DirectoryInfo(ReceiptDir).EnumerateFiles("*.json").OrderByDescending(x=>x.LastWriteTimeUtc).Take(300))
                    try{var row=ReadReceipt(file.FullName);row.ReceiptName=file.Name;list.Add(row);}catch(Exception){ }
                return list.ToArray();
            }
        }
        internal static void BeginSubmit(string path,string title,string cover,bool automatic)
            => StartSubmission(path,title,cover,null); // No explicit approval means no overwrite, even for manual posts.
        internal static void StartSubmission(string path,string title,string cover,string? approval)=>StartWithSample(path,title,cover,approval,null);
        internal static void StartWithSample(string path,string title,string cover,string? approval,string? sample)
            => StartWithFingerprint(path,title,cover,approval,sample,"");
        internal static void StartWithFingerprint(string path,string title,string cover,string? approval,string? sample,string visual){
            Record(path,r=>{
                if((r.Pending||r.Aid>0) && (approval==null||approval!=Revision(r)))
                    throw new InvalidOperationException("已有投稿或状态已变化，请核实创作中心后再操作。");
                // Retain any earlier accepted BV through an unsuccessful resubmission.
                r.PreviousVisual=r.VisualKey;r.PreviousKey=r.ContentKey;
                r.VisualKey=visual;
                if(sample!=null)r.ContentKey=sample;
                r.PreviousPending=r.Pending;r.PreviousTitle=r.Title;r.PreviousCover=r.Cover;
                r.Title=title;r.Cover=cover;r.Pending=true;
                r.LastCheck=default;r.Status="提交结果待核实，暂停自动重试";
            },true);
        }
        internal static void Rejected(string path){
            Record(path,r=>{
                r.Pending=r.PreviousPending;r.ContentKey=r.PreviousKey;r.VisualKey=r.PreviousVisual;
                if(r.Aid>0||r.Pending){r.Title=r.PreviousTitle;r.Cover=r.PreviousCover;}
                r.Status=r.Pending?"重新提交被拒，原稿件仍需核对":r.Aid>0?"重新提交被拒，保留上次稿件":"投稿未通过，请检查分区、文案或验证码";
            },true);
        }
        internal static void Accepted(string path,long aid,string bv){
            if(aid<=0||!System.Text.RegularExpressions.Regex.IsMatch(bv??"",@"\ABV[A-Za-z0-9]{10}\z"))
                throw new InvalidDataException("稿件编号异常，请到创作中心核实。");
            Record(path,r=>{if(!r.Pending)throw new InvalidOperationException("未找到对应提交，请核实稿件。");r.Aid=aid;r.BV=bv!;r.Pending=false;r.Checked=false;r.Status="已提交，等待复核";},true);
        }
        internal static bool Matches(string json,long aid,string bv){
            var data=Newtonsoft.Json.Linq.JObject.Parse(json);
            return aid>0&&!string.IsNullOrWhiteSpace(bv)&&(int?)data["code"]==0&&
                (long?)data["data"]?["aid"]==aid&&(string?)data["data"]?["bvid"]==bv&&
                (int?)data["data"]?["state"]==0;
        }
        static readonly System.Net.Http.HttpClient verifyClient=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(8)};
        internal static bool ApplyReview(Receipt row,string requested,string json){
            if(row.Pending||row.BV!=requested||string.IsNullOrWhiteSpace(requested))return false;
            var result=Newtonsoft.Json.Linq.JObject.Parse(json);
            if((int?)result["code"]!=0)return false;
            var data=result["data"];
            long aid=(long?)data?["aid"]??0;
            if(aid<=0||(string?)data?["bvid"]!=requested||row.Aid!=aid&&!(row.Aid==0&&row.Session.EndsWith(".clip-note",StringComparison.OrdinalIgnoreCase)))return false;
            if((int?)data?["state"]==-2){
                row.Checked=false;
                var reason=(string?)data?["reject_reason"];
                row.Status="稿件已退回，"+(string.IsNullOrWhiteSpace(reason)?"请到创作中心查看原因":reason!.Substring(0,Math.Min(180,reason.Length)));
                return true;
            }
            if(!Matches(json,aid,requested))return false;
            row.Checked=true;row.Status="投稿已复核";row.Aid=aid;return true;
        }
        internal static bool Due(Receipt row,DateTime now)
            => !row.Pending&&!row.Checked&&!row.Status.Contains("退回")&&
               row.LastCheck<now.AddMinutes(-15)&&
               System.Text.RegularExpressions.Regex.IsMatch(row.BV??"",@"\ABV[A-Za-z0-9]{10}\z")&&
               (row.Aid>0||row.Session.EndsWith(".clip-note",StringComparison.OrdinalIgnoreCase));
        internal static async System.Threading.Tasks.Task PollRecent(){
            try{
                var now=DateTime.UtcNow;
                foreach(var row in Recent().Where(x=>Due(x,now)).OrderBy(x=>x.LastCheck).Take(3))
                    await CheckOne(row).ConfigureAwait(false);
            }catch(Exception ex){Serilog.Log.Debug("自动复核暂不可用 {Reason}",ex.GetType().Name);}
        }
        internal static async System.Threading.Tasks.Task<string> CheckOne(Receipt item){
            if(item.Pending||!System.Text.RegularExpressions.Regex.IsMatch(item.BV??"",@"\ABV[A-Za-z0-9]{10}\z")||
                !System.Text.RegularExpressions.Regex.IsMatch(item.ReceiptName,@"\A[A-F0-9]{64}\.json\z"))
                return "没有可复核的稿件号，请先到创作中心核实。";
            var file=Path.Combine(ReceiptDir,item.ReceiptName);
            ChangeFile(file,r=>{if(r.BV==item.BV&&!r.Pending)r.LastCheck=DateTime.UtcNow;},true);
            using var req=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                "https://api.bilibili.com/x/web-interface/view?bvid="+Uri.EscapeDataString(item.BV!));
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 KiraKira/2");
            req.Headers.Referrer=new Uri("https://www.bilibili.com/");
            using var response=await verifyClient.SendAsync(req).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)return "查询失败，未修改状态。";
            string json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            string status="未能确认公开状态，已保留记录，请到创作中心核实。";
            lock(Gate){
                if(!File.Exists(file))return "记录已变化，请刷新。";
                var current=ReadReceipt(file);
                if(!ApplyReview(current,item.BV!,json))return status;
                ChangeFile(file,r=>{if(ApplyReview(r,item.BV!,json)){status=r.Status;r.LastCheck=DateTime.UtcNow;}},true);
            }
            return status;
        }
        internal static async System.Threading.Tasks.Task<bool> Verify(string path,bool uploaded){
            try{
                Receipt r;
                lock(Gate)r=ReadReceipt(ReceiptFile(path));
                if(r.Pending)return false;
                if(r.Aid<=0){
                    if(uploaded&&r.Status=="")Record(path,x=>x.Status="旧记录缺少 BV 号，保留原片");
                    return !uploaded;
                }
                if(!uploaded)return false;
                if(r.Checked)return true;
                if(r.LastCheck>DateTime.UtcNow.AddMinutes(-15))return false;
                Record(path,x=>x.LastCheck=DateTime.UtcNow);
                using var request=new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get,
                    "https://api.bilibili.com/x/web-interface/view?bvid="+Uri.EscapeDataString(r.BV));
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 KiraKira/2");
                request.Headers.Referrer=new Uri("https://www.bilibili.com/");
                using var response=await verifyClient.SendAsync(request).ConfigureAwait(false);
                if(!response.IsSuccessStatusCode)return false;
                string json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if(!Matches(json,r.Aid,r.BV)){
                    var info=Newtonsoft.Json.Linq.JObject.Parse(json)["data"];
                    if((long?)info?["aid"]==r.Aid&&(string?)info?["bvid"]==r.BV&&(int?)info?["state"]==-2)
                        Record(path,x=>{ApplyReview(x,r.BV,json);});
                    return false;
                }
                bool same=false;
                Record(path,x=>{if(!x.Pending&&x.BV==r.BV&&x.Aid==r.Aid){x.Checked=true;x.Status="投稿已复核";same=true;}},true);
                return same;
            }catch(Exception ex){Logger.Debug("稿件复核未完成 {Reason}",ex.GetType().Name);return false;}
        }
        internal static bool Allowed(string path,bool uploaded){
            try{lock(Gate){
                var r=ReadReceipt(ReceiptFile(path));
                return !r.Pending&&(uploaded?r.Checked&&r.Aid>0:r.Aid==0);
            }}catch{return false;}
        }
        public static bool Contains(long roomId, string directory, string baseName)
        {
            try
            {
                lock (Gate)
                    return LoadRaw().Contains(Key(roomId, directory, baseName), StringComparer.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void Mark(long roomId, string directory, string baseName)
        {
            try
            {
                lock (Gate)
                {
                    var list = LoadRaw();
                    var key = Key(roomId, directory, baseName);
                    if (!list.Contains(key, StringComparer.OrdinalIgnoreCase))
                    {
                        list.Add(key);
                        var dir = Path.GetDirectoryName(FilePath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        string tmp=FilePath+".tmp";
                        File.WriteAllText(tmp, JsonConvert.SerializeObject(list, Formatting.Indented));
                        if(File.Exists(FilePath))File.Replace(tmp,FilePath,null);else File.Move(tmp,FilePath);
                    }
                }
            }
            catch (Exception ex) { Logger.Warning(ex, "[上传] 保存上传历史失败"); }
        }

        private static List<string> LoadRaw()
        {
            try
            {
                if (!File.Exists(FilePath)) return new List<string>();
                return JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(FilePath))
                       ?? new List<string>();
            }
            catch { return new List<string>(); }
        }
    }
}
