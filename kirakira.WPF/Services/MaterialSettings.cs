using System;
using System.IO;
using Newtonsoft.Json;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    /// <summary>投稿成功后在原目录保留转封装 MP4 与 ASS。</summary>
    public static class MaterialSettings
    {
        private static readonly ILogger Logger = Log.ForContext(typeof(MaterialSettings));
        private static readonly object Gate = new object();

        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            kirakiraVersion.ProfileName, "material_settings.json");

        public static bool Enabled { get; private set; }

        static MaterialSettings()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var data = JsonConvert.DeserializeObject<Data>(File.ReadAllText(FilePath));
                if (data == null) return;
                Enabled = data.Enabled;
            }
            catch (Exception ex) { Logger.Warning(ex, "[素材] 读取设置失败"); }
        }

        public static void SetEnabled(bool enabled)
        {
            Enabled = enabled;
            Save();
        }

        private static void Save()
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, JsonConvert.SerializeObject(new Data
                    {
                        Enabled = Enabled,
                    }, Formatting.Indented));
                }
            }
            catch (Exception ex) { Logger.Warning(ex, "[素材] 保存设置失败"); }
        }

        private sealed class Data
        {
            public bool Enabled { get; set; }
        }
    }
}
