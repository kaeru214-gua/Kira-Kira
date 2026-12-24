using System.IO;

namespace kirakira.Flv
{
    public interface IMemoryStreamProvider
    {
        MemoryStream CreateMemoryStream(string tag);
    }
}
