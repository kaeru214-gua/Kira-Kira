using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Serilog;
using kirakira.Core.Config;

#nullable enable
namespace kirakira.WPF
{
    public class WorkDirectoryLoader
    {
        private static readonly ILogger logger = Log.ForContext<WorkDirectoryLoader>();
        private readonly string local, shared, current, legacy;

        public WorkDirectoryLoader() : this(
            Path.GetDirectoryName(Assembly.GetEntryAssembly()?.Location ?? "") ?? AppDomain.CurrentDomain.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) { }

        internal WorkDirectoryLoader(string app, string data)
        {
            local = Path.Combine(app, "path.json");
            shared = Path.Combine(data, "kirakira", "profile-path.json");
            current = Path.Combine(data, "kirakira", "Viewing");
            legacy = Path.Combine(data, "Gekota", "Viewing");
        }

        private static WorkDirectoryData? Load(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                var info = JsonConvert.DeserializeObject<WorkDirectoryData>(File.ReadAllText(file));
                if (info == null || string.IsNullOrWhiteSpace(info.Path) || !Path.IsPathRooted(info.Path)) return null;
                info.Path = Path.GetFullPath(info.Path);
                return info;
            }
            catch (Exception ex)
            {
                logger.Warning(ex, "无法读取工作目录记录 {File}", file);
                return null;
            }
        }

        private static string Backup(string path) => Path.ChangeExtension(path,"backup.json");
        private static bool HasConfig(string path) => File.Exists(Path.Combine(path,ConfigParser.CONFIG_FILE_NAME));

        // A path.json in the install folder can outlive the entire LocalAppData profile.
        private bool Managed(string path)
        {
            string normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(normalized, current, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, legacy, StringComparison.OrdinalIgnoreCase);
        }

        internal static void PrepareDataFolders()
        {
            string Folder(Environment.SpecialFolder kind)
            {
                var root = Environment.GetFolderPath(kind, Environment.SpecialFolderOption.Create);
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                    throw new DirectoryNotFoundException("Windows 无法定位 " + kind + "。");
                return root;
            }
            var roaming = Folder(Environment.SpecialFolder.ApplicationData);
            var data = Folder(Environment.SpecialFolder.LocalApplicationData);
            Directory.CreateDirectory(Path.Combine(roaming, kirakiraVersion.ProfileName));
            Directory.CreateDirectory(Path.Combine(data, kirakiraVersion.ProfileName));
        }

        public WorkDirectoryData Read()
        {
            // Respect an existing install's profile. Updating to a different install
            // folder must not silently switch to a newly created empty Viewing profile.
            var choices = new[] { Load(local), Load(shared), Load(Backup(local)), Load(Backup(shared)) };
            foreach(var choice in choices)
                if(choice!=null && (HasConfig(choice.Path) || File.Exists(Backup(Path.Combine(choice.Path,ConfigParser.CONFIG_FILE_NAME)))))return choice;
            foreach(var choice in choices)
                if(choice!=null && !Managed(choice.Path))return choice;
            // A missing built-in folder is recoverable. Look for surviving profiles
            // and backups first, otherwise return an empty hint to run first-use setup.
            foreach (var path in new[] {current, legacy})
                if (HasConfig(path) && RoomCount(path)>0) return new WorkDirectoryData {Path=path, SkipAsking=true};
            foreach (var path in new[] {current, legacy})
                if (HasConfig(path)) return new WorkDirectoryData {Path=path, SkipAsking=true};
            foreach(var path in new[]{current,legacy})
                if(File.Exists(Backup(Path.Combine(path,ConfigParser.CONFIG_FILE_NAME))))return new WorkDirectoryData{Path=path,SkipAsking=true};
            return new WorkDirectoryData();
        }

        internal static kirakira.Core.Config.V3.ConfigV3? LoadProfile(string folder, Func<int,bool> confirmRecovery)
        {
            var main = Path.Combine(folder,ConfigParser.CONFIG_FILE_NAME);
            var backup=Backup(main);
            var existing = File.Exists(main)?ConfigParser.LoadFromDirectory(folder):null;
            if(existing!=null)return existing;
            if(!File.Exists(backup))return File.Exists(main)?null:ConfigParser.LoadFromDirectory(folder);
            var prior=ConfigParser.LoadFromFile(backup);
            if(prior?.Rooms==null || !confirmRecovery(prior.Rooms.Count))return null;
            // Preserve the working backup before the recorder's first automatic save.
            if(File.Exists(main))File.Copy(backup,Path.Combine(folder,"config.recovery-"+Guid.NewGuid().ToString("N")+".json"));
            return prior;
        }

        internal static int RoomCount(string path) =>
            HasConfig(path) ? ConfigParser.LoadFromDirectory(path)?.Rooms?.Count ?? -1 : -1;

        internal string? PreviousProfile(string selected)
        {
            if (!string.Equals(selected,current,StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(selected,legacy,StringComparison.OrdinalIgnoreCase)) return null;
            foreach(var path in new[]{Load(shared)?.Path,Load(Backup(local))?.Path,Load(Backup(shared))?.Path,current,legacy})
                if(path!=null && !string.Equals(path,selected,StringComparison.OrdinalIgnoreCase) && RoomCount(path)>0)
                    return path;
            return null;
        }

        public void Write(WorkDirectoryData data)
        {
            foreach (var target in new[]{shared,local})
            {
                try
                {
                    var previous=Load(target);
                    if (previous?.Path==data.Path && previous.SkipAsking==data.SkipAsking && previous.DeclinedProfile==data.DeclinedProfile) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    ConfigParser.WriteAllTextWithBackup(target, JsonConvert.SerializeObject(data));
                }
                catch (Exception ex) { logger.Warning(ex, "无法写入工作目录记录 {File}",target); }
            }
        }

        public class WorkDirectoryData
        {
            public string Path { get; set; } = string.Empty;
            public bool SkipAsking { get; set; }
            public string? DeclinedProfile { get; set; }
        }
    }
}
