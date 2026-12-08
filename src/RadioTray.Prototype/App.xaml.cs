using System.Windows;

namespace RadioTray.Prototype
{
    public partial class App : System.Windows.Application
    {
        private void App_Startup(object sender, StartupEventArgs e)
        {
            ThemeManager.LoadSavedTheme();
            new MainWindow().Show();
        }
    }
}