using kirakira.Flv;
using kirakira.Flv.Grouping;

namespace kirakira.Core.Recording
{
    internal class TagGroupReaderFactory : ITagGroupReaderFactory
    {
        public ITagGroupReader CreateTagGroupReader(IFlvTagReader flvTagReader) =>
            new TagGroupReader(flvTagReader);
    }
}
