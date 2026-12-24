using System;
using System.Threading;
using System.Threading.Tasks;
using kirakira.Flv.Pipeline.Actions;

namespace kirakira.Flv
{
    public interface ITagGroupReader : IDisposable
    {
        Task<PipelineAction?> ReadGroupAsync(CancellationToken token);
    }
}
