using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Serilog;

#nullable enable
namespace kirakira.WPF.Services
{
    // A closed MP4 segment has a readable index. Never append to a truncated container.
    internal sealed class CompressionCheckpoint
    {
        internal const int Seconds = 30;
        private string folder = "";
        private string Part(int n) => Path.Combine(folder, n.ToString("D6", CultureInfo.InvariantCulture) + ".part");
        internal string Pattern => Path.Combine(folder.Replace("%", "%%"), "%06d.part");
        internal string ListPath => Path.Combine(folder, "join.ffconcat");
        private string Complete => Path.Combine(folder, "encoded");
        internal int Count { get; private set; }
        internal bool Finished { get; private set; }
        internal long Bytes { get; private set; }

        internal static string Fingerprint(string data)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(data))).Replace("-", "").Substring(0,32);
        }

        internal static string Identity(string path)
        {
            var f = new FileInfo(path);
            return f.FullName.ToUpperInvariant() + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks;
        }

        internal void Open(string input, string output, string? subtitle, string args, MediaInfo source, CancellationToken ct)
        {
            var key = Fingerprint("mp4-v1|" + Seconds + "|" + Identity(input) + "|" + args + "|" +
                (string.IsNullOrEmpty(subtitle) ? "" : Identity(subtitle!)));
            folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, ".kirakira-" + key);
            var dir = Directory.CreateDirectory(folder);
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("断点目录不能是链接");
            int last = 0;
            if (File.Exists(Complete)) int.TryParse(File.ReadAllText(Complete), out last);
            while (File.Exists(Part(Count)))
            {
                ct.ThrowIfCancellationRequested();
                var part = MediaProbe.Probe(Part(Count));
                var remaining = source.DurationSec - Count * Seconds;
                bool tail = Count + 1 == last && remaining <= Seconds + .2;
                if (part == null || string.IsNullOrEmpty(part.VideoCodec) || part.DurationSec <= 0 ||
                    (!string.IsNullOrEmpty(source.AudioCodec) && string.IsNullOrEmpty(part.AudioCodec)) ||
                    remaining <= 0 || Math.Abs(part.DurationSec - (tail ? remaining : Seconds)) > .2) break;
                Bytes += part.SizeBytes;
                Count++;
                if (tail) { Finished = true; break; }
            }
            if (!Finished)
            {
                // A crash between segment closure and writing the completion marker.
                if (Count > 0 && Count * Seconds >= source.DurationSec - .01)
                {
                    Count--;
                    Bytes -= new FileInfo(Part(Count)).Length;
                }
                File.Delete(Complete);
                foreach (var file in Directory.EnumerateFiles(folder, "*.part"))
                    if (int.TryParse(Path.GetFileNameWithoutExtension(file),out var index) && index >= Count && file == Part(index))
                        File.Delete(file);
            }
        }

        internal void PrepareJoin()
        {
            if (!Finished)
            {
                while (File.Exists(Part(Count)) && new FileInfo(Part(Count)).Length > 0) Count++;
                if (Count == 0) throw new InvalidDataException("压制没有生成分段");
                File.WriteAllText(Complete, Count.ToString(CultureInfo.InvariantCulture));
            }
            using var list = new StreamWriter(ListPath, false, new UTF8Encoding(false));
            for (int i=0; i<Count; i++)
            {
                list.WriteLine("file " + Path.GetFileName(Part(i)));
                // AAC priming must not accumulate across the recording.
                if (i+1<Count) list.WriteLine("duration " + Seconds);
            }
        }

        internal void Committed()
        {
            if (folder.Length == 0) return;
            try
            {
                for (int i=0;i<Count;i++) File.Delete(Part(i));
                File.Delete(ListPath);
                File.Delete(Complete);
                Directory.Delete(folder);
            }
            catch (IOException ex) { Log.Warning(ex,"[压制] 断点清理失败"); }
            catch (UnauthorizedAccessException ex) { Log.Warning(ex,"[压制] 断点清理失败"); }
        }
    }
}