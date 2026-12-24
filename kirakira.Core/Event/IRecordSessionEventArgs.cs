using System;

namespace kirakira.Core.Event
{
    public interface IRecordSessionEventArgs
    {
        Guid SessionId { get; }
    }
}
