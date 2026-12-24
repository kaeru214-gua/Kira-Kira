using System;
using System.Threading.Tasks;
using kirakira.Flv.Amf;

namespace kirakira.Flv
{
    public interface IFlvTagWriter : IDisposable
    {
        long FileSize { get; }
        object? State { get; }

        Task CreateNewFile();
        bool CloseCurrentFile();
        Task WriteTag(Tag tag);
        Task OverwriteMetadata(ScriptTagBody metadata);

        Task WriteAccompanyingTextLog(double lastTagDuration, string message);
    }
}
