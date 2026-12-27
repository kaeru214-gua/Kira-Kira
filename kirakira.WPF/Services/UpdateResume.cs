using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Serilog;

namespace kirakira.WPF.Services
{
    // This hand-off belongs to a single successful in-app restart. Never
    // replay an export or a submission from a prior launch.
    internal sealed class UpdateResume
    {
        public string Version, Page;
        public string[] Sources;
        public bool Detect, HD, Active, Open;
        public int Speed, Selected;
        public double Position;
        public bool Original;
        public List<Entry> Pending = new List<Entry>();
        internal sealed class Entry
        {
            public string File, Subtitle;
        }

        internal static void Save(string dir,string version)
        {
            var state=new UpdateResume {Version=version};
            Pages.RootPage.Current?.SaveWorkspace(state);
            CompressSession.Instance.SaveForUpdate(state);
            File.WriteAllText(Path.Combine(dir,"resume.json"),JsonConvert.SerializeObject(state));
        }

        internal static UpdateResume Take(string version)
        {
            const string key="KIRAKIRA_RETURN";
            var path=Environment.GetEnvironmentVariable(key);
            if(string.IsNullOrEmpty(path))return null;
            Environment.SetEnvironmentVariable(key,null);
            try{
                var dir=new FileInfo(path).Directory;
                if(dir==null || !Guid.TryParseExact(dir.Name,"N",out _) ||
                    !string.Equals(dir.Parent?.FullName,Path.Combine(Path.GetTempPath(),"kirakiraUpdate"),StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(path,Path.Combine(dir.FullName,"resume.json"),StringComparison.OrdinalIgnoreCase))return null;
                var state=JsonConvert.DeserializeObject<UpdateResume>(File.ReadAllText(path));
                File.Delete(path);
                return state!=null && state.Version==version ? state : null;
            }catch(Exception ex){Log.Warning(ex,"[更新] 无法恢复上次工作区");return null;}
        }
    }
}
