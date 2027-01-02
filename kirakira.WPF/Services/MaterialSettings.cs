#nullable enable
using System;
using System.IO;
using System.Windows;
using Newtonsoft.Json;
using Serilog;

namespace kirakira.WPF.Services
{
    public static class MaterialSettings
    {
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData), kirakiraVersion.ProfileName, "material_settings.json");
        sealed class Data
        {
            public bool ByMonth {get;set;}
            public bool Enabled { get; set; }
            public string? ArchiveRoot { get; set; }
        }
        static volatile Data current = new Data();
        internal static bool ByMonth=>current.ByMonth;
        public static bool Enabled => current.Enabled;
        public static string? ArchiveRoot => current.ArchiveRoot;
        static MaterialSettings()
        {
            try
            {
                current=ProfileFile.Read<Data>(FilePath)??new Data();
            }
            catch (Exception ex)
            {
                current = new Data { Enabled = true };
                Log.Warning(ex,"素材路径不可用，保留录制目录");
            }
        }

        internal static bool Separate(string? folder, string? work)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
            if (string.IsNullOrWhiteSpace(work)) return true;
            var a = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            var b = Path.GetFullPath(work).TrimEnd('\\') + "\\";
            return !a.StartsWith(b, StringComparison.OrdinalIgnoreCase) &&
                   !b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Choose(string? work)
        {
            using var picker = new System.Windows.Forms.FolderBrowserDialog {
                Description = "选择独立的素材目录，按主播和场次保存原画 MP4 与 ASS 弹幕。取消将保留原文件。",
                ShowNewFolderButton = true, SelectedPath = ArchiveRoot ?? ""
            };
            if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return false;
            if (!Separate(picker.SelectedPath, work))
            {
                MessageBox.Show("请选择与录制目录分开的素材目录，两个目录不能互相包含。", "保留素材");
                return false;
            }
            return Save(true, picker.SelectedPath);
        }

        internal static bool Save(bool enabled, string? root,bool? byMonth=null)
        {
            try
            {
                var next = new Data { Enabled = enabled, ArchiveRoot = root, ByMonth=byMonth??current.ByMonth };
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                kirakira.Core.Config.ConfigParser.WriteAllTextWithBackup(FilePath, JsonConvert.SerializeObject(next, Formatting.Indented));
                current = next;
                return true;
            }
            catch(Exception ex) { MessageBox.Show("保存素材设置失败。\n"+ex.Message,"保留素材"); return false; }
        }
    }
}
