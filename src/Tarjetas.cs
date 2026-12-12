using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ManagedNativeWifi;

namespace RedFix;

public enum EstadoTarjeta { Conectada, SinConexion, Desactivada }

public enum Accion { Desactivar, Activar, Reiniciar, Reparar }

public sealed record Dato(string Etiqueta, string Valor);

public sealed record ResultadoAccion(bool Ok, string Texto, TimeSpan Duracion);

/// <summary>Una tarjeta de red física, con los datos ya listos para mostrar.</summary>
public sealed record Tarjeta
{
    public required Guid Guid { get; init; }
    public required string Descripcion { get; init; }
    public required bool EsWifi { get; init; }
    public required EstadoTarjeta Estado { get; init; }
    public ulong VelocidadBps { get; init; }
    public uint CodigoDriver { get; init; }
    public string ServicioDriver { get; init; } = "";
    public string? VersionDriver { get; init; }
    public DateTime? FechaDriver { get; init; }
    public string? FabricanteDriver { get; init; }
    /// <summary>Cuándo se instaló el driver actual (la última vez que Windows instaló el dispositivo).</summary>
    public DateTime? InstalacionDriver { get; init; }
    /// <summary>Errores y avisos del driver en los últimos 7 días o desde su instalación, si es más reciente (null si no se contaron).</summary>
    public int? ErroresDriver { get; init; }
    public DateTimeOffset? UltimoErrorDriver { get; init; }
    public string? IPv4 { get; init; }
    public bool IpAutomatica { get; init; }
    /// <summary>IPv4 lista para usarse (estado Preferred) y fuera de 169.254.x.x.</summary>
    public bool IpValida { get; init; }
    public string? Puerta { get; init; }
    public IReadOnlyList<string> Dns { get; init; } = [];
    public int? SenalPct { get; init; }
    public int? Rssi { get; init; }
    public string? Banda { get; init; }
    public string? Red { get; init; }
    /// <summary>Es la tarjeta que Windows usa ahora para salir a Internet.</summary>
    public bool EsSalida { get; init; }

    public bool TieneConexion => Estado == EstadoTarjeta.Conectada && IpValida && Puerta is not null;
    /// <summary>Código del Administrador de dispositivos distinto de 0 (correcto) y de 22 (desactivada).</summary>
    public bool DriverConProblema => CodigoDriver is not 0 and not 22;

    public string Titulo => EsWifi ? "Wi-Fi" : "Ethernet";
    public string Icono => EsWifi ? "" : "";
    public bool PuedeActivar => Estado == EstadoTarjeta.Desactivada;
    public bool PuedeDesactivar => Estado != EstadoTarjeta.Desactivada;
    public bool PuedeReiniciar => Estado != EstadoTarjeta.Desactivada;
    public bool PuedeReparar => Estado == EstadoTarjeta.Conectada;

    /// <summary>A partir de cuántos errores se recomienda actualizar el driver.</summary>
    public const int UmbralErroresDriver = 5;
    public static readonly TimeSpan VentanaErrores = TimeSpan.FromDays(7);

    /// <summary>El driver se instaló hace menos de 7 días: los errores se cuentan desde entonces.</summary>
    public bool DriverReciente => InstalacionDriver is DateTime i && DateTime.Now - i < VentanaErrores;
    public bool MostrarAvisoDriver => ErroresDriver >= UmbralErroresDriver;
    public string AvisoDriver => DriverReciente
        ? $"El driver anotó {ErroresDriver} errores desde que se instaló el {Fecha(InstalacionDriver!.Value)} (el último {Hace(UltimoErrorDriver)}): " +
          "esa versión no lo arregló. Busca una más nueva en la web del fabricante de tu PC o en Windows Update."
        : $"El driver anotó {ErroresDriver} errores esta semana (el último {Hace(UltimoErrorDriver)}): conviene actualizarlo " +
          "desde Windows Update (actualizaciones opcionales) o desde la web del fabricante de tu PC.";

    private static string Fecha(DateTime f) => f.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("es-CO"));

    public static string Hace(DateTimeOffset? cuando)
    {
        if (cuando is not { } c) return "";
        var t = DateTimeOffset.Now - c;
        return t.TotalMinutes < 1 ? "hace un momento"
            : t.TotalHours < 1 ? $"hace {(int)t.TotalMinutes} min"
            : t.TotalDays < 1 ? $"hace {(int)t.TotalHours} h"
            : (int)t.TotalDays == 1 ? "hace 1 día" : $"hace {(int)t.TotalDays} días";
    }

    public string EstadoTexto => DriverConProblema ? "Problema del driver" : Estado switch
    {
        EstadoTarjeta.Desactivada => "Desactivada",
        EstadoTarjeta.SinConexion => EsWifi ? "Sin conectar" : "Sin cable",
        _ => IpValida && Puerta is not null ? "Conectada" : "Sin IP válida",
    };

    public string NivelEstado => DriverConProblema ? "error" : Estado switch
    {
        EstadoTarjeta.Conectada => TieneConexion ? "ok" : "aviso",
        _ => "neutro",
    };

    public IReadOnlyList<Dato> Datos
    {
        get
        {
            var d = new List<Dato>();
            switch (Estado)
            {
                case EstadoTarjeta.Desactivada:
                    d.Add(new("Estado", "Desactivada en Windows"));
                    break;
                case EstadoTarjeta.SinConexion:
                    d.Add(new("Estado", EsWifi ? "No está conectada a ninguna red" : "Activada, sin cable conectado"));
                    break;
                default:
                    if (EsWifi)
                    {
                        d.Add(new("Red", Red ?? "Wi-Fi conectado"));
                        if (Rssi is int r) d.Add(new("Señal", $"{CalidadSenal(r)} · {SenalPct} % · {r} dBm"));
                        if (Banda is not null) d.Add(new("Banda", Banda));
                    }
                    d.Add(new("Velocidad", FormatoVelocidad(VelocidadBps)));
                    d.Add(new("IP", IPv4 is null ? "-"
                        : IpValida ? $"{IPv4} ({(IpAutomatica ? "automática" : "manual")})"
                        : IPv4.StartsWith("169.254.") ? $"{IPv4} (sin router)" : $"{IPv4} (aún no lista)"));
                    d.Add(new("Router", Puerta ?? "-"));
                    if (Dns.Count > 0) d.Add(new("DNS", string.Join(", ", Dns)));
                    break;
            }
            var driver = new List<string>();
            if (DriverConProblema) driver.Add($"Problema (código {CodigoDriver})");
            if (VersionDriver is not null) driver.Add(VersionDriver);
            if (InstalacionDriver is DateTime i) driver.Add($"instalado el {Fecha(i)}");
            else if (FechaDriver is DateTime f) driver.Add($"del {Fecha(f)}");
            if (driver.Count > 0) d.Add(new("Driver", string.Join(" · ", driver)));

            if (ErroresDriver is int n)
            {
                string periodo = DriverReciente ? "desde que se instaló" : "esta semana";
                d.Add(new("Errores", n == 0 ? $"Ninguno {periodo}" : $"{n} {periodo} · el último {Hace(UltimoErrorDriver)}"));
            }
            return d;
        }
    }

    public static string CalidadSenal(int rssi) => rssi >= -70 ? "buena" : rssi >= -80 ? "regular" : "débil";

    public static string FormatoVelocidad(ulong bps) => bps switch
    {
        0 => "-",
        >= 1_000_000_000 => string.Format(CultureInfo.CurrentCulture, "{0:0.#} Gbit/s", bps / 1e9),
        _ => string.Format(CultureInfo.CurrentCulture, "{0:0.#} Mbit/s", bps / 1e6),
    };
}

/// <summary>Lee las tarjetas físicas y ejecuta las acciones sobre ellas.</summary>
public static class Tarjetas
{
    private const string EspacioRed = @"root\StandardCimv2";
    private static readonly ConcurrentDictionary<Guid, string?> nombresRed = new();

    private sealed record IpInfo(string? IPv4, bool Automatica, bool Valida, string? Puerta, IReadOnlyList<string> Dns)
    {
        public static readonly IpInfo Vacia = new(null, false, false, null, []);
    }

    private static readonly ConcurrentDictionary<string, (int Cantidad, DateTimeOffset? Ultimo)> erroresDriver = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Lee las tarjetas físicas (Wi-Fi y Ethernet). Es síncrono: llámalo con Task.Run.
    /// Con <paramref name="completa"/> pregunta además el nombre de la red Wi-Fi (necesita el permiso
    /// de Ubicación y enciende su icono) y cuenta los errores del driver; si no, usa lo último leído.
    /// </summary>
    public static List<Tarjeta> Leer(bool completa)
    {
        var drivers = LeerDrivers();
        var interfaces = new Dictionary<Guid, NetworkInterface>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            if (Guid.TryParse(ni.Id, out var g)) interfaces.TryAdd(g, ni);
        var salida = GuidDeSalida(interfaces);

        var lista = new List<Tarjeta>();
        using var buscador = new ManagementObjectSearcher(EspacioRed,
            "SELECT InterfaceDescription, InterfaceGuid, State, MediaConnectState, Speed, NdisPhysicalMedium, PnPDeviceID, " +
            "DriverVersionString, DriverDate, DriverProvider " +
            "FROM MSFT_NetAdapter WHERE HardwareInterface = TRUE AND Virtual = FALSE");
        using var resultados = buscador.Get();
        foreach (ManagementObject mo in resultados)
        {
            using (mo)
            {
                if (mo["InterfaceGuid"] is not string texto || !Guid.TryParse(texto, out var guid)) continue;
                uint medio = Convert.ToUInt32(mo["NdisPhysicalMedium"] ?? 0u);
                bool esWifi = medio is 1 or 9;          // 9 = 802.11 nativo
                if (!esWifi && medio != 14) continue;   // 14 = 802.3 (Ethernet)

                uint estado = Convert.ToUInt32(mo["State"] ?? 0u);                 // 3 = desactivada
                uint enlace = Convert.ToUInt32(mo["MediaConnectState"] ?? 0u);     // 1 = conectada
                var est = estado == 3 ? EstadoTarjeta.Desactivada
                    : enlace == 1 ? EstadoTarjeta.Conectada : EstadoTarjeta.SinConexion;
                string pnp = mo["PnPDeviceID"] as string ?? "";
                var (codigo, servicio) = drivers.GetValueOrDefault(pnp, (0u, ""));
                interfaces.TryGetValue(guid, out var ni);
                var ip = est == EstadoTarjeta.Conectada ? LeerIp(ni) : IpInfo.Vacia;

                int? pct = null, rssi = null;
                string? banda = null, red = null;
                if (esWifi && est == EstadoTarjeta.Conectada)
                {
                    (pct, rssi, banda) = LeerSenal(guid);
                    if (completa) nombresRed[guid] = NombreRed(guid);
                    nombresRed.TryGetValue(guid, out red);
                }

                var instalacion = Dispositivo.FechaInstalacion(pnp);
                if (completa && servicio != "")
                {
                    var periodo = Tarjeta.VentanaErrores;
                    if (instalacion is DateTime i && DateTime.Now - i < periodo) periodo = DateTime.Now - i;
                    erroresDriver[servicio] = EventosWindows.ErroresDriver(servicio, periodo);
                }
                bool contados = erroresDriver.TryGetValue(servicio, out var errores);
                DateTime? fechaDriver = DateTime.TryParseExact(mo["DriverDate"] as string, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var fd) ? fd : null;

                lista.Add(new Tarjeta
                {
                    Guid = guid,
                    Descripcion = mo["InterfaceDescription"] as string ?? "",
                    EsWifi = esWifi,
                    Estado = est,
                    VelocidadBps = est == EstadoTarjeta.Conectada ? Convert.ToUInt64(mo["Speed"] ?? 0ul) : 0,
                    CodigoDriver = codigo,
                    ServicioDriver = servicio,
                    VersionDriver = mo["DriverVersionString"] as string,
                    FechaDriver = fechaDriver,
                    FabricanteDriver = mo["DriverProvider"] as string,
                    InstalacionDriver = instalacion,
                    ErroresDriver = contados ? errores.Cantidad : null,
                    UltimoErrorDriver = contados ? errores.Ultimo : null,
                    IPv4 = ip.IPv4,
                    IpAutomatica = ip.Automatica,
                    IpValida = ip.Valida,
                    Puerta = ip.Puerta,
                    Dns = ip.Dns,
                    SenalPct = pct,
                    Rssi = rssi,
                    Banda = banda,
                    Red = red,
                    EsSalida = salida == guid,
                });
            }
        }
        return [.. lista.OrderByDescending(t => t.EsWifi)];
    }

    /// <summary>Texto del aviso que acompaña a la confirmación de Desactivar o Reiniciar.</summary>
    public static string AvisoConexion(IReadOnlyList<Tarjeta> todas, Tarjeta t, Accion accion)
    {
        var otra = todas.FirstOrDefault(x => x.Guid != t.Guid && x.TieneConexion);
        if (otra is not null) return $"Internet seguirá funcionando por la {otra.Titulo}.";
        if (t.TieneConexion)
            return accion == Accion.Desactivar
                ? "Es tu única conexión a Internet: te quedarás sin Internet hasta que pulses Activar."
                : "Es tu única conexión a Internet: te quedarás sin Internet unos segundos.";
        return "Ahora mismo no tienes conexión por ninguna tarjeta.";
    }

    /// <summary>
    /// Ejecuta la acción y espera a que la tarjeta quede como debe. Necesita administrador.
    /// Es síncrono y puede tardar hasta un minuto: llámalo con Task.Run.
    /// </summary>
    public static ResultadoAccion Ejecutar(Guid guid, Accion accion, Action<string> progreso)
    {
        var reloj = Stopwatch.StartNew();
        if (accion == Accion.Reparar) return Reparar(guid, reloj, progreso);
        string metodo = accion switch { Accion.Desactivar => "Disable", Accion.Activar => "Enable", _ => "Restart" };
        progreso(accion switch { Accion.Desactivar => "desactivando…", Accion.Activar => "activando…", _ => "reiniciando…" });
        uint codigo;
        try
        {
            codigo = Invocar(guid, metodo);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            return new(false, "hace falta abrir RedFix como administrador.", reloj.Elapsed);
        }
        catch (ManagementException ex)
        {
            return new(false, $"Windows rechazó la orden ({ex.ErrorCode}).", reloj.Elapsed);
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "hace falta abrir RedFix como administrador.", reloj.Elapsed);
        }
        if (codigo != 0) return new(false, $"Windows devolvió el código {codigo}.", reloj.Elapsed);

        if (accion == Accion.Desactivar)
        {
            var off = Esperar(guid, t => t?.Estado == EstadoTarjeta.Desactivada, reloj, TimeSpan.FromSeconds(20));
            return off is not null
                ? new(true, "desactivada.", reloj.Elapsed)
                : new(false, "Windows aceptó la orden, pero la tarjeta sigue activa después de 20 s.", reloj.Elapsed);
        }

        // Tras Restart, la lectura puede mostrar aún el estado de antes: primero esperamos a verla caer.
        if (accion == Accion.Reiniciar)
            Esperar(guid, t => t is null || t.Estado != EstadoTarjeta.Conectada, reloj, TimeSpan.FromSeconds(8));

        progreso("esperando a que se conecte…");
        var enlace = Esperar(guid, t => t?.Estado == EstadoTarjeta.Conectada, reloj, TimeSpan.FromSeconds(25));
        if (enlace is null)
        {
            var ahora = LeerUna(guid);
            if (ahora?.Estado == EstadoTarjeta.SinConexion)
                return new(true, ahora.EsWifi
                    ? "la tarjeta funciona, pero no se conectó a ninguna red."
                    : "la tarjeta funciona, pero no hay cable conectado.", reloj.Elapsed);
            return new(false, "la tarjeta no volvió en 25 s. Si sigue así, reinicia el PC.", reloj.Elapsed);
        }

        progreso("esperando la IP del router…");
        var lista = Esperar(guid, t => t?.TieneConexion == true, reloj, TimeSpan.FromSeconds(60));
        return lista is not null
            ? new(true, $"lista, conectada con la IP {lista.IPv4}.", reloj.Elapsed)
            : new(false, "se conectó, pero no recibió una IP válida del router en 60 s.", reloj.Elapsed);
    }

    /// <summary>
    /// Arreglo suave, sin desactivar la tarjeta: vacía la caché de DNS de Windows y, si la IP es automática,
    /// pide al router que la renueve (normalmente no corta la conexión).
    /// </summary>
    private static ResultadoAccion Reparar(Guid guid, Stopwatch reloj, Action<string> progreso)
    {
        progreso("vaciando la caché de DNS…");
        bool dns = VaciarCacheDns();
        string hechoDns = dns ? "caché de DNS vaciada" : "no se pudo vaciar la caché de DNS";

        var t = LeerUna(guid);
        if (t?.Estado != EstadoTarjeta.Conectada)
            return new(false, $"{hechoDns}; la tarjeta no está conectada, así que no se renueva la IP. Prueba Reiniciar.", reloj.Elapsed);

        using var config = BuscarConfiguracion(guid);
        if (config is null) return new(false, $"{hechoDns}; no se encontró la configuración IP de la tarjeta.", reloj.Elapsed);
        if (config["DHCPEnabled"] is not true)
            return new(dns, $"{hechoDns}. Tu IP es manual, así que no se renueva.", reloj.Elapsed);

        progreso("pidiendo una IP nueva al router…");
        uint codigo;
        try
        {
            using var salida = config.InvokeMethod("RenewDHCPLease", null, null);
            codigo = Convert.ToUInt32(salida?["ReturnValue"] ?? 0u);
        }
        catch (ManagementException ex)
        {
            return new(false, $"{hechoDns}; Windows rechazó renovar la IP ({ex.ErrorCode}).", reloj.Elapsed);
        }
        if (codigo != 0)
            return new(false, $"{hechoDns}, pero el router no renovó la IP (código {codigo}). Prueba Reiniciar y, si sigue igual, reinicia el router.", reloj.Elapsed);

        var lista = Esperar(guid, x => x?.TieneConexion == true, reloj, TimeSpan.FromSeconds(30));
        return lista is not null
            ? new(dns, $"{hechoDns} e IP renovada: {lista.IPv4}.", reloj.Elapsed)
            : new(false, $"{hechoDns}, pero no llegó una IP válida en 30 s. Prueba Reiniciar.", reloj.Elapsed);
    }

    private static bool VaciarCacheDns()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            });
            if (p is null) return false;
            p.StandardOutput.ReadToEnd();
            return p.WaitForExit(10_000) && p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static ManagementObject? BuscarConfiguracion(Guid guid)
    {
        using var buscador = new ManagementObjectSearcher(@"root\cimv2",
            "SELECT Index, SettingID, DHCPEnabled FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = TRUE");
        using var resultados = buscador.Get();
        foreach (ManagementObject mo in resultados)
        {
            if (mo["SettingID"] is string id && Guid.TryParse(id, out var g) && g == guid) return mo;
            mo.Dispose();
        }
        return null;
    }

    private static Tarjeta? LeerUna(Guid guid) => Leer(false).FirstOrDefault(t => t.Guid == guid);

    /// <summary>Lee la tarjeta cada segundo hasta que se cumple la condición o se llega al límite (contado desde el inicio).</summary>
    private static Tarjeta? Esperar(Guid guid, Func<Tarjeta?, bool> condicion, Stopwatch reloj, TimeSpan limite)
    {
        while (true)
        {
            var t = LeerUna(guid);
            if (condicion(t)) return t ?? new Tarjeta { Guid = guid, Descripcion = "", EsWifi = false, Estado = EstadoTarjeta.SinConexion };
            if (reloj.Elapsed >= limite) return null;
            Thread.Sleep(1000);
        }
    }

    private static uint Invocar(Guid guid, string metodo)
    {
        using var buscador = new ManagementObjectSearcher(EspacioRed,
            "SELECT * FROM MSFT_NetAdapter WHERE HardwareInterface = TRUE AND Virtual = FALSE");
        using var resultados = buscador.Get();
        foreach (ManagementObject mo in resultados)
        {
            using (mo)
            {
                if (mo["InterfaceGuid"] is string g && Guid.TryParse(g, out var id) && id == guid)
                {
                    using var salida = mo.InvokeMethod(metodo, null, null);
                    return Convert.ToUInt32(salida?["ReturnValue"] ?? 0u);
                }
            }
        }
        throw new InvalidOperationException("No se encontró la tarjeta.");
    }

    private static Dictionary<string, (uint Codigo, string Servicio)> LeerDrivers()
    {
        var d = new Dictionary<string, (uint, string)>(StringComparer.OrdinalIgnoreCase);
        using var buscador = new ManagementObjectSearcher(@"root\cimv2",
            "SELECT PNPDeviceID, ConfigManagerErrorCode, Service FROM Win32_PnPEntity WHERE PNPClass = 'Net'");
        using var resultados = buscador.Get();
        foreach (ManagementObject mo in resultados)
        {
            using (mo)
            {
                if (mo["PNPDeviceID"] is string id)
                    d[id] = (Convert.ToUInt32(mo["ConfigManagerErrorCode"] ?? 0u), mo["Service"] as string ?? "");
            }
        }
        return d;
    }

    private static IpInfo LeerIp(NetworkInterface? ni)
    {
        if (ni is null) return IpInfo.Vacia;
        var p = ni.GetIPProperties();
        var ipv4 = p.UnicastAddresses
            .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
            .OrderByDescending(u => u.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred)
            .ThenBy(u => EsApipa(u.Address))
            .FirstOrDefault();
        var puerta = p.GatewayAddresses.Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        var dns = p.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.ToString()).Take(2).ToList();
        bool valida = ipv4 is not null && !EsApipa(ipv4.Address)
            && ipv4.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred;
        return new(ipv4?.Address.ToString(), ipv4?.PrefixOrigin == PrefixOrigin.Dhcp, valida, puerta?.ToString(), dns);
    }

    private static bool EsApipa(IPAddress a) => a.GetAddressBytes() is [169, 254, ..];

    /// <summary>La tarjeta por la que Windows sale hacia 1.1.1.1 (no envía nada).</summary>
    private static Guid? GuidDeSalida(Dictionary<Guid, NetworkInterface> interfaces)
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(IPAddress.Parse("1.1.1.1"), 53);
            var local = ((IPEndPoint)s.LocalEndPoint!).Address;
            foreach (var (guid, ni) in interfaces)
                if (ni.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(local))) return guid;
        }
        catch (SocketException) { }
        return null;
    }

    private static (int? Pct, int? Rssi, string? Banda) LeerSenal(Guid guid)
    {
        try
        {
            var (resultado, calidad) = NativeWifi.GetRealtimeConnectionQuality(guid);
            if (resultado == ActionResult.Success && calidad is not null && calidad.Links.Count > 0)
            {
                var l = calidad.Links[0];
                return (calidad.LinkQuality, l.Rssi, Banda(l.Frequency));
            }
        }
        catch (Exception) { } // Versiones de Windows sin esta consulta
        return (null, null, null);
    }

    private static string? Banda(int frecuencia)
    {
        int mhz = frecuencia > 100_000 ? frecuencia / 1000 : frecuencia; // la documentación dice kHz; llega en MHz
        return mhz switch
        {
            >= 2400 and < 2500 => "2,4 GHz",
            >= 4900 and <= 5925 => "5 GHz",
            > 5925 and < 7200 => "6 GHz",
            _ => null,
        };
    }

    private static string? NombreRed(Guid guid)
    {
        try
        {
            var (resultado, conexion) = NativeWifi.GetCurrentConnection(guid);
            if (resultado == ActionResult.Success && conexion is not null)
            {
                var nombre = conexion.Ssid?.ToString();
                return string.IsNullOrWhiteSpace(nombre) ? null : nombre;
            }
        }
        catch (Exception) { } // Sin permiso de Ubicación: UnauthorizedAccessException
        return null;
    }
}
