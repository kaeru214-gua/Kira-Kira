using System.Windows;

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

        public bool Confirmed { get; private set; }

        private void ExitButton_Click(object sender, RoutedEventArgs e)
        {
            this.Confirmed = true;
            this.Hide();
        }

        public bool ToTray { get; private set; }
        private void TrayButton_Click(object sender, RoutedEventArgs e)
        {
            this.ToTray = true;
            this.Hide();
        }
    }
}
