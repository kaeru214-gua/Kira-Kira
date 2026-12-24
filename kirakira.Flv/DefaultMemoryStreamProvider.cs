using System.IO;

namespace kirakira.Flv
{
    public class DefaultMemoryStreamProvider : IMemoryStreamProvider
    {
        public MemoryStream CreateMemoryStream(string tag) => new MemoryStream();
    }
}
