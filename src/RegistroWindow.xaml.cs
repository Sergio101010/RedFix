using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace RedFix;

public partial class RegistroWindow : Window
{
    private readonly IReadOnlyList<Tarjeta> tarjetas;
    private List<Linea> lineas = [];
    private bool cargado;

    public RegistroWindow(IReadOnlyList<Tarjeta> tarjetas)
    {
        this.tarjetas = tarjetas;
        InitializeComponent();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        cargado = true;
        await Cargar();
    }

    private async void Periodo_Changed(object sender, RoutedEventArgs e)
    {
        if (cargado) await Cargar();
    }

    private void Filtro_Checked(object sender, RoutedEventArgs e)
    {
        if (cargado) Aplicar();
    }

    private TimeSpan? Periodo => ComboPeriodo.SelectedIndex switch
    {
        0 => DateTime.Now - DateTime.Today,
        1 => TimeSpan.FromDays(7),
        _ => null,
    };

    private async Task Cargar()
    {
        Pie.Text = "Cargando…";
        var periodo = Periodo;
        bool menores = VerMenores.IsChecked == true;
        try
        {
            lineas = await Task.Run(() => Registro.Historial(tarjetas, periodo, menores));
        }
        catch (Exception ex)
        {
            lineas = [];
            Pie.Text = $"No se pudo leer el registro: {ex.Message}";
            return;
        }
        Aplicar();
    }

    private void Aplicar()
    {
        string origen = FiltroApp.IsChecked == true ? "App" : FiltroWindows.IsChecked == true ? "Windows" : "";
        var visibles = lineas.Where(l => origen == "" || l.Fuente == origen).ToList();
        Lista.ItemsSource = visibles;
        Pie.Text = $"{visibles.Count} líneas"
            + (Periodo is null ? " · los eventos de Windows llegan hasta 7 días atrás" : "");
    }

    private void Exportar_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new SaveFileDialog
        {
            FileName = $"registro-redfix-{DateTime.Now:yyyy-MM-dd}.csv",
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            var visibles = (Lista.ItemsSource as IEnumerable<Linea>) ?? [];
            Registro.ExportarCsv(dialogo.FileName, visibles);
            Pie.Text = $"Guardado en {dialogo.FileName}";
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, $"No se pudo guardar el archivo:\n\n{ex.Message}", "RedFix",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
