using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using kirakira.Core.Config.V3;
using kirakira.Core.Event;

namespace kirakira.Core
{
    public interface IRecorder : INotifyPropertyChanged, IDisposable
    {
        ConfigV3 Config { get; }
        ReadOnlyObservableCollection<IRoom> Rooms { get; }

        event EventHandler<AggregatedRoomEventArgs<RecordSessionStartedEventArgs>>? RecordSessionStarted;
        event EventHandler<AggregatedRoomEventArgs<RecordSessionEndedEventArgs>>? RecordSessionEnded;
        event EventHandler<AggregatedRoomEventArgs<RecordFileOpeningEventArgs>>? RecordFileOpening;
        event EventHandler<AggregatedRoomEventArgs<RecordFileClosedEventArgs>>? RecordFileClosed;
        event EventHandler<AggregatedRoomEventArgs<IOStatsEventArgs>>? IOStats;
        event EventHandler<AggregatedRoomEventArgs<RecordingStatsEventArgs>>? RecordingStats;
        event EventHandler<IRoom> StreamStarted;

        /// <summary>Caller owns the returned room. Never added to the recording list.</summary>
        IRoom CreateViewingRoom(int roomId);
        IRoom AddRoom(int roomid);
        IRoom AddRoom(int roomid, bool enabled);
        void RemoveRoom(IRoom room);

        void SaveConfig();
    }
}
