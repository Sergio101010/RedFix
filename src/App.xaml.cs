using System.Windows;
using System.Windows.Threading;

namespace RedFix;

public partial class App : Application
{
    public App()
    {
        // Un error no previsto se muestra en lugar de cerrar la app sin explicación.
        DispatcherUnhandledException += (_, e) =>
        {
            MessageBox.Show($"Algo falló y RedFix no pudo terminar la operación:\n\n{e.Exception.Message}",
                "RedFix", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
    }
}
