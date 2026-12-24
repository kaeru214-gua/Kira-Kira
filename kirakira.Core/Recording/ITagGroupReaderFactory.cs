using kirakira.Flv;

namespace kirakira.Core.Recording
{
    internal interface ITagGroupReaderFactory
    {
        ITagGroupReader CreateTagGroupReader(IFlvTagReader flvTagReader);
    }
}
