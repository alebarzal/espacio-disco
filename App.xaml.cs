using System.Windows;
using System.Windows.Threading;

namespace EspacioDisco;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("Ha ocurrido un error inesperado:\n\n" + e.Exception.Message,
            "Espacio en disco", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
