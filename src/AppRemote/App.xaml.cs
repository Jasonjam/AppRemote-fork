using System.Configuration;
using System.Data;
using System.Windows;

namespace AppRemote;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if ((e.Args.Length == 2 || e.Args.Length == 3) && e.Args[0] == "--vdd-driver")
        {
            try
            {
                string? packagePath = null;
                if (e.Args.Length == 3 && e.Args[1] == "install") packagePath = e.Args[2];
                Shutdown(global::AppRemote.Windows.VirtualDisplayDriver.Execute(e.Args[1], packagePath));
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(ex.Message, "Virtual Display Driver", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
