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
            recorder.SaveConfig();
            RoomLists.Backup(recorder);
            var profile=Path.GetDirectoryName(recorder.Config.ConfigPathOverride??"");
            if(string.IsNullOrEmpty(profile))profile=new WorkDirectoryLoader().Read().Path;
            if(string.IsNullOrEmpty(profile))throw new InvalidDataException("无法定位配置目录，已暂停安装");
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

        internal static void Capture(string app,string profile,string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var data=new Dictionary<string,byte[]>();
            data.Add("profile",Encoding.UTF8.GetBytes(Path.GetFullPath(profile)));
            foreach(var name in Preferences.Concat(ProfileFiles))
            {
                var file=Path.Combine(Preferences.Contains(name)?app:profile,name);
                if(File.Exists(file))data.Add(name,File.ReadAllBytes(file));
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

        internal static void Restore(string app,string profile,string snapshot)
        {
            var json=ProtectedData.Unprotect(File.ReadAllBytes(snapshot),null,DataProtectionScope.CurrentUser);
            var data=JsonConvert.DeserializeObject<Dictionary<string,byte[]>>(Encoding.UTF8.GetString(json))!;
            if(!string.Equals(Path.GetFullPath(profile),Encoding.UTF8.GetString(data["profile"]),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("配置目录与备份不一致，未覆盖当前配置");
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
            if(Environment.GetEnvironmentVariable("KIRAKIRA_ROLLBACK")!="1")return;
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
