using System.IO.Pipelines;
using kirakira.Flv;

namespace kirakira.Core.Recording
{
    internal interface IFlvTagReaderFactory
    {
        IFlvTagReader CreateFlvTagReader(PipeReader pipeReader);
    }
}
