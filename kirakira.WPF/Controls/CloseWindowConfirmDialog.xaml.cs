using System.Windows;
using System.Threading.Tasks;
using System.Windows.Input;

namespace kirakira.WPF.Controls
{
    /// <summary>
    /// Interaction logic for CloseWindowConfirmDialog.xaml
    /// </summary>
    public partial class CloseWindowConfirmDialog
    {
        public CloseWindowConfirmDialog()
        {
            this.InitializeComponent();
        }

        private readonly TaskCompletionSource<bool> finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Completion => finished.Task;
        private void DialogKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            finished.TrySetResult(false);
        }

        public bool Confirmed { get; private set; }

        private void ExitButton_Click(object sender, RoutedEventArgs e)
        {
            this.Confirmed = true;
            finished.TrySetResult(true);
        }

        public bool ToTray { get; private set; }
        private void TrayButton_Click(object sender, RoutedEventArgs e)
        {
            this.ToTray = true;
            finished.TrySetResult(true);
        }
    }
}
