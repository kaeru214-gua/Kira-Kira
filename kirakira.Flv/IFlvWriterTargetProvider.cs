using System.IO;

namespace kirakira.Flv
{
    public interface IFlvWriterTargetProvider
    {
        (Stream stream, object? state) CreateOutputStream();

        Stream CreateAccompanyingTextLogStream();
    }
}
