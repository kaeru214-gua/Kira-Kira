using kirakira.Core.SimpleWebhook;

namespace kirakira.Core.Event
{
    /// <summary>
    /// <see cref="EventType.StreamEnded"/>
    /// </summary>
    public sealed class StreamEndedEventArgs : RecordEventArgsBase
    {
        internal StreamEndedEventArgs(IRoom room) : base(room)
        {
        }
    }
}
