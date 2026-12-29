// Built separately and embedded so the updater never loads a DLL from the installation directory.
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;

internal static class UpdateHost
{
    const string Exe = "kirakira.WPF.exe";
    static readonly string Temp = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Log = Path.Combine(Temp, "install.log");

    internal static bool WaitForParent(int pid, long started, int timeout)
    {
        Process parent;
        try { parent = Process.GetProcessById(pid); }
        catch (ArgumentException) { return true; }
        using (parent)
        {
            try
            {
                // A different start time means Windows has already reused the PID.
                return parent.StartTime.ToUniversalTime().Ticks != started || parent.WaitForExit(timeout);
            }
            catch (InvalidOperationException) { return parent.HasExited; }
        }
    }

    internal static bool Available(string folder)
    {
        try
        {
            string client = Path.Combine(folder, Exe);
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)))
            using (p)
            {
                try
                {
                    if (string.Equals(p.MainModule.FileName, client, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                catch (InvalidOperationException) { /* already exited */ }
                catch (System.ComponentModel.Win32Exception) { /* file check below */ }
            }
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (!file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                    !file.Equals(client, StringComparison.OrdinalIgnoreCase)) continue;
                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool Retry(string text)
    {
        return MessageBox.Show(text, "KiraKira 更新", MessageBoxButtons.RetryCancel,
            MessageBoxIcon.Information) == DialogResult.Retry;
    }

    static void Restart(string app, bool rollback)
    {
        var start = new ProcessStartInfo(Path.Combine(app, Exe))
            { UseShellExecute = false, WorkingDirectory = app };
        if (rollback) start.EnvironmentVariables["KIRAKIRA_ROLLBACK"] = "1";
        else start.EnvironmentVariables["KIRAKIRA_RETURN"] = Path.Combine(Temp, "resume.json");
        Process.Start(start).Dispose();
    }

    static void RemoveIfPossible(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length != 4) return 2;
            string app = Path.GetFullPath(args[0]);
            int pid = int.Parse(args[1]);
            long started = long.Parse(args[2]);
            string installer = Path.Combine(Temp, "kirakira-Setup.exe");
            string previous = Path.Combine(Temp, "previous");
            if (!File.Exists(Path.Combine(previous, Exe))) throw new IOException("缺少更新前的备份。");
            while (true)
            {
                bool exited = WaitForParent(pid, started, 30000);
                if (exited)
                {
                    for (int i = 0; i < 12 && !Available(app); ++i) Thread.Sleep(250);
                    if (Available(app)) break;
                }
                if (!Retry("KiraKira 尚未完全退出，或程序文件仍被占用。请退出同目录下运行的 KiraKira（含托盘），再点“重试”。取消将保留原版本。"))
                    return 3;
            }

            int result;
            // Keep a read handle through launch so the verified file cannot be replaced before setup opens it.
            using (var file = File.Open(installer, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
            {
                string actual = "sha256:" + BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
                if (!actual.Equals(args[3], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包校验失败，请重新下载。");
                if (!Available(app)) throw new IOException("程序文件又被占用，请退出 KiraKira 后重新更新。");
                var setup = new ProcessStartInfo(installer,
                    "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCANCEL /DIR=\"" + app + "\" /LOG=\"" + Log + "\"")
                    { UseShellExecute = false, WorkingDirectory = Temp };
                using (var p = Process.Start(setup))
                {
                    p.WaitForExit();
                    result = p.ExitCode;
                }
            }
            if (result != 0 || !File.Exists(Path.Combine(app, Exe)))
            {
                if (!Available(app)) throw new IOException("安装未完成，程序文件仍被占用。请退出 KiraKira 后重试。");
                foreach (var file in Directory.EnumerateFiles(previous))
                {
                    string name = Path.GetFileName(file);
                    if (name == Exe || name == Exe + ".config" || name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                        File.Copy(file, Path.Combine(app, name), true);
                }
                RemoveIfPossible(Path.Combine(Temp, "resume.json"));
                Restart(app, true);
                return 1;
            }
            Restart(app, false);
            RemoveIfPossible(installer);
            foreach (var file in Directory.EnumerateFiles(previous)) RemoveIfPossible(file);
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show("更新未能完成。\n" + e.Message + (File.Exists(Log) ? "\n\n安装日志位置：\n" + Log : ""),
                "KiraKira 更新", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }
}
