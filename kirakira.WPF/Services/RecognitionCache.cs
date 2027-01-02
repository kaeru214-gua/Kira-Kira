#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace kirakira.WPF.Services
{
    // Save only completed text, never the extracted WAV. Separate by model, engine and recognition options.
    internal static class RecognitionCache
    {
        static readonly string Folder=Path.Combine(ModelDepot.Home,"Recognition-v1");
        static readonly object Sync=new object();
        static readonly Dictionary<string,string> Memory=new Dictionary<string,string>();
        static DateTime nextTrim;
        internal static string Version(string file)
        {
            var info=new FileInfo(file);
            return info.FullName+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks;
        }
        internal static string Key(string data)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(data))).Replace("-","");
        }
        // Input is exclusively the mono PCM16 WAV produced by the local FFmpeg command.
        internal static bool Silent(Stream audio)
        {
            using var reader=new BinaryReader(audio,Encoding.ASCII,true);
            if(audio.Length<44||reader.ReadUInt32()!=0x46464952)return false;
            audio.Position=12;
            while(audio.Position<=audio.Length-8){
                uint type=reader.ReadUInt32(),size=reader.ReadUInt32();
                if(size>audio.Length-audio.Position)return false;
                if(type!=0x61746164){audio.Position+=size+(size%2);continue;}
                if(size==0||size%2!=0)return false;
                var buffer=new byte[32768];
                while(size>0){
                    int count=audio.Read(buffer,0,(int)Math.Min(buffer.Length,size));
                    if(count<=0||count%2!=0)return false;
                    for(int i=0;i<count;i+=2)
                        if(Math.Abs((int)BitConverter.ToInt16(buffer,i))>2)return false;
                    size-=(uint)count;
                }
                return true;
            }
            return false;
        }
        static void Remember(string key,string value)
        {
            if(Memory.Count>=128)Memory.Remove(Memory.Keys.First());
            Memory[key]=value;
        }
        internal static bool TryRead(string key,out string value)
        {
            lock(Sync){
                if(Memory.TryGetValue(key,out value))return true;
                try{
                    Trim();
                    var info=new FileInfo(Path.Combine(Folder,key+".cache"));
                    if(!info.Exists||info.Length>1048576||info.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-7))return false;
                    var bytes=ProtectedData.Unprotect(File.ReadAllBytes(info.FullName),Encoding.ASCII.GetBytes(key),DataProtectionScope.CurrentUser);
                    value=Encoding.UTF8.GetString(bytes);
                    Remember(key,value);
                    return true;
                }catch(Exception ex)when(Optional(ex)){return false;}
            }
        }
        internal static void Remove(string key){
            if(key.Length<16||key.Any(ch=>!Uri.IsHexDigit(ch)))throw new ArgumentException(nameof(key));
            lock(Sync){
                var file=Path.Combine(Folder,key+".cache");
                if(File.Exists(file))File.Delete(file);
                Memory.Remove(key);
            }
        }
        internal static void Save(string key,string value)
        {
            if(string.IsNullOrWhiteSpace(value)||value.Length>240000)return;
            lock(Sync){
                Remember(key,value);
                string path=Path.Combine(Folder,key+".cache");
                string temp=path+"."+Guid.NewGuid().ToString("N")+".part";
                try{
                    Directory.CreateDirectory(Folder);
                    Trim();
                    var bytes=ProtectedData.Protect(Encoding.UTF8.GetBytes(value),Encoding.ASCII.GetBytes(key),DataProtectionScope.CurrentUser);
                    File.WriteAllBytes(temp,bytes);
                    if(File.Exists(path))File.Replace(temp,path,null);
                    else File.Move(temp,path);
                }catch(Exception ex)when(Optional(ex)){}
                finally{try{File.Delete(temp);}catch(Exception ex)when(Optional(ex)){}}
            }
        }
        static bool Optional(Exception ex)=>ex is IOException||ex is UnauthorizedAccessException||ex is CryptographicException||ex is System.Security.SecurityException;
        internal static int ExpireScratch(string folder,DateTime cutoff){
            int count=0;
            try{
                foreach(var file in new DirectoryInfo(folder).EnumerateFiles("kirakira-*",SearchOption.TopDirectoryOnly)){
                    if(!System.Text.RegularExpressions.Regex.IsMatch(file.Name,@"\Akirakira-(?:proxy-[a-f0-9]{32}\.mp4|[a-f0-9]{32}\.wav)\z"))continue;
                    try{
                        if((file.Attributes&FileAttributes.ReparsePoint)!=0||file.LastWriteTimeUtc>=cutoff)continue;
                        using(var handle=new FileStream(file.FullName,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
                            if(File.GetLastWriteTimeUtc(file.FullName)>=cutoff)continue;
                        }
                        file.Delete();count++;
                    }catch(Exception ex)when(Optional(ex)){}
                }
            }catch(Exception ex)when(Optional(ex)){}
            return count;
        }
        static void Trim(bool all=false)
        {
            var now=DateTime.UtcNow;
            if(!all&&now<nextTrim)return;
            if(!Directory.Exists(Folder))return;
            long size=0;
            foreach(var entry in new DirectoryInfo(Folder).GetFiles().OrderByDescending(f=>f.LastWriteTimeUtc)){
                if((entry.Attributes&FileAttributes.ReparsePoint)!=0||!System.Text.RegularExpressions.Regex.IsMatch(entry.Name,@"\A[a-fA-F0-9]{32,64}\.cache(?:\.[a-f0-9]{32}\.part)?\z"))continue;
                if(entry.Extension==".cache"&&(all||entry.LastWriteTimeUtc<now.AddDays(-7)||(size+=entry.Length)>64*1024*1024)
                    ||entry.Name.Contains(".cache.")&&entry.Extension==".part"&&entry.LastWriteTimeUtc<now.AddHours(-1))entry.Delete();
            }
            nextTrim=now.AddMinutes(10);
        }
        internal static void Expire(){lock(Sync)Trim();}
        internal static void Clear(){lock(Sync){Memory.Clear();Trim(true);}}
    }
}
