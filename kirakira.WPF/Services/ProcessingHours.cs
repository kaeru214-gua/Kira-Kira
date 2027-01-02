#nullable enable
using System;
using System.IO;
using Newtonsoft.Json;

namespace kirakira.WPF.Services
{
    internal sealed class ProcessingHours
    {
        public int Start=23,End=7;
        public bool Enabled;
        static string FileName=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),kirakiraVersion.ProfileName,"processing-hours.json");
        static ProcessingHours Read(){
            try{if(File.Exists(FileName))return JsonConvert.DeserializeObject<ProcessingHours>(File.ReadAllText(FileName))??new ProcessingHours();}
            catch(Exception e){Serilog.Log.Warning(e,"处理时段读取失败");}
            return new ProcessingHours();
        }
        static volatile ProcessingHours current=Read();
        internal static ProcessingHours Current=>current;
        internal static bool Allows(int from,int until,int hour)=>from==until||(from<until?hour>=from&&hour<until:hour>=from||hour<until);
        internal static bool Waiting{
            get{var c=current;return c.Enabled&&!Allows(c.Start,c.End,DateTime.Now.Hour);}
        }
        internal static void Save(int start,int end,bool enabled){
            if(start<0||start>23||end<0||end>23||enabled&&start==end)throw new ArgumentException("请选择不同的起止小时。");
            var value=new ProcessingHours{Start=start,End=end,Enabled=enabled};
            Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
            var tmp=FileName+"."+Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp,JsonConvert.SerializeObject(value));
            if(File.Exists(FileName))File.Replace(tmp,FileName,null);else File.Move(tmp,FileName);
            current=value;
        }
        internal static void Wake(){
            if(Waiting||CompressSession.Instance.WaitingForUpdate)return;
            BiliUploadQueue.Instance.Wake();
            CompressSession.Instance.ResumeScheduled();
        }
    }
}
