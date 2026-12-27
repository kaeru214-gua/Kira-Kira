using System.Windows.Media;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using kirakira.WPF.Services;

namespace kirakira.WPF.Controls
{
    public sealed class StartupLogo : Border
    {
        readonly TaskCompletionSource<bool> complete = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        readonly DispatcherTimer check = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(80) };
        readonly System.Diagnostics.Stopwatch elapsed = new System.Diagnostics.Stopwatch();
        internal Task Finished => complete.Task;
        internal Func<bool> Ready;

        public StartupLogo()
        {
            Background = new SolidColorBrush(MacTheme.IsDark ? Color.FromRgb(23,24,26) : Color.FromRgb(249,249,251));
            Loaded += Begin;
            Unloaded += (_, __) => End();
            check.Tick += (_, __) =>
            {
                if (elapsed.Elapsed.TotalSeconds >= 9 || Ready?.Invoke() == true) End();
            };
        }

        void Begin(object sender, RoutedEventArgs e)
        {
            if (Finished.IsCompleted || Visibility != Visibility.Visible) return;
            elapsed.Start();
            check.Start();
            var theme = AnniversaryTheme.Index;
            var logo = new Viewbox { Width = theme == 0 ? 174 : 288, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            if (theme == 0)
                logo.Child = (Canvas)FindResource("OriginalKiraWordmark");
            else
                logo.Child = new Image { Source = AnniversaryArt.Get(theme, 60, MacTheme.IsDark, false) };
            Child = logo;
        }

        internal void End()
        {
            check.Stop();
            elapsed.Stop();
            Visibility = Visibility.Collapsed;
            Child = null;
            Ready = null;
            complete.TrySetResult(true);
        }
    }
}
