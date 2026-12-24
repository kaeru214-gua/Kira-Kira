namespace kirakira.WPF.Pages
{
    /// <summary>
    /// Interaction logic for LogPage.xaml
    /// </summary>
    public partial class LogPage
    {
        public LogPage()
        {
            this.InitializeComponent();
            this.VersionTextBlock.Text = " " + kirakiraVersion.FullSemVer;
            this.VersionTextBlock.ToolTip = kirakiraVersion.InformationalVersion;
        }
    }
}
