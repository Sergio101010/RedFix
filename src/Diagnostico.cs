using System.Diagnostics;
using System.Net;

namespace RedFix;

public enum Res { Ok, Aviso, Fallo, NoHecha }

public sealed record Prueba(string Nombre, Res Resultado, string Detalle)
{
    public string Marca => Resultado switch { Res.Ok => "✓", Res.Aviso => "!", Res.Fallo => "✕", _ => "–" };
    public string Nivel => Resultado switch { Res.Ok => "ok", Res.Aviso => "aviso", Res.Fallo => "error", _ => "neutro" };
}

public sealed record ResultadoDiagnostico(
    Tarjeta? Tarjeta, IReadOnlyList<Prueba> Pruebas, string Conclusion, Res Global,
    IReadOnlyList<Accion> Sugerencias, TimeSpan Duracion)
{
    public string EstadoCorto => Global switch
    {
        Res.Ok => "Todo correcto",
        Res.Aviso => "Funciona, con avisos",
        _ => $"Falla: {Pruebas.First(p => p.Resultado == Res.Fallo).Nombre}",
    };

    public string Nivel => Global switch { Res.Ok => "ok", Res.Aviso => "aviso", _ => "error" };
}

/// <summary>Lo medido en un diagnóstico. Concluir() solo depende de esto, así se puede probar con datos inventados.</summary>
public sealed record Mediciones
{
    public Tarjeta? Tarjeta { get; init; }
    public IReadOnlyList<Tarjeta> Todas { get; init; } = [];
    public int ErroresDriver24h { get; init; }
    public bool Medido4a7 { get; init; }
    public int RouterRespuestas { get; init; }   // de 5
    public long? RouterMs { get; init; }
    public string InternetDestino { get; init; } = "1.1.1.1";
    public int InternetRespuestas { get; init; } // de 3
    public long? InternetMs { get; init; }
    public bool Tcp443 { get; init; }
    public bool DnsOk { get; init; }
    public bool DnsEsperada { get; init; }
    public long? DnsMs { get; init; }
    public int? WebEstado { get; init; }
    public bool WebTexto { get; init; }
    public long? WebMs { get; init; }
}

public static class Diagnostico
{
    private const string NoSePrueba = "No se prueba: falló un paso anterior";

    /// <summary>Con <paramref name="elegida"/> prueba esa tarjeta aunque Windows salga a Internet por otra.</summary>
    public static async Task<ResultadoDiagnostico> EjecutarAsync(IReadOnlyList<Tarjeta> todas, Guid? elegida = null)
    {
        var reloj = Stopwatch.StartNew();
        var t = elegida is { } g ? todas.FirstOrDefault(x => x.Guid == g) ?? ElegirTarjeta(todas) : ElegirTarjeta(todas);
        int errores = 0;
        if (t is { ServicioDriver: not "" })
            errores = await Task.Run(() => EventosWindows.ContarErroresDriver(t.ServicioDriver, TimeSpan.FromHours(24)));
        var m = new Mediciones { Tarjeta = t, Todas = todas, ErroresDriver24h = errores };

        var previa = Concluir(m);
        if (previa.Pruebas.Take(3).Any(p => p.Resultado == Res.Fallo))
            return previa with { Duracion = reloj.Elapsed };

        // Si los tres primeros pasos pasaron, hay tarjeta con IP y router. La comprobación lo deja explícito.
        if (t is not { Puerta: { } puerta })
            return previa with { Duracion = reloj.Elapsed };

        // Pruebas 4 a 7, a la vez y con un límite total de 8 s.
        var origen = Sondeo.OrigenPara(t);
        using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var router = MedirPings(IPAddress.Parse(puerta), origen, 5, limite.Token);
        var cloudflare = MedirPings(IPAddress.Parse("1.1.1.1"), origen, 3, limite.Token);
        var google = MedirPings(IPAddress.Parse("8.8.8.8"), origen, 3, limite.Token);
        var dns = Sondeo.DnsAsync(origen, t.Dns.FirstOrDefault(), limite.Token);
        var web = Sondeo.WebAsync(origen, limite.Token);
        await Task.WhenAll(router, cloudflare, google, dns, web);

        var (destino, internet) = Mejor(("1.1.1.1", cloudflare.Result), ("8.8.8.8", google.Result));
        bool tcp = internet.Respuestas == 0 && await Sondeo.TcpAsync(IPAddress.Parse("1.1.1.1"), 443, origen);

        m = m with
        {
            Medido4a7 = true,
            RouterRespuestas = router.Result.Respuestas,
            RouterMs = router.Result.MedianaMs,
            InternetDestino = destino,
            InternetRespuestas = internet.Respuestas,
            InternetMs = internet.MedianaMs,
            Tcp443 = tcp,
            DnsOk = dns.Result.Ok,
            DnsEsperada = dns.Result.Esperada,
            DnsMs = dns.Result.Ms,
            WebEstado = web.Result.Estado,
            WebTexto = web.Result.Texto,
            WebMs = web.Result.Ms,
        };
        return Concluir(m, reloj.Elapsed);
    }

    /// <summary>La tarjeta por la que se sale a Internet o, si ninguna conecta, la que llega más lejos (la Ethernet si empatan).</summary>
    public static Tarjeta? ElegirTarjeta(IReadOnlyList<Tarjeta> todas)
    {
        var salida = todas.FirstOrDefault(t => t.EsSalida && t.Estado == EstadoTarjeta.Conectada);
        return salida ?? todas.OrderByDescending(Alcance).ThenBy(t => t.EsWifi).FirstOrDefault();

        static int Alcance(Tarjeta t) =>
            t.Estado == EstadoTarjeta.Desactivada || t.DriverConProblema ? 0
            : t.Estado == EstadoTarjeta.SinConexion ? 1
            : t.TieneConexion ? 3 : 2;
    }

    /// <summary>Saca de las mediciones los 7 resultados y la conclusión. No mide nada.</summary>
    public static ResultadoDiagnostico Concluir(Mediciones m, TimeSpan duracion = default)
    {
        var p = new Prueba?[7];
        string? conclusion = null;
        var sugerencias = new List<Accion>();
        var t = m.Tarjeta;

        // 1. Tarjeta
        if (t is null)
        {
            p[0] = new("Tarjeta", Res.Fallo, "No hay tarjetas de red físicas");
            conclusion = "No se encontró ninguna tarjeta de red física en este PC.";
        }
        else if (t.Estado == EstadoTarjeta.Desactivada)
        {
            p[0] = new("Tarjeta", Res.Fallo, "Desactivada en Windows");
            conclusion = m.Todas.Count > 1 && m.Todas.All(x => x.Estado == EstadoTarjeta.Desactivada)
                ? "Tus tarjetas de red están desactivadas: activa la Wi-Fi o la Ethernet."
                : $"Tu tarjeta {t.Titulo} está desactivada: actívala.";
            sugerencias.Add(Accion.Activar);
        }
        else if (t.DriverConProblema)
        {
            p[0] = new("Tarjeta", Res.Fallo, $"El driver tiene un problema (código {t.CodigoDriver})");
            conclusion = $"El driver de tu {t.Titulo} tiene un problema (código {t.CodigoDriver}). Reinicia la tarjeta; si sigue igual, reinicia el PC.";
            sugerencias.Add(Accion.Reiniciar);
        }
        else if (m.ErroresDriver24h > 0)
            p[0] = new("Tarjeta", Res.Aviso, $"Activada; el driver anotó {m.ErroresDriver24h} errores en 24 h");
        else
            p[0] = new("Tarjeta", Res.Ok, "Activada, driver sin errores");

        // 2. Enlace
        if (conclusion is null)
        {
            if (t!.Estado == EstadoTarjeta.SinConexion)
            {
                p[1] = new("Enlace", Res.Fallo, t.EsWifi ? "No está conectada a ninguna red" : "No hay cable conectado");
                conclusion = t.EsWifi
                    ? "Tu Wi-Fi no está conectado a ninguna red: conéctalo desde el icono de red de Windows (¿está activado el modo avión?)."
                    : "El cable de red parece desconectado: revisa los dos extremos y que el router esté encendido.";
                var otra = m.Todas.FirstOrDefault(x => x.Guid != t.Guid);
                if (otra is not null && !otra.TieneConexion)
                    conclusion += otra.Estado == EstadoTarjeta.Desactivada
                        ? $" Tu {otra.Titulo} está desactivada."
                        : $" Tampoco hay conexión por la {otra.Titulo}.";
            }
            else if (t.EsWifi && t.Rssi is int debil && debil < -80)
                p[1] = new("Enlace", Res.Aviso, $"Señal muy débil ({debil} dBm)");
            else if (t.EsWifi && t.Rssi is int regular && regular < -70)
                p[1] = new("Enlace", Res.Aviso, $"Señal regular ({regular} dBm)");
            else
                p[1] = new("Enlace", Res.Ok, t.EsWifi
                    ? (t.Rssi is int buena ? $"Conectada, señal buena ({buena} dBm)" : "Conectada")
                    : $"Cable conectado, {Tarjeta.FormatoVelocidad(t.VelocidadBps)}");
        }

        // 3. IP
        if (conclusion is null)
        {
            if (!t!.IpValida || t.Puerta is null)
            {
                string detalle = t.IPv4 is null ? "Sin dirección IPv4"
                    : t.IPv4.StartsWith("169.254.") ? $"{t.IPv4}: el router no te dio dirección"
                    : t.Puerta is null ? "Sin puerta de enlace" : $"{t.IPv4} aún no está lista";
                p[2] = new("IP", Res.Fallo, detalle);
                conclusion = $"Tu PC no recibe dirección del router: pulsa Reparar para pedir una IP nueva; si no basta, reinicia la {t.Titulo} y después el router.";
                sugerencias.AddRange([Accion.Reparar, Accion.Reiniciar]);
            }
            else
                p[2] = new("IP", Res.Ok, $"{t.IPv4} ({(t.IpAutomatica ? "automática" : "manual")})");
        }

        // 4 a 7
        if (conclusion is null && m.Medido4a7)
        {
            var router = m.RouterRespuestas == 0 ? Res.Fallo
                : m.RouterRespuestas < 4 || m.RouterMs >= 30 ? Res.Aviso : Res.Ok;
            string routerDet = m.RouterRespuestas == 0 ? "No responde al ping"
                : $"Respondió {m.RouterRespuestas} de 5 · {m.RouterMs} ms";

            Res internet; string internetDet;
            if (m.InternetRespuestas >= 2 && m.InternetMs < 150) (internet, internetDet) = (Res.Ok, $"{m.InternetDestino} responde en {m.InternetMs} ms");
            else if (m.InternetRespuestas >= 1) (internet, internetDet) = (Res.Aviso, $"{m.InternetDestino}: {m.InternetRespuestas} de 3 respuestas · {m.InternetMs} ms");
            else if (m.Tcp443) (internet, internetDet) = (Res.Ok, "Hay salida (el ping está bloqueado)");
            else (internet, internetDet) = (Res.Fallo, "Ni 1.1.1.1 ni 8.8.8.8 responden");

            Res dns; string dnsDet;
            if (!m.DnsOk) (dns, dnsDet) = (Res.Fallo, "No se resuelven los nombres");
            else if (!m.DnsEsperada) (dns, dnsDet) = (Res.Aviso, "Respondió con una dirección inesperada");
            else if (m.DnsMs >= 1000) (dns, dnsDet) = (Res.Aviso, $"Responde lento ({m.DnsMs} ms)");
            else (dns, dnsDet) = (Res.Ok, $"Resuelve en {m.DnsMs} ms");

            bool webOk = m.WebEstado == 200 && m.WebTexto;
            bool portal = m.WebEstado is (>= 300 and < 400) or 511 || (m.WebEstado == 200 && !m.WebTexto);
            bool proxy = m.WebEstado is 403 or 407;
            Res web; string webDet;
            if (webOk) (web, webDet) = m.WebMs < 2000 ? (Res.Ok, $"Responde en {m.WebMs} ms") : (Res.Aviso, $"Responde lento ({m.WebMs} ms)");
            else if (portal) (web, webDet) = (Res.Fallo, "La red pide iniciar sesión en una página");
            else if (proxy) (web, webDet) = (Res.Fallo, $"Un proxy la bloquea (HTTP {m.WebEstado})");
            else (web, webDet) = (Res.Fallo, m.WebEstado is int e ? $"Respuesta inesperada (HTTP {e})" : "Sin respuesta");

            // Coherencia: hay routers que no responden al ping, y redes que bloquean el ping hacia fuera.
            if (router == Res.Fallo && (internet != Res.Fallo || webOk))
                (router, routerDet) = (Res.Aviso, "No responde al ping (normal en algunos routers)");
            if (internet == Res.Fallo && webOk)
                (internet, internetDet) = (Res.Aviso, "El ping está bloqueado, pero la web funciona");

            p[3] = new("Router", router, routerDet);
            p[4] = new("Internet", internet, internetDet);
            p[5] = new("DNS", dns, dnsDet);
            p[6] = new("Web", web, webDet);

            if (portal) conclusion = "Esta red pide iniciar sesión en una página web: abre el navegador.";
            else if (router == Res.Fallo)
            {
                conclusion = $"Tu PC no logra comunicarse con el router: reinicia la {t!.Titulo} y, si sigue igual, el router.";
                sugerencias.Add(Accion.Reiniciar);
            }
            else if (internet == Res.Fallo) conclusion = "Tu router responde, pero no hay salida a Internet: reinicia el router y, si sigue igual, llama a tu proveedor.";
            else if (dns == Res.Fallo)
            {
                conclusion = "Hay Internet, pero no se resuelven los nombres de las páginas. Pulsa Reparar; si sigue igual, reinicia el router, y si tampoco, falla el DNS de tu proveedor.";
                sugerencias.Add(Accion.Reparar);
            }
            else if (web == Res.Fallo)
                conclusion = proxy
                    ? "Un proxy de Windows bloquea la web: revísalo en Configuración > Red e Internet > Proxy."
                    : "Hay Internet, pero la web no responde: puede bloquearla un antivirus, un firewall o una VPN.";
        }

        var pruebas = new List<Prueba>();
        string[] nombres = ["Tarjeta", "Enlace", "IP", "Router", "Internet", "DNS", "Web"];
        for (int i = 0; i < 7; i++) pruebas.Add(p[i] ?? new Prueba(nombres[i], Res.NoHecha, NoSePrueba));

        Res global;
        if (pruebas.Any(x => x.Resultado == Res.Fallo)) global = Res.Fallo;
        else if (pruebas.Any(x => x.Resultado == Res.Aviso))
        {
            global = Res.Aviso;
            var aviso = pruebas.First(x => x.Resultado == Res.Aviso);
            conclusion = aviso.Nombre switch
            {
                "Tarjeta" => $"Funciona, pero el driver de tu {t!.Titulo} anotó errores en las últimas 24 h. Si notas cortes, reinicia la tarjeta o actualiza el driver.",
                "Enlace" => "Funciona, pero la señal Wi-Fi es floja: acércate al router si notas cortes o lentitud.",
                "Router" when m.RouterRespuestas == 0 => "Todo funciona. Tu router no responde al ping, algo normal en algunos modelos.",
                "Router" => "Funciona, pero la conexión con el router pierde paquetes o va lenta. Si es Wi-Fi, acércate al router.",
                "Internet" when m.InternetRespuestas == 0 => "Todo funciona. Tu red bloquea el ping hacia Internet, pero la web responde.",
                "Internet" => "Funciona, pero la salida a Internet pierde paquetes o va lenta.",
                "DNS" => "Funciona, pero el DNS responde lento o de forma extraña. Si las páginas tardan en abrir, reinicia el router.",
                _ => "Funciona, pero la web responde lento.",
            };
        }
        else
        {
            global = Res.Ok;
            conclusion = "Todo funciona: tu conexión está bien en este momento.";
        }

        return new ResultadoDiagnostico(t, pruebas, conclusion!, global, sugerencias, duracion);
    }

    private readonly record struct Pings(int Respuestas, long? MedianaMs);

    private static (string, Pings) Mejor((string, Pings) a, (string, Pings) b) =>
        b.Item2.Respuestas > a.Item2.Respuestas
        || (b.Item2.Respuestas == a.Item2.Respuestas && b.Item2.MedianaMs < a.Item2.MedianaMs) ? b : a;

    private static async Task<Pings> MedirPings(IPAddress ip, IPAddress? origen, int veces, CancellationToken ct)
    {
        var tiempos = new List<long>();
        for (int i = 0; i < veces && !ct.IsCancellationRequested; i++)
            if (await Sondeo.PingAsync(ip, origen, 1000, ct) is long ms) tiempos.Add(ms);
        tiempos.Sort();
        return new(tiempos.Count, tiempos.Count == 0 ? null : tiempos[tiempos.Count / 2]);
    }
}