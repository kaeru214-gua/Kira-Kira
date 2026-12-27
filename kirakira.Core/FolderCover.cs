using System;
using System.IO;

namespace kirakira.Core
{
    public static class FolderCover
    {
        private static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".webp", "" };
        private static readonly object Gate = new object();

        public const string Recording = "cover";
        public const string Room = "room cover";
        public const string Clip = "cut cover";

        public static string PublishClip(string temporary)
        {
            var folder = Path.GetDirectoryName(temporary);
            lock (Gate)
            {
                var first = Path.Combine(folder, Clip + ".jpg");
                var numbered = Path.Combine(folder, Clip + "1.jpg");
                if (File.Exists(first) && !File.Exists(numbered)) File.Move(first, numbered);
                var multiple = File.Exists(numbered) || File.Exists(first);
                if (!multiple)
                {
                    int count = 0;
                    foreach (var file in Directory.EnumerateFiles(folder, "*.mp4"))
                        if (++count > 1) { multiple = true; break; }
                }
                int index = multiple ? 1 : 0;
                while (true)
                {
                    var path = index == 0 ? first : Path.Combine(folder, Clip + index + ".jpg");
                    try { File.Move(temporary, path); return path; }
                    catch (IOException) when (File.Exists(path)) { index++; }
                }
            }
        }

        public static string Find(string folder, string name = Recording)
        {
            foreach (var stem in name == Recording ? new[] { Recording, "covr" } : new[] { name })
                foreach (var ext in Extensions)
                {
                    var path = Path.Combine(folder, stem + ext);
                    if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
                }
            return null;
        }

        // Publish a completed image without replacing a cover supplied during extraction.
        public static string Publish(string temporary, string extension, string name = Recording)
        {
            var folder = Path.GetDirectoryName(temporary);
            lock (Gate)
            {
                var existing = Find(folder, name);
                if (existing != null) return existing;
                if (new FileInfo(temporary).Length == 0) throw new InvalidDataException("封面文件为空");
                extension = extension.ToLowerInvariant();
                if (extension.Length == 0 || Array.IndexOf(Extensions, extension) < 0) extension = ".jpg";
                var path = Path.Combine(folder, name + extension);
                if (File.Exists(path)) File.Move(path, path + ".empty-" + Guid.NewGuid().ToString("N"));
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { return Find(folder, name); }
                return path;
            }
        }
    }
}
