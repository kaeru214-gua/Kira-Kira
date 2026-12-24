using System;
using System.Windows;
using System.Windows.Controls;

namespace kirakira.WPF.Controls
{
    /// <summary>
    /// Interaction logic for TaskbarIconControl.xaml
    /// </summary>
    public partial class TaskbarIconControl : UserControl
    {
        public TaskbarIconControl()
        {
            this.InitializeComponent();
            Loaded += (_, __) =>
            {
                AnniversaryTheme.IconChanged += UpdateIcon;
                UpdateIcon(this, EventArgs.Empty);
            };
            Unloaded += (_, __) => AnniversaryTheme.IconChanged -= UpdateIcon;



            // AddHandler(NewMainWindow.ShowBalloonTipEvent, (RoutedEventHandler)UserControl_ShowBalloonTip);
            if (Application.Current.MainWindow is NewMainWindow nmw)
            {
                nmw.ShowBalloonTipCallback = (title, msg, sym) =>
                {
                    this.TaskbarIcon.ShowBalloonTip(title, msg, sym);
                };
            }
        }

        private void UpdateIcon(object sender, EventArgs e)
        {
            using var stream = Application.GetResourceStream(AnniversaryTheme.TrayUri).Stream;
            var old = TaskbarIcon.Icon;
            TaskbarIcon.Icon = new System.Drawing.Icon(stream, (int)SystemParameters.SmallIconWidth, (int)SystemParameters.SmallIconHeight);
            old?.Dispose();
        }

        private void TaskbarIcon_TrayLeftMouseUp(object sender, RoutedEventArgs e)
        {
            // RaiseEvent(new RoutedEventArgs(NewMainWindow.SuperActivateEvent));
            (Application.Current.MainWindow as NewMainWindow)?.SuperActivateAction();
        }

        private void MenuItem_OpenMainWindow_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current.MainWindow as NewMainWindow)?.SuperActivateAction();
        }

        private void MenuItem_Quit_Click(object sender, RoutedEventArgs e)
        {
            (Application.Current.MainWindow as NewMainWindow)?.CloseWithoutConfirmAction();
        }

        /*
        private void UserControl_ShowBalloonTip(object sender, RoutedEventArgs e)
        {
            var f = e as NewMainWindow.ShowBalloonTipRoutedEventArgs;
            TaskbarIcon.ShowBalloonTip(f.Title, f.Message, f.Symbol);
        }
        */
    }
}
