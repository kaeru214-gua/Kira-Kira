using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using kirakira.Core;
using kirakira.WPF.Pages;
using Newtonsoft.Json;

#nullable enable
namespace kirakira.WPF.Services
{
    internal static class UpdateBackup
    {
        private static readonly string[] Preferences={"path.json","AppearanceSettings.json","LivePreferences.json","VideoPreferences.json",
            "BiliUploadSettings.json","VideoCompressSettings.json","DanmakuConvertSettings.json"};
        private static readonly string[] ProfileFiles={"config.json","kirakira-mode.json","gekota-mode.json"};
        private static string Snapshot=>Path.Combine(RoomLists.Folder,"before-update.bin");

        internal static void Prepare(string temp,string app,IRecorder? recorder)
        {
            if(recorder==null)throw new InvalidDataException("录播服务尚未就绪，无法备份设置");
            var profile=Path.GetDirectoryName(recorder.Config.ConfigPathOverride??"");
            if(string.IsNullOrEmpty(profile))profile=new WorkDirectoryLoader().Read().Path;
            if(string.IsNullOrEmpty(profile))throw new InvalidDataException("无法定位配置目录，已暂停安装");
            CheckData(app,profile!);
            recorder.SaveConfig();
            RoomLists.Backup(recorder);
            CheckData(app,profile!);
            Capture(app,profile!,Snapshot);
            // Inno Setup rolls back its own installation. Keep the previous client binaries
            // separately in case setup was interrupted after replacing part of the client.
            var fallback=Directory.CreateDirectory(Path.Combine(temp,"previous")).FullName;
            foreach(var file in Directory.EnumerateFiles(app,"*",SearchOption.TopDirectoryOnly))
            {
                var name=Path.GetFileName(file);
                if(name.Equals("kirakira.WPF.exe",StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("kirakira.WPF.exe.config",StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                    File.Copy(file,Path.Combine(fallback,name));
            }
            if(!File.Exists(Path.Combine(fallback,"kirakira.WPF.exe")))throw new InvalidDataException("未找到原程序，已暂停更新");
        }

        internal static string CheckWork(string local,string roaming){
            // Only app-managed drafts and receipts. Do not follow media paths or scan the recording drive.
            var trouble=new List<string>();
            void Read(string path,string label,bool history){
                try{
                    if(new FileInfo(path).Length>32*1024*1024)throw new InvalidDataException();
                    using var input=File.OpenText(path);
                    using var reader=new JsonTextReader(input){MaxDepth=32,DateParseHandling=DateParseHandling.None};
                    var value=Newtonsoft.Json.Linq.JToken.ReadFrom(reader);
                    if(reader.Read())throw new InvalidDataException();
                    if(history){
                        if(value is not Newtonsoft.Json.Linq.JArray list||list.Any(x=>x.Type!=Newtonsoft.Json.Linq.JTokenType.String))
                            throw new InvalidDataException();
                    }else if(value is not Newtonsoft.Json.Linq.JObject item||
                        (label=="剪辑草稿"&&(item.GetValue("Version",StringComparison.OrdinalIgnoreCase)?.ToString()!="1"||
                        item.GetValue("Edit",StringComparison.OrdinalIgnoreCase) is not Newtonsoft.Json.Linq.JObject)))
                        throw new InvalidDataException();
                }catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is InvalidDataException||ex is JsonException){
                    trouble.Add(label+"（"+Path.GetFileName(path)+"）");
                }
            }
            void Scan(string dir,string filter,string label){
                if(!Directory.Exists(dir))return;
                try{
                    foreach(var file in Directory.EnumerateFiles(dir,filter)){
                        int previous=trouble.Count;
                        Read(file,label,false);
                        if(trouble.Count>previous)break;
                    }
                }catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException){trouble.Add(label);}
            }
            var historyFile=Path.Combine(roaming,"uploaded_history.json");
            if(File.Exists(historyFile))Read(historyFile,"投稿历史",true);
            Scan(Path.Combine(local,"ClipDrafts"),"*.kkclip","剪辑草稿");
            Scan(Path.Combine(roaming,"session-history"),"*.json","场次记录");
            return string.Join("、",trouble);
        }

        internal static void CheckData(string app,string profile){
            foreach(string name in Preferences.Concat(ProfileFiles)){
                var file=Path.Combine(Preferences.Contains(name)?app:profile,name);
                if(!File.Exists(file))continue;
                try{
                    if(new FileInfo(file).Length>32*1024*1024)throw new InvalidDataException();
                    using var input=File.OpenText(file);
                    using var reader=new JsonTextReader(input){MaxDepth=96,DateParseHandling=DateParseHandling.None};
                    var obj=Newtonsoft.Json.Linq.JObject.Load(reader);
                    if(reader.Read())throw new InvalidDataException();
                    Newtonsoft.Json.Linq.JToken? Get(string k)=>obj.GetValue(k,StringComparison.OrdinalIgnoreCase);
                    if(name=="path.json"&&!Path.IsPathRooted((string?)Get("Path")??""))throw new InvalidDataException();
                    if(name=="config.json"){
                        int version=(int?)Get("version")??0;
                        if(version<1||version>3)throw new InvalidDataException();
                        if(version==3&&Get("rooms") is Newtonsoft.Json.Linq.JToken rooms&&rooms.Type!=Newtonsoft.Json.Linq.JTokenType.Array)
                            throw new InvalidDataException();
                    }
                }catch(Exception e)when(e is IOException||e is InvalidDataException||e is JsonException||e is UnauthorizedAccessException||e is ArgumentException||e is OverflowException||e is FormatException||e is InvalidCastException){
                    throw new InvalidDataException("更新前检查未通过，"+name+" 无法读取或版本不兼容。已保留原设置，请检查配置再更新。");
                }
            }
        }

        static readonly string Pending=Path.Combine(RoomLists.Folder,"restore-next.bin");
        static readonly string[] LocalFiles={"GlobalKeys.json","clip-workspace.json","clip-chat.json","clip-templates.json","subtitle-styles.json","favorite-assets.txt","favorite-assets.groups.json","processing-hours.json","live-marks.json","clip-dictionary.txt"};
        static string? Extra(string key)
        {
            var local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName);
            var roaming=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),kirakiraVersion.ProfileName);
            if(LocalFiles.Contains(key))return Path.Combine(local,key);
            if(key=="material_settings.json")return Path.Combine(roaming,key);
            if(key=="SongStyles/Default.ass")return Path.Combine(roaming,"SongStyles","Default.ass");
            if(System.Text.RegularExpressions.Regex.IsMatch(key,@"\ACoverTemplates/((record|song|duo|group|clip)\.json|[a-f0-9]{32}\.png)\z"))
                return Path.Combine(roaming,key.Replace('/','\\'));
            return null;
        }
        internal static void Export(IRecorder rec,string dest){
            var profile=Path.GetDirectoryName(rec.Config.ConfigPathOverride??"");
            if(string.IsNullOrEmpty(profile))throw new InvalidDataException("未找到配置目录");
            rec.SaveConfig();
            CheckData(AppContext.BaseDirectory,profile!);
            Capture(AppContext.BaseDirectory,profile!,dest,true);
        }
        internal static void Schedule(string src){
            if(new FileInfo(src).Length>192*1024*1024)throw new InvalidDataException("备份过大");
            var content=File.ReadAllBytes(src);
            var data=Decode(content,new WorkDirectoryLoader().Read().Path??"");
            if(!data.ContainsKey("config.json"))throw new InvalidDataException("缺少直播间配置");
            Directory.CreateDirectory(RoomLists.Folder);
            Replace(Pending,content);
        }
        static void ApplyPending(){
            if(!File.Exists(Pending))return;
            try{
                using var current=System.Diagnostics.Process.GetCurrentProcess();
                if(System.Diagnostics.Process.GetProcessesByName(current.ProcessName).Length>1)return;
                var profile=new WorkDirectoryLoader().Read().Path;
                if(string.IsNullOrEmpty(profile))throw new InvalidDataException("找不到配置目录");
                Capture(AppContext.BaseDirectory,profile!,Path.Combine(RoomLists.Folder,"before-restore.bin"),true);
                Restore(AppContext.BaseDirectory,profile!,Pending);
                File.Delete(Pending);
            }catch(Exception ex){
                MessageBox.Show("未能完整恢复，备份已保留。"+ex.Message,"恢复设置");
            }
        }
        internal static void Capture(string app,string profile,string destination,bool extended=false)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var data=new Dictionary<string,byte[]>();
            data.Add("profile",Encoding.UTF8.GetBytes(Path.GetFullPath(profile)));
            foreach(var name in Preferences.Concat(ProfileFiles))
            {
                var file=Path.Combine(Preferences.Contains(name)?app:profile,name);
                if(File.Exists(file))data.Add(name,File.ReadAllBytes(file));
            }
            if(extended){
                var extras=LocalFiles.Concat(new[]{"material_settings.json","SongStyles/Default.ass"}).ToList();
                if(Directory.Exists(CoverPlan.Root))
                    foreach(var name in Directory.EnumerateFiles(CoverPlan.Root,"*.json")){
                        var key="CoverTemplates/"+Path.GetFileName(name);
                        if(Extra(key)==null)continue;
                        extras.Add(key);
                        var asset=(string?)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(name)).GetValue("Asset",StringComparison.OrdinalIgnoreCase);
                        if(!string.IsNullOrEmpty(asset))extras.Add("CoverTemplates/"+asset);
                    }
                long total=data.Values.Sum(x=>(long)x.Length);
                foreach(var key in extras.Distinct()){
                    var file=Extra(key);
                    if(file==null||!File.Exists(file))continue;
                    var info=new FileInfo(file);
                    if(!Maintenance.Plain(info)||(total+=info.Length)>128*1024*1024)throw new InvalidDataException("备份含链接或超过 128 MB");
                    data.Add(key,File.ReadAllBytes(file));
                }
            }
            var json=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(data));
            Replace(destination,ProtectedData.Protect(json,null,DataProtectionScope.CurrentUser));
        }

        private static void Replace(string file,byte[] data)
        {
            var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllBytes(temp,data);
            if(File.Exists(file))File.Replace(temp,file,null);
            else File.Move(temp,file);
        }

        static Dictionary<string,byte[]> Decode(byte[] content,string profile)
        {
            var json=ProtectedData.Unprotect(content,null,DataProtectionScope.CurrentUser);
            var data=JsonConvert.DeserializeObject<Dictionary<string,byte[]>>(Encoding.UTF8.GetString(json))!;
            if(!string.Equals(Path.GetFullPath(profile),Encoding.UTF8.GetString(data["profile"]),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("配置目录与备份不一致，未覆盖当前配置");
            return data;
        }
        internal static void Restore(string app,string profile,string snapshot)
        {
            var data=Decode(File.ReadAllBytes(snapshot),profile);
            foreach(var key in data.Keys){
                var extra=Extra(key);
                if(extra==null)continue;
                Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
                if(!Maintenance.Plain(new DirectoryInfo(Path.GetDirectoryName(extra)!)))throw new InvalidDataException("模板路径为链接");
                Replace(extra,data[key]);
            }
            foreach(string name in Preferences.Concat(ProfileFiles))
            {
                if(!data.TryGetValue(name,out var bytes))continue;
                var path=Path.Combine(Preferences.Contains(name)?app:profile,name);
                if(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes))continue;
                if(File.Exists(path))File.Copy(path,path+".before-recovery-"+Guid.NewGuid().ToString("N"));
                Replace(path,bytes);
            }
        }

        internal static void CheckFailure()
        {
            if(Environment.GetEnvironmentVariable("KIRAKIRA_ROLLBACK")!="1"){ApplyPending();return;}
            Environment.SetEnvironmentVariable("KIRAKIRA_ROLLBACK",null);
            try
            {
                if(!File.Exists(Snapshot))return;
                if(MessageBox.Show("安装失败，已回退程序文件。是否同时恢复更新前的设置和直播间列表？","更新回退",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                var profile=new WorkDirectoryLoader().Read().Path;
                if(string.IsNullOrEmpty(profile))throw new InvalidDataException("未找到原配置目录");
                Restore(AppContext.BaseDirectory,profile,Snapshot);
            }
            catch(Exception ex){MessageBox.Show("恢复失败，已保留备份。\n"+ex.Message,"更新回退");}
        }
    }
}
