using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace RedFix;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private const int SegundosEstabilidad = 60;

    private readonly bool administrador = Environment.IsPrivilegedProcess;
    private List<Tarjeta> tarjetas = [];
    private ResultadoDiagnostico? ultimo;
    private ResultadoEstabilidad? ultimaEstabilidad;
    private DateTime horaDiagnostico, horaEstabilidad;
    private CancellationTokenSource? pruebaEnCurso;
    private bool ocupado;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Los botones de acción solo funcionan como administrador y si no hay otra operación en curso.</summary>
    public bool AccionesHabilitadas => administrador && !ocupado;

    public MainWindow()
    {
        InitializeComponent();
        Title = administrador ? "RedFix (administrador)" : "RedFix (solo lectura)";
        AvisoSoloLectura.Visibility = administrador ? Visibility.Collapsed : Visibility.Visible;
        PieAccesoDirecto.Visibility = AccesoDirecto.ConvieneOfrecer(Environment.ProcessPath) ? Visibility.Visible : Visibility.Collapsed;
        Closing += (_, _) => pruebaEnCurso?.Cancel();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await Ejecutar(async () =>
    {
        await Task.Run(() => Registro.Recortar());
        await LeerTarjetas(completa: true);
        await CargarRegistro();
    });

    private async void Actualizar_Click(object sender, RoutedEventArgs e) => await Ejecutar(async () =>
    {
        await LeerTarjetas(completa: true);
        await CargarRegistro();
    });

    private async void Diagnosticar_Click(object sender, RoutedEventArgs e) => await Ejecutar(async () =>
    {
        TextoDiagnosticar.Text = "Diagnosticando…";
        try
        {
            await LeerTarjetas(completa: false);
            var d = await Diagnostico.EjecutarAsync(tarjetas, TarjetaElegida);
            MostrarDiagnostico(d);
            Registro.Anotar(new Entrada(DateTimeOffset.Now, "diagnostico", d.Tarjeta?.Titulo, d.Nivel,
                $"Diagnóstico: {d.EstadoCorto.ToLowerInvariant()}", (long)d.Duracion.TotalMilliseconds));
            await CargarRegistro();
        }
        finally
        {
            TextoDiagnosticar.Text = "Diagnosticar";
        }
    });

    private async void Activar_Click(object sender, RoutedEventArgs e) => await Accionar(TarjetaDe(sender), Accion.Activar);
    private async void Desactivar_Click(object sender, RoutedEventArgs e) => await Accionar(TarjetaDe(sender), Accion.Desactivar);
    private async void Reiniciar_Click(object sender, RoutedEventArgs e) => await Accionar(TarjetaDe(sender), Accion.Reiniciar);
    private async void Reparar_Click(object sender, RoutedEventArgs e) => await Accionar(TarjetaDe(sender), Accion.Reparar);

    private async void Sugerido_Click(object sender, RoutedEventArgs e)
    {
        if (ultimo?.Tarjeta is not { } t || ((FrameworkElement)sender).Tag is not Accion accion) return;
        var actual = tarjetas.FirstOrDefault(x => x.Guid == t.Guid) ?? t;
        await Accionar(actual, accion);
    }

    private void VerTodo_Click(object sender, RoutedEventArgs e) =>
        new RegistroWindow(tarjetas) { Owner = this }.ShowDialog();

    private void ActualizarDriver_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:windowsupdate-optionalupdates") { UseShellExecute = true });

    private void AccesoDirecto_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AccesoDirecto.Crear(AccesoDirecto.RutaMenuInicio, Environment.ProcessPath!);
            PieAccesoDirecto.Text = "✓ Acceso directo creado: busca «RedFix» en el menú Inicio.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"No se pudo crear el acceso directo:\n\n{ex.Message}", "RedFix",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Copiar_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TextoParaCopiar());
        TextoCopiar.Text = "✓ Copiado";
        var temporizador = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        temporizador.Tick += (_, _) => { TextoCopiar.Text = "Copiar resultado"; temporizador.Stop(); };
        temporizador.Start();
    }

    private static Tarjeta TarjetaDe(object boton) => (Tarjeta)((FrameworkElement)boton).Tag;

    private static string Verbo(Accion a) => a switch
    {
        Accion.Desactivar => "Desactivar", Accion.Activar => "Activar", Accion.Reiniciar => "Reiniciar", _ => "Reparar",
    };

    private async Task Accionar(Tarjeta t, Accion accion)
    {
        if (!AccionesHabilitadas) return;
        string verbo = Verbo(accion);
        if (accion is Accion.Desactivar or Accion.Reiniciar)
        {
            string pregunta = $"¿{verbo} la {t.Titulo}?\n\n{Tarjetas.AvisoConexion(tarjetas, t, accion)}";
            var respuesta = MessageBox.Show(this, pregunta, "RedFix", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No);
            if (respuesta != MessageBoxResult.Yes) return;
        }

        await Ejecutar(async () =>
        {
            MensajeAccion.Visibility = Visibility.Visible;
            MensajeAccion.ClearValue(TextBlock.ForegroundProperty);
            var progreso = new Progress<string>(m => MensajeAccion.Text = $"{verbo} la {t.Titulo}: {m}");
            IProgress<string> informar = progreso;
            var r = await Task.Run(() => Tarjetas.Ejecutar(t.Guid, accion, informar.Report));
            string segundos = $"{Math.Max(1, Math.Round(r.Duracion.TotalSeconds)):0} s";
            MensajeAccion.Text = $"{(r.Ok ? "✓" : "✕")} {verbo} la {t.Titulo}: {r.Texto} ({segundos})";
            MensajeAccion.Foreground = Colores.Texto(r.Ok ? "ok" : "error");
            Registro.Anotar(new Entrada(DateTimeOffset.Now, "accion", t.Titulo, r.Ok ? "ok" : "error",
                $"{verbo} la {t.Titulo}: {r.Texto}", (long)r.Duracion.TotalMilliseconds));
            await LeerTarjetas(completa: true);
            await CargarRegistro();
        });
    }

    // ---------- Prueba de estabilidad ----------

    private async void Estabilidad_Click(object sender, RoutedEventArgs e)
    {
        if (pruebaEnCurso is not null)
        {
            pruebaEnCurso.Cancel(); // el botón hace de «Detener»
            return;
        }
        if (ocupado) return;

        Ocupar(true);
        BotonEstabilidad.IsEnabled = true;
        pruebaEnCurso = new CancellationTokenSource();
        TextoEstabilidad.Text = "Detener prueba";
        try
        {
            await LeerTarjetas(completa: false);
            var t = tarjetas.FirstOrDefault(x => x.Guid == TarjetaElegida) ?? Diagnostico.ElegirTarjeta(tarjetas);
            if (t is null || !t.TieneConexion)
            {
                MessageBox.Show(this, TarjetaElegida is null || t is null
                    ? "Ahora no hay conexión con el router por ninguna tarjeta. Pulsa Diagnosticar para ver qué falla."
                    : $"La {t.Titulo} no tiene conexión con el router. Pulsa Diagnosticar para ver qué falla.",
                    "RedFix", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            PanelEstabilidad.Visibility = Visibility.Visible;
            ResumenEstabilidad.Visibility = ConclusionEstabilidad.Visibility = Visibility.Collapsed;
            TituloEstabilidad.Text = $"Prueba de estabilidad · {t.Titulo}";
            GraficoEstabilidad.Children.Clear();
            int perdidos = 0;
            var progreso = new Progress<Muestra>(m =>
            {
                if (m.InternetMs is null) perdidos++;
                GraficoEstabilidad.Children.Add(Barra(m));
                ProgresoEstabilidad.Text = $"Midiendo: {m.Segundo} de {SegundosEstabilidad} s · sin respuesta: {perdidos}" +
                    (m.InternetMs is long ms ? $" · ahora {ms} ms" : " · ahora sin respuesta");
            });

            horaEstabilidad = DateTime.Now;
            var muestras = await Estabilidad.MedirAsync(t.Puerta, Sondeo.OrigenPara(t), SegundosEstabilidad, progreso, pruebaEnCurso.Token);
            var r = Estabilidad.Resumir(muestras, hayRouter: t.Puerta is not null, esWifi: t.EsWifi);
            MostrarEstabilidad(r, muestras.Count < SegundosEstabilidad);
            Registro.Anotar(new Entrada(DateTimeOffset.Now, "estabilidad", t.Titulo, r.Nivel,
                $"Prueba de estabilidad ({r.Segundos} s): {ResumenCorto(r)}", r.Segundos * 1000L));
            await CargarRegistro();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"La prueba de estabilidad falló:\n\n{ex.Message}", "RedFix", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            pruebaEnCurso?.Dispose();
            pruebaEnCurso = null;
            TextoEstabilidad.Text = "Prueba de estabilidad (60 s)";
            Ocupar(false);
        }
    }

    private static Rectangle Barra(Muestra m)
    {
        double alto = m.InternetMs is long ms ? Math.Clamp(4 + ms * 40.0 / 300, 4, 44) : 44;
        string nivel = m.InternetMs is null ? "error"
            : m.InternetMs > Estabilidad.PicoInternetMs || m.RouterMs > Estabilidad.PicoRouterMs ? "aviso" : "ok";
        return new Rectangle
        {
            Width = 9,
            Height = alto,
            Margin = new Thickness(0, 0, 3, 0),
            RadiusX = 1.5,
            RadiusY = 1.5,
            VerticalAlignment = VerticalAlignment.Bottom,
            Fill = Colores.Texto(nivel),
            ToolTip = $"{m.Hora:HH:mm:ss} · Internet: {(m.InternetMs is long i ? $"{i} ms" : "sin respuesta")} · " +
                      $"router: {(m.RouterMs is long r ? $"{r} ms" : "sin respuesta")}",
        };
    }

    private void MostrarEstabilidad(ResultadoEstabilidad r, bool detenida)
    {
        ultimaEstabilidad = r;
        ProgresoEstabilidad.Text = detenida ? $"Detenida a los {r.Segundos} s." : $"Terminada: {r.Segundos} s a las {DateTime.Now:HH:mm}.";
        ResumenEstabilidad.Text = TextoResumenEstabilidad(r);
        ResumenEstabilidad.Visibility = Visibility.Visible;
        ConclusionEstabilidad.Text = "→ " + r.Conclusion;
        if (r.Global == Res.Ok) ConclusionEstabilidad.ClearValue(TextBlock.ForegroundProperty);
        else ConclusionEstabilidad.Foreground = Colores.Texto(r.Nivel);
        ConclusionEstabilidad.Visibility = Visibility.Visible;
        BotonCopiar.Visibility = Visibility.Visible;
    }

    private static string ResumenCorto(ResultadoEstabilidad r) => r.Cortes.Count > 0
        ? $"{r.Cortes.Count} cortes, el mayor de {r.Cortes.Max(c => c.Segundos)} s"
        : $"sin cortes, {r.PerdidaInternet:0.#} % sin respuesta, {r.Picos} picos";

    private static string TextoResumenEstabilidad(ResultadoEstabilidad r)
    {
        var sb = new StringBuilder();
        sb.Append($"Sin respuesta: Internet {r.PerdidaInternet:0.#} % · router {r.PerdidaRouter:0.#} %");
        if (r.MediaInternetMs is long media) sb.Append($"   ·   Retraso a Internet: {media} ms de media, {r.MaxInternetMs} ms máximo");
        sb.Append($"   ·   Picos: {r.Picos}");
        foreach (var c in r.Cortes)
            sb.Append($"\nCorte a las {c.Inicio:HH:mm:ss}: {c.Segundos} s" + (c.TambienRouter ? " (también sin router)" : " (el router sí respondía)"));
        return sb.ToString();
    }

    // ---------- Copiar ----------

    private string TextoParaCopiar()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"RedFix · {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (ultimo is { } d)
        {
            sb.AppendLine();
            sb.AppendLine($"Diagnóstico de las {horaDiagnostico:HH:mm}" + (d.Tarjeta is null ? "" : $" ({d.Tarjeta.Titulo}, {d.Tarjeta.Descripcion})"));
            foreach (var p in d.Pruebas) sb.AppendLine($"  {p.Marca} {p.Nombre}: {p.Detalle}");
            sb.AppendLine($"Conclusión: {d.Conclusion}");
        }
        if (ultimaEstabilidad is { } r)
        {
            sb.AppendLine();
            sb.AppendLine($"Prueba de estabilidad de las {horaEstabilidad:HH:mm} ({r.Segundos} s)");
            foreach (var linea in TextoResumenEstabilidad(r).Split('\n')) sb.AppendLine("  " + linea.Replace("   ·   ", " · "));
            sb.AppendLine($"Conclusión: {r.Conclusion}");
        }
        return sb.ToString();
    }

    // ---------- Lectura y presentación ----------

    private async Task LeerTarjetas(bool completa)
    {
        tarjetas = await Task.Run(() => Tarjetas.Leer(completa));
        ListaTarjetas.ItemsSource = tarjetas;
        LlenarSelector();
    }

    /// <summary>Tarjeta elegida en «Probar por»; null = la que usa Windows.</summary>
    private Guid? TarjetaElegida => (ComboTarjeta.SelectedItem as ComboBoxItem)?.Tag as Guid?;

    private void LlenarSelector()
    {
        var elegida = TarjetaElegida;
        var salida = tarjetas.FirstOrDefault(t => t.EsSalida);
        ComboTarjeta.Items.Clear();
        ComboTarjeta.Items.Add(new ComboBoxItem { Content = salida is null ? "Automático" : $"Automático ({salida.Titulo})" });
        foreach (var t in tarjetas)
            ComboTarjeta.Items.Add(new ComboBoxItem { Content = t.Titulo, Tag = t.Guid });
        ComboTarjeta.SelectedItem = ComboTarjeta.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag as Guid? == elegida)
            ?? ComboTarjeta.Items[0];
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        bool ctrl = System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control;
        if (e.Key == System.Windows.Input.Key.F5 && BotonActualizar.IsEnabled) Actualizar_Click(this, e);
        else if (ctrl && e.Key == System.Windows.Input.Key.D && BotonDiagnosticar.IsEnabled) Diagnosticar_Click(this, e);
        else return;
        e.Handled = true;
    }

    private async Task CargarRegistro()
    {
        var actuales = tarjetas;
        var lineas = await Task.Run(() => Registro.Historial(actuales, TimeSpan.FromDays(7), menores: false));
        ListaRegistro.ItemsSource = lineas.Take(6).ToList();
        RegistroVacio.Visibility = lineas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MostrarDiagnostico(ResultadoDiagnostico d)
    {
        ultimo = d;
        horaDiagnostico = DateTime.Now;
        DiagnosticoVacio.Visibility = Visibility.Collapsed;
        TituloDiagnostico.Text = d.Tarjeta is null
            ? $"Diagnóstico de las {horaDiagnostico:HH:mm}"
            : $"Diagnóstico de las {horaDiagnostico:HH:mm} · {d.Tarjeta.Titulo}";
        ListaPruebas.ItemsSource = d.Pruebas;
        Conclusion.Text = "→ " + d.Conclusion;
        Conclusion.Visibility = Visibility.Visible;
        EstadoGeneral.Text = d.EstadoCorto;
        PastillaGeneral.Background = Colores.Fondo(d.Nivel);
        BotonCopiar.Visibility = Visibility.Visible;

        Button[] botones = [BotonSugerido1, BotonSugerido2];
        for (int i = 0; i < botones.Length; i++)
        {
            bool hay = d.Tarjeta is not null && i < d.Sugerencias.Count;
            botones[i].Visibility = hay ? Visibility.Visible : Visibility.Collapsed;
            if (!hay) continue;
            botones[i].Tag = d.Sugerencias[i];
            botones[i].Content = $"{Verbo(d.Sugerencias[i])} la {d.Tarjeta!.Titulo}";
        }
    }

    /// <summary>Ejecuta una operación con los botones bloqueados y muestra cualquier error en un mensaje.</summary>
    private async Task Ejecutar(Func<Task> trabajo)
    {
        if (ocupado) return;
        Ocupar(true);
        try
        {
            await trabajo();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Algo falló:\n\n{ex.Message}", "RedFix", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Ocupar(false);
        }
    }

    private void Ocupar(bool valor)
    {
        ocupado = valor;
        BotonDiagnosticar.IsEnabled = !valor;
        BotonActualizar.IsEnabled = !valor;
        BotonEstabilidad.IsEnabled = !valor;
        ComboTarjeta.IsEnabled = !valor;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AccionesHabilitadas)));
    }
}
