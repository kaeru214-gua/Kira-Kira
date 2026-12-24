using kirakira.Core.Config;

namespace kirakira.Core.Recording
{
    internal interface IRecordTaskFactory
    {
        IRecordTask CreateRecordTask(IRoom room, RecordMode? recordModeOverride = null);
    }
}
