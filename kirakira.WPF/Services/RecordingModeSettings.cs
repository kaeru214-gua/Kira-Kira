using System;
using System.IO;
using kirakira.Core;
using kirakira.Core.Config;
using kirakira.Core.Config.V3;
using Newtonsoft.Json;

#nullable enable
namespace kirakira.WPF.Services
{
    public static class RecordingModeSettings
    {
        public static readonly string ViewingDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), kirakiraVersion.ProfileName, "Viewing");
        private static string settingsFile = "";
        public static bool HasSavedMode => File.Exists(settingsFile);
        public static string? RecordingDirectory { get; private set; }
        public static bool PlaybackModeEnabled { get; private set; } = true;
        public static bool AutoRecordEnabled => !PlaybackModeEnabled && Environment.GetEnvironmentVariable("KIRAKIRA_NO_BACKGROUND_TASKS")!="1";

        // Keep the room list and credentials in their original profile even if recordings move.
        public static void Initialize(ConfigV3 config, string profile)
        {
            config.ConfigPathOverride = Path.Combine(profile, ConfigParser.CONFIG_FILE_NAME);
            config.Global.WorkDirectory = profile;
            settingsFile = Path.Combine(profile, File.Exists(Path.Combine(profile,"gekota-mode.json")) ? "gekota-mode.json" : "kirakira-mode.json");
            PlaybackModeEnabled = true;
            RecordingDirectory = null;
            try
            {
                if (File.Exists(settingsFile))
                {
                    var saved = JsonConvert.DeserializeObject<Mode>(File.ReadAllText(settingsFile));
                    if (saved != null && Directory.Exists(saved.Directory))
                    {
                        RecordingDirectory = saved.Directory;
                        config.Global.WorkDirectory = saved.Directory;
                        PlaybackModeEnabled = !saved.Recording;
                    }
                }
            }
            catch (Exception ex) { Serilog.Log.Warning(ex, "无法读取模式设置，使用观看模式"); }
            foreach (var room in config.Rooms) room.AutoRecord = AutoRecordEnabled;
        }

        public static void SetMode(IRecorder recorder, bool recording, string? folder)
        {
            if (recording)
            {
                if (MaterialSettings.ArchiveRoot != null && Directory.Exists(MaterialSettings.ArchiveRoot) &&
                    !MaterialSettings.Separate(MaterialSettings.ArchiveRoot, folder))
                    throw new InvalidOperationException("录制目录与素材目录不能相同或互相包含。");
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    throw new DirectoryNotFoundException("请选择有效的录制工作目录。");
                using var probe = new FileStream(Path.Combine(folder, ".kirakira-" + Guid.NewGuid().ToString("N")),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            var saved = new Mode { Recording = recording, Directory = folder };
            var profile = Path.GetDirectoryName(settingsFile);
            if (string.Equals(profile, ViewingDirectory, StringComparison.OrdinalIgnoreCase))
                Directory.CreateDirectory(ViewingDirectory);
            ConfigParser.WriteAllTextWithBackup(settingsFile, JsonConvert.SerializeObject(saved));
            if (recording) recorder.Config.Global.WorkDirectory = folder;
            RecordingDirectory = folder;
            PlaybackModeEnabled = !recording;
            ApplyTo(recorder);
        }

        public static bool CanEnableRecording()
        {
            if (AutoRecordEnabled) return true;
            System.Windows.MessageBox.Show("请先在设置中选择录制模式并确认工作目录。", "观看模式");
            return false;
        }

        public static void ApplyTo(IRecorder? recorder)
        {
            if (recorder == null) return;
            ModelDepot.OnMode(AutoRecordEnabled);
            foreach (var room in recorder.Rooms) room.RoomConfig.AutoRecord = AutoRecordEnabled;
            recorder.SaveConfig();
        }

        private sealed class Mode
        {
            public bool Recording { get; set; }
            public string? Directory { get; set; }
        }
    }
}
