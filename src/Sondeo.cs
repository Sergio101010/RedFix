using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace RedFix;

/// <summary>
/// Pings, DNS, web y TCP que pueden salir por una tarjeta concreta. Con <c>origen</c> (la IP de la tarjeta)
/// Windows envía el tráfico por la tarjeta que tiene esa IP, aunque no sea la que usa normalmente.
/// Sin origen, todo va por la ruta normal de Windows.
/// </summary>
public static partial class Sondeo
{
    // ---------- Ping ----------

    public static Task<long?> PingAsync(IPAddress destino, IPAddress? origen, int esperaMs, CancellationToken ct) =>
        ct.IsCancellationRequested ? Task.FromResult<long?>(null) : Task.Run(() => Ping(destino, origen, esperaMs), CancellationToken.None);

    private static long? Ping(IPAddress destino, IPAddress? origen, int esperaMs)
    {
        nint icmp = IcmpCreateFile();
        if (icmp == -1) return null;
        const int tamano = 256; // respuesta + 32 bytes de datos + margen
        nint respuesta = Marshal.AllocHGlobal(tamano);
        try
        {
            byte[] datos = new byte[32];
            uint n = IcmpSendEcho2Ex(icmp, 0, 0, 0, Ipv4(origen ?? IPAddress.Any), Ipv4(destino),
                datos, (ushort)datos.Length, 0, respuesta, tamano, (uint)esperaMs);
            if (n == 0) return null;
            // ICMP_ECHO_REPLY: Address (0), Status (4), RoundTripTime (8)
            return Marshal.ReadInt32(respuesta, 4) == 0 ? (uint)Marshal.ReadInt32(respuesta, 8) : null;
        }
        finally
        {
            Marshal.FreeHGlobal(respuesta);
            IcmpCloseHandle(icmp);
        }
    }

    private static uint Ipv4(IPAddress ip) => BitConverter.ToUInt32(ip.GetAddressBytes(), 0);

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
    private static partial nint IcmpCreateFile();

    [LibraryImport("iphlpapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IcmpCloseHandle(nint icmp);

    [LibraryImport("iphlpapi.dll", SetLastError = true)]
    private static partial uint IcmpSendEcho2Ex(nint icmp, nint evento, nint apc, nint contexto, uint origen, uint destino,
        byte[] datos, ushort tamanoDatos, nint opciones, nint respuesta, uint tamanoRespuesta, uint esperaMs);

    // ---------- DNS ----------

    private const string NombrePrueba = "dns.msftncsi.com";
    public const string IpEsperada = "131.107.255.255";

    /// <summary>
    /// Resuelve el nombre de prueba. Sin origen usa el resolvedor de Windows (lo mismo que ven tus programas);
    /// con origen pregunta directamente al DNS de la tarjeta, saliendo por ella.
    /// </summary>
    public static async Task<(bool Ok, bool Esperada, long? Ms)> DnsAsync(IPAddress? origen, string? servidor, CancellationToken ct)
    {
        var reloj = Stopwatch.StartNew();
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            IEnumerable<IPAddress> ips;
            if (origen is null)
                ips = await Dns.GetHostAddressesAsync(NombrePrueba, AddressFamily.InterNetwork, limite.Token);
            else if (servidor is not null && IPAddress.TryParse(servidor, out var dns))
                ips = await ConsultaA(NombrePrueba, dns, origen, limite.Token);
            else
                return (false, false, null);
            var lista = ips.ToList();
            return lista.Count == 0 ? (false, false, null)
                : (true, lista.Any(a => a.ToString() == IpEsperada), reloj.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or IndexOutOfRangeException)
        {
            return (false, false, null);
        }
    }

    /// <summary>Consulta DNS tipo A por UDP, enviada desde <paramref name="origen"/>.</summary>
    private static async Task<List<IPAddress>> ConsultaA(string nombre, IPAddress servidor, IPAddress origen, CancellationToken ct)
    {
        ushort id = (ushort)Random.Shared.Next(ushort.MaxValue);
        var pregunta = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var parte in nombre.Split('.'))
        {
            pregunta.Add((byte)parte.Length);
            pregunta.AddRange(System.Text.Encoding.ASCII.GetBytes(parte));
        }
        pregunta.AddRange([0, 0, 1, 0, 1]); // fin del nombre, tipo A, clase IN

        using var udp = new UdpClient(new IPEndPoint(origen, 0));
        await udp.SendAsync(pregunta.ToArray(), new IPEndPoint(servidor, 53), ct);
        var r = (await udp.ReceiveAsync(ct)).Buffer;
        if (r.Length < 12 || r[0] != (byte)(id >> 8) || r[1] != (byte)id || (r[3] & 0x0F) != 0) return [];

        int respuestas = r[6] << 8 | r[7];
        int i = pregunta.Count; // la respuesta repite la pregunta
        var ips = new List<IPAddress>();
        for (int k = 0; k < respuestas && i < r.Length; k++)
        {
            i = SaltarNombre(r, i);
            int tipo = r[i] << 8 | r[i + 1];
            int largo = r[i + 8] << 8 | r[i + 9];
            i += 10;
            if (tipo == 1 && largo == 4) ips.Add(new IPAddress(r.AsSpan(i, 4)));
            i += largo;
        }
        return ips;
    }

    private static int SaltarNombre(byte[] r, int i)
    {
        while (r[i] != 0)
        {
            if ((r[i] & 0xC0) == 0xC0) return i + 2; // puntero de compresión
            i += r[i] + 1;
        }
        return i + 1;
    }

    // ---------- Web y TCP ----------

    public static async Task<(int? Estado, bool Texto, long? Ms)> WebAsync(IPAddress? origen, CancellationToken ct)
    {
        var reloj = Stopwatch.StartNew();
        var manejador = new SocketsHttpHandler { AllowAutoRedirect = false };
        if (origen is not null)
        {
            manejador.UseProxy = false;
            manejador.ConnectCallback = async (c, token) =>
            {
                var ips = await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host, AddressFamily.InterNetwork, token);
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    s.Bind(new IPEndPoint(origen, 0));
                    await s.ConnectAsync(ips, c.DnsEndPoint.Port, token);
                    return new NetworkStream(s, ownsSocket: true);
                }
                catch
                {
                    s.Dispose();
                    throw;
                }
            };
        }
        try
        {
            using var cliente = new HttpClient(manejador) { Timeout = TimeSpan.FromSeconds(6) };
            using var r = await cliente.GetAsync("http://www.msftconnecttest.com/connecttest.txt", ct);
            string cuerpo = await r.Content.ReadAsStringAsync(ct);
            return ((int)r.StatusCode, cuerpo.Trim() == "Microsoft Connect Test", reloj.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or SocketException)
        {
            return (null, false, null);
        }
    }

    public static async Task<bool> TcpAsync(IPAddress destino, int puerto, IPAddress? origen)
    {
        try
        {
            using var limite = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            if (origen is not null) s.Bind(new IPEndPoint(origen, 0));
            await s.ConnectAsync(destino, puerto, limite.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>La IP desde la que hay que probar <paramref name="t"/>: null si es la tarjeta que Windows usa de todos modos.</summary>
    public static IPAddress? OrigenPara(Tarjeta t) =>
        !t.EsSalida && t.IpValida && IPAddress.TryParse(t.IPv4, out var ip) ? ip : null;
}
