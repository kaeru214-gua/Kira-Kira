using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using kirakira.WPF.Controls;
using kirakira.WPF.Services;
using Hardcodet.Wpf.TaskbarNotification;
using ModernWpf.Controls;
using Serilog;
using WPFLocalizeExtension.Engine;
using WPFLocalizeExtension.Extensions;

#nullable enable
namespace kirakira.WPF
{
    /// <summary>
    /// Interaction logic for NewMainWindow.xaml
    /// </summary>
    public partial class NewMainWindow : Window
    {
        public string SoftwareVersion { get; }

        public NewMainWindow()
        {
            this.SoftwareVersion = kirakiraVersion.FullSemVer;

            LocalizeDictionary.Instance.Culture = CultureInfo.CurrentUICulture;
#if DEBUG
            LocalizeDictionary.Instance.OutputMissingKeys = true;
            LocalizeDictionary.Instance.MissingKeyEvent += (object sender, MissingKeyEventArgs e) => MessageBox.Show("Missing: " + e.Key);
#endif

            kirakira.WPF.Controls.AnniversaryTheme.ApplyAppIcon();
            this.InitializeComponent();
            if (!Pages.RootPage.CommandArgumentHide && !Pages.RootPage.CommandArgumentAskPath &&
                !Pages.RootPage.CommandArgumentFirstRun)
                this.Opening.Visibility = Visibility.Visible;
            else this.Opening.End();
            this.Loaded += (s, e) => WindowEffects.RemoveBorder(this);
            var work = SystemParameters.WorkArea;
            this.Width = Math.Min(this.Width, work.Width);
            this.Height = Math.Min(this.Height, work.Height);
            this.SetPageZoom(AppearanceManager.Current.PageZoom, false);
            this.PreviewKeyDown += this.ZoomKeyDown;

            SingleInstance.NotificationReceived += this.SingleInstance_NotificationReceived;
        }

        internal static readonly int[] ZoomSteps = { 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200 };
        internal event EventHandler? ZoomChanged;

        internal void SetPageZoom(int percent, bool persist = true)
        {
            if (Array.IndexOf(ZoomSteps, percent) < 0) percent = 100;
            this.RootPage.LayoutTransform = new ScaleTransform(percent / 100.0, percent / 100.0);
            AppearanceManager.Current.PageZoom = percent;
            if (persist) AppearanceManager.Save();
            this.ZoomChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ZoomKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ~ModifierKeys.Shift) != ModifierKeys.Control) return;
            var index = Array.IndexOf(ZoomSteps, AppearanceManager.Current.PageZoom);
            switch (e.Key)
            {
                case Key.OemPlus: case Key.Add: index++; break;
                case Key.OemMinus: case Key.Subtract: index--; break;
                case Key.D0: case Key.NumPad0: index = Array.IndexOf(ZoomSteps, 100); break;
                default: return;
            }
            e.Handled = true;
            this.SetPageZoom(ZoomSteps[Math.Max(0, Math.Min(index, ZoomSteps.Length - 1))]);
        }

        private async System.Threading.Tasks.Task EnableMaterialAfterOpening()
        {
            await Opening.Finished;
            if(IsLoaded)MacTheme.ApplyWindowMaterial();
            else Loaded+=(_,__)=>MacTheme.ApplyWindowMaterial();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if(Services.GlobalKeys.Current==null)_=new Services.GlobalKeys(this);
            _=EnableMaterialAfterOpening();

            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook(this.WindowProc);
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            try { this.Activate(); }
            catch (Exception) { }
        }

        private void SingleInstance_NotificationReceived(object sender, EventArgs e) => this.SuperActivateAction();

        public event EventHandler? NativeBeforeWindowClose;

        internal Action<string, string, BalloonIcon>? ShowBalloonTipCallback { get; set; }

        internal void CloseWithoutConfirmAction()
        {
            this.CloseConfirmed = true;
            _ = this.Dispatcher.BeginInvoke(this.Close, DispatcherPriority.Normal);
        }

        internal void SuperActivateAction()
        {
            try
            {
                this.Show();
                if (restoreAfterTray) RestoreSurfaces();
                this.WindowState = WindowState.Normal;
                this.Topmost = true;
                this.Activate();
                this.Topmost = false;
                this.Focus();
            }
            catch (Exception)
            { }
        }

        private bool notification_showed = false;
        public bool HideToTray { get; set; } = false;
        public bool HideToTrayBlockedByContentDialog { get; set; } = false;

        private void Window_StateChanged(object sender, EventArgs e)
        {
            (this.RootPage as Pages.RootPage)?.SetWindowMaximized(this.WindowState == WindowState.Maximized);

            if (this.HideToTray && !this.HideToTrayBlockedByContentDialog && this.WindowState == WindowState.Minimized)
            {
                this.Hide();
                if (!this.notification_showed)
                {
                    this.notification_showed = true;
                    var title = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:TaskbarIconControl_Title");
                    var body = LocExtension.GetLocalizedValue<string>("kirakira.WPF:Strings:TaskbarIconControl_MinimizedNotification");
                    this.ShowBalloonTipCallback?.Invoke(title, body, BalloonIcon.Info);
                }
            }
        }

        internal bool IsMovingOrSizing { get; private set; }
        internal event EventHandler? MoveSizeChanged;
        private void SetMoveSize(bool moving)
        {
            if (IsMovingOrSizing == moving) return;
            IsMovingOrSizing = moving;
            // Keep native drag, snap and DPI handling. Avoid recompositing the desktop
            // through Acrylic and repositioning the video popup for each cursor move.
            if (AppearanceManager.Current.UseAcrylic) MacTheme.ApplyWindowMaterial();
            MoveSizeChanged?.Invoke(this, EventArgs.Empty);
        }

        // 无边框 + AllowsTransparency 的窗口最大化时会盖住任务栏，
        // 通过 WM_GETMINMAXINFO 把最大化尺寸限制在当前显示器的工作区。
        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            const int WM_NCHITTEST = 0x0084;
            const int WM_ENTERSIZEMOVE = 0x0231, WM_EXITSIZEMOVE = 0x0232;
            if (msg == WM_ENTERSIZEMOVE || msg == WM_EXITSIZEMOVE)
            {
                SetMoveSize(msg == WM_ENTERSIZEMOVE);
                return IntPtr.Zero;
            }
            const int HTLEFT = 10;
            const int HTRIGHT = 11;
            const int HTTOP = 12;
            const int HTTOPLEFT = 13;
            const int HTTOPRIGHT = 14;
            const int HTBOTTOM = 15;
            const int HTBOTTOMLEFT = 16;
            const int HTBOTTOMRIGHT = 17;

            if (msg == WM_GETMINMAXINFO)
            {
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                var dpi = VisualTreeHelper.GetDpi(this);
                info.ptMinTrackSize.X = (int)Math.Round(this.MinWidth * dpi.DpiScaleX);
                info.ptMinTrackSize.Y = (int)Math.Round(this.MinHeight * dpi.DpiScaleY);

                var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref monitorInfo))
                {
                    var work = monitorInfo.rcWork;
                    var full = monitorInfo.rcMonitor;
                    info.ptMaxPosition.X = work.Left - full.Left;
                    info.ptMaxPosition.Y = work.Top - full.Top;
                    info.ptMaxSize.X = work.Right - work.Left;
                    info.ptMaxSize.Y = work.Bottom - work.Top;
                    Marshal.StructureToPtr(info, lParam, true);
                    handled = true;
                }
            }
            else if (msg == WM_NCHITTEST)
            {
                // 去掉 WindowChrome 后自己实现 8px 边缘缩放，避免 WindowChrome
                // 与分层窗口组合时在圆角外画出黑色方块。
                long lp = lParam.ToInt64();
                int screenX = (short)(lp & 0xFFFF);
                int screenY = (short)((lp >> 16) & 0xFFFF);
                var p = this.PointFromScreen(new Point(screenX, screenY));
                const double edge = 8;

                bool left = p.X >= 0 && p.X <= edge;
                bool right = p.X >= this.ActualWidth - edge && p.X <= this.ActualWidth;
                bool top = p.Y >= 0 && p.Y <= edge;
                bool bottom = p.Y >= this.ActualHeight - edge && p.Y <= this.ActualHeight;

                if (this.WindowState == WindowState.Normal && (left || right || top || bottom))
                {
                    handled = true;
                    if (top && left) return (IntPtr)HTTOPLEFT;
                    if (top && right) return (IntPtr)HTTOPRIGHT;
                    if (bottom && left) return (IntPtr)HTBOTTOMLEFT;
                    if (bottom && right) return (IntPtr)HTBOTTOMRIGHT;
                    if (left) return (IntPtr)HTLEFT;
                    if (right) return (IntPtr)HTRIGHT;
                    if (top) return (IntPtr)HTTOP;
                    return (IntPtr)HTBOTTOM;
                }
                // Native caption hit testing supports drag-to-restore and double-click.
                if (this.RootPage.IsCaption(this.TranslatePoint(p, this.RootPage)))
                {
                    handled = true;
                    return (IntPtr)2; // HTCAPTION
                }
            }

            return IntPtr.Zero;
        }

        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        #region Confirm Close Window

        private bool CloseConfirmed = false;
        private bool restoreAfterTray;

        private void RestoreSurfaces()
        {
            restoreAfterTray = false;
            try { this.RootPage.SetDialogOverlayMode(false); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "[托盘] 恢复视频画面失败"); }
        }

        private readonly SemaphoreSlim CloseWindowSemaphoreSlim = new SemaphoreSlim(1, 1);

        public bool PromptCloseConfirm { get; set; } = true;

#pragma warning disable VSTHRD100 // Avoid async void methods
        private async void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
#pragma warning restore VSTHRD100 // Avoid async void methods
        {
            Serilog.Log.Information("[退出] Closing: prompt={P} confirmed={C}", this.PromptCloseConfirm, this.CloseConfirmed);
            if (!this.CloseConfirmed)
            {
                e.Cancel = true;

                if (ContentDialogExtensions.IsAnyDialogOpen) return;
                if (!this.CloseWindowSemaphoreSlim.Wait(0)) return;
                bool pinned = Topmost;
                try
                {
                    // Return from the native Closing callback before changing visibility.
                    await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Normal);
                    var dialog = new CloseWindowConfirmDialog();
                    Topmost = false;
                    this.RootPage.SetDialogOverlayMode(true);
                    try
                    {
                        this.RootPage.IsEnabled = false;
                        ExitLayer.Children.Add(dialog);
                        ExitLayer.Visibility = Visibility.Visible;
                        dialog.Focus();
                        await dialog.Completion;
                    }
                    finally
                    {
                        // Remove the shade before hiding. Do not re-show VLC until restore.
                        ExitLayer.Visibility = Visibility.Collapsed;
                        ExitLayer.Children.Clear();
                        this.RootPage.IsEnabled = true;
                    }

                    if (dialog.ToTray)
                    {
                        this.Hide();
                        restoreAfterTray = true;
                    }
                    else if (dialog.Confirmed) CloseWithoutConfirmAction();
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[退出] 关闭确认失败，保留窗口");
                }
                finally
                {
                    this.CloseWindowSemaphoreSlim.Release();
                    if (!CloseConfirmed && !restoreAfterTray)
                    {
                        Topmost = pinned;
                        RestoreSurfaces();
                    }
                }
            }
            else
            {
                try { VideoCompressService.Shutdown(); } catch { }
                SingleInstance.NotificationReceived -= this.SingleInstance_NotificationReceived;
                Log.Logger.ForContext<NewMainWindow>().Debug("Window Closing");
                NativeBeforeWindowClose?.Invoke(this, EventArgs.Empty);
                return;
            }
        }

        #endregion
    }
}
