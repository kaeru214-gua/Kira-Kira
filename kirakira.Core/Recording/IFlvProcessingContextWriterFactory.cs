using kirakira.Flv;

namespace kirakira.Core.Recording
{
    internal interface IFlvProcessingContextWriterFactory
    {
        IFlvProcessingContextWriter CreateWriter(IFlvWriterTargetProvider targetProvider);
    }
}
