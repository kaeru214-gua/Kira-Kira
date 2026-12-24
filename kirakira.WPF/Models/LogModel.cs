using System.Collections.ObjectModel;

namespace kirakira.WPF.Models
{
    internal class LogModel : ReadOnlyObservableCollection<WpfLogEventSink.LogModel>
    {
        public LogModel() : base(WpfLogEventSink.Logs)
        {
        }
    }
}
