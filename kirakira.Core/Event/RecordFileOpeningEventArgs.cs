using System;
using kirakira.Core.SimpleWebhook;
using Newtonsoft.Json;

namespace kirakira.Core.Event
{
    /// <summary>
    /// <see cref="EventType.FileOpening"/>
    /// </summary>
    public sealed class RecordFileOpeningEventArgs : RecordEventArgsBase, IRecordSessionEventArgs
    {
        internal RecordFileOpeningEventArgs(IRoom room) : base(room) { }

        public Guid SessionId { get; set; }

        [JsonIgnore]
        public string FullPath { get; set; } = string.Empty;

        public string RelativePath { get; set; } = string.Empty;

        public DateTimeOffset FileOpenTime { get; set; }

        /// <summary>
        /// 录制画质 qn 值
        /// </summary>
        public int Qn { get; set; }

        /// <summary>
        /// 录制画质描述
        /// </summary>
        public string QnDescription { get; set; } = string.Empty;
    }
}
