using System.Configuration;
using System.Data;
using System.Windows;

namespace ZDPI.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var mainWindow = new Views.MainWindow();
        bool startMinimized = e.Args.Any(a => 
            a.Equals("--minimized", StringComparison.OrdinalIgnoreCase) || 
            a.Equals("-minimized", StringComparison.OrdinalIgnoreCase));

        if (!startMinimized)
        {
            mainWindow.Show();
        }
    }
}

