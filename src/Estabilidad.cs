using System.Net;

namespace RedFix;

/// <summary>Una medida por segundo: tiempo de respuesta del router y de Internet (null = no respondió).</summary>
public sealed record Muestra(int Segundo, DateTimeOffset Hora, long? RouterMs, long? InternetMs);

public sealed record Corte(DateTimeOffset Inicio, int Segundos, bool TambienRouter);

public sealed record ResultadoEstabilidad(
    int Segundos, double PerdidaRouter, double PerdidaInternet, long? MediaInternetMs, long? MaxInternetMs,
    int Picos, IReadOnlyList<Corte> Cortes, string Conclusion, Res Global)
{
    public string Nivel => Global switch { Res.Ok => "ok", Res.Aviso => "aviso", _ => "error" };
}

/// <summary>
/// Prueba de estabilidad: durante un tiempo, un ping por segundo al router y a Internet (1.1.1.1 y 8.8.8.8;
/// basta con que responda uno). Descubre cortes breves que un diagnóstico puntual no ve.
/// </summary>
public static class Estabilidad
{
    public const int PicoInternetMs = 250;
    public const int PicoRouterMs = 100;

    public static async Task<List<Muestra>> MedirAsync(string? puerta, IPAddress? origen, int segundos, IProgress<Muestra> progreso, CancellationToken ct)
    {
        var router = puerta is not null && IPAddress.TryParse(puerta, out var ip) ? ip : null;
        var destinos = new[] { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") };
        var muestras = new List<Muestra>();
        var inicio = DateTimeOffset.Now;
        for (int s = 0; s < segundos && !ct.IsCancellationRequested; s++)
        {
            var hora = DateTimeOffset.Now;
            var pRouter = router is null ? Task.FromResult<long?>(null) : Sondeo.PingAsync(router, origen, 900, ct);
            var pInternet = destinos.Select(d => Sondeo.PingAsync(d, origen, 900, ct)).ToArray();
            await Task.WhenAll(pInternet.Append(pRouter));
            long? internet = pInternet.Select(p => p.Result).Where(r => r is not null).Min();
            var m = new Muestra(s + 1, hora, pRouter.Result, internet);
            muestras.Add(m);
            progreso.Report(m);

            // Una medida por segundo, contando desde el inicio para no acumular retraso.
            var espera = inicio.AddSeconds(s + 1) - DateTimeOffset.Now;
            if (espera > TimeSpan.Zero)
            {
                try { await Task.Delay(espera, ct); }
                catch (OperationCanceledException) { break; }
            }
        }
        return muestras;
    }

    /// <summary>Resume las muestras. Un corte son 2 o más segundos seguidos sin respuesta de Internet.</summary>
    public static ResultadoEstabilidad Resumir(IReadOnlyList<Muestra> muestras, bool hayRouter, bool esWifi)
    {
        int n = muestras.Count;
        if (n == 0) return new(0, 0, 0, null, null, 0, [], "La prueba no llegó a medir nada.", Res.Fallo);

        double perdidaRouter = hayRouter ? 100.0 * muestras.Count(m => m.RouterMs is null) / n : 0;
        double perdidaInternet = 100.0 * muestras.Count(m => m.InternetMs is null) / n;
        var tiempos = muestras.Where(m => m.InternetMs is not null).Select(m => m.InternetMs!.Value).ToList();
        long? media = tiempos.Count == 0 ? null : (long)tiempos.Average();
        long? maximo = tiempos.Count == 0 ? null : tiempos.Max();
        int picos = muestras.Count(m => m.InternetMs > PicoInternetMs || m.RouterMs > PicoRouterMs);

        var cortes = new List<Corte>();
        for (int i = 0; i < n;)
        {
            if (muestras[i].InternetMs is not null) { i++; continue; }
            int j = i;
            while (j < n && muestras[j].InternetMs is null) j++;
            if (j - i >= 2)
            {
                bool router = hayRouter && muestras.Skip(i).Take(j - i).Count(m => m.RouterMs is null) * 2 >= j - i;
                cortes.Add(new Corte(muestras[i].Hora, j - i, router));
            }
            i = j;
        }

        string conclusion;
        Res global;
        if (perdidaInternet == 100)
        {
            global = Res.Fallo;
            conclusion = perdidaRouter == 100 && hayRouter
                ? "No hubo respuesta ni del router ni de Internet en toda la prueba: no hay conexión. Pulsa Diagnosticar."
                : "Internet no respondió en toda la prueba: no hay salida a Internet (o tu red bloquea el ping). Pulsa Diagnosticar.";
        }
        else if (cortes.Count > 0)
        {
            global = Res.Fallo;
            int mayor = cortes.Max(c => c.Segundos);
            string cuantos = cortes.Count == 1 ? $"Hubo 1 corte de {mayor} s" : $"Hubo {cortes.Count} cortes, el mayor de {mayor} s";
            conclusion = cortes.Any(c => c.TambienRouter)
                ? $"{cuantos}, y en ellos también se perdió el router: el problema está entre tu PC y el router" +
                  (esWifi ? " (la Wi-Fi o su driver). Acércate al router o prueba con cable para confirmarlo." : " (el cable o el puerto del router).")
                : $"{cuantos} mientras el router respondía: el fallo está en la salida a Internet (el router o tu proveedor).";
        }
        else if (perdidaInternet > 2 || perdidaRouter > 2 || picos >= 3)
        {
            global = Res.Aviso;
            conclusion = $"Sin cortes, pero la conexión es irregular: se perdió el {perdidaInternet:0.#} % de los pings a Internet " +
                $"y hubo {picos} picos de retraso (máximo {maximo} ms).";
        }
        else
        {
            global = Res.Ok;
            conclusion = $"Conexión estable durante {n} s: sin cortes y con {media} ms de media hacia Internet.";
        }

        return new(n, perdidaRouter, perdidaInternet, media, maximo, picos, cortes, conclusion, global);
    }
}
