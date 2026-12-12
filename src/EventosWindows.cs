using System.Diagnostics.Eventing.Reader;
using System.Text;

namespace RedFix;

/// <summary>Lee lo que Windows anotó sobre la red y lo explica con frases propias.</summary>
public static class EventosWindows
{
    private const string Wlan = "Microsoft-Windows-WLAN-AutoConfig";
    private const string Wcm = "Microsoft-Windows-Wcmsvc";
    private const string Ndis = "Microsoft-Windows-NDIS";
    private const string Energia = "Microsoft-Windows-Kernel-Power";

    /// <summary>Eventos de red del periodo indicado. Es síncrono: llámalo con Task.Run.</summary>
    public static List<Linea> Leer(IReadOnlyList<Tarjeta> tarjetas, TimeSpan periodo)
    {
        var porGuid = tarjetas.ToDictionary(t => t.Guid);
        var porServicio = tarjetas.Where(t => Seguro(t.ServicioDriver))
            .GroupBy(t => t.ServicioDriver, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        string tiempo = $"TimeCreated[timediff(@SystemTime) &lt;= {(long)periodo.TotalMilliseconds}]";
        var xml = new StringBuilder("<QueryList><Query Id=\"0\">");
        void Select(string canal, string condicion) =>
            xml.Append($"<Select Path=\"{canal}\">*[System[{condicion} and {tiempo}]]</Select>");
        Select($"{Wlan}/Operational", "(EventID=8001 or EventID=8003)");
        Select($"{Wcm}/Operational", "(EventID=1009 or EventID=1010)");
        Select("System", $"Provider[@Name='{Ndis}'] and EventID=10317");
        Select("System", $"Provider[@Name='{Energia}'] and (EventID=42 or EventID=107)");
        foreach (var servicio in porServicio.Keys)
            Select("System", $"Provider[@Name='{servicio}'] and (Level=1 or Level=2 or Level=3)");
        xml.Append("</Query></QueryList>");

        var lista = new List<Linea>();
        var consulta = new EventLogQuery(null, PathType.LogName, xml.ToString()) { TolerateQueryErrors = true };
        var campos = new EventLogPropertySelector([
            "Event/EventData/Data[@Name='InterfaceGuid']",
            "Event/EventData/Data[@Name='Reason']",
        ]);
        using var lector = new EventLogReader(consulta);
        EventRecord? r;
        while ((r = lector.ReadEvent()) is not null)
        {
            using (r)
            {
                var valores = ((EventLogRecord)r).GetPropertyValues(campos);
                Guid? guid = Guid.TryParse(valores[0]?.ToString(), out var g) ? g : null;
                var (nivel, texto) = Traducir(r.ProviderName, r.Id, r.Level, guid, valores[1] as string, porGuid, porServicio);
                if (texto is null) continue;
                var fecha = r.TimeCreated is DateTime d ? new DateTimeOffset(d) : DateTimeOffset.Now;
                // «Tarjeta disponible» (1009) aparece tras cada arranque o reanudación: es rutinario.
                lista.Add(new Linea(fecha, "Windows", nivel, texto) { Menor = r.ProviderName == Wcm && r.Id == 1009 });
            }
        }
        MarcarSuspensiones(lista);
        return lista;
    }

    private const string Suspension = "El PC entró en suspensión";
    private const string Reanudacion = "El PC volvió de la suspensión";

    /// <summary>
    /// Desconexiones y tarjetas que se retiran o vuelven hasta 3 minutos antes de suspender o después
    /// de reanudar son lo normal al dormir el PC: se marcan como menores. Los errores nunca.
    /// </summary>
    private static void MarcarSuspensiones(List<Linea> lista)
    {
        var dormir = lista.Where(l => l.Texto == Suspension).Select(l => l.Fecha).ToList();
        var despertar = lista.Where(l => l.Texto == Reanudacion).Select(l => l.Fecha).ToList();
        var margen = TimeSpan.FromMinutes(3);
        for (int i = 0; i < lista.Count; i++)
        {
            var l = lista[i];
            if (l.Nivel == "error" || l.Menor || l.Texto is Suspension or Reanudacion) continue;
            bool cerca = dormir.Any(d => l.Fecha <= d && d - l.Fecha <= margen)
                || despertar.Any(d => l.Fecha >= d && l.Fecha - d <= margen);
            if (cerca) lista[i] = l with { Menor = true };
        }
    }

    /// <summary>Errores y avisos que el driver de una tarjeta anotó en el periodo.</summary>
    public static int ContarErroresDriver(string servicio, TimeSpan periodo) => ErroresDriver(servicio, periodo).Cantidad;

    /// <summary>Cuántos errores y avisos anotó el driver en el periodo, y cuándo fue el último.</summary>
    public static (int Cantidad, DateTimeOffset? Ultimo) ErroresDriver(string servicio, TimeSpan periodo)
    {
        if (!Seguro(servicio) || periodo <= TimeSpan.Zero) return (0, null);
        var consulta = new EventLogQuery("System", PathType.LogName,
            $"*[System[Provider[@Name='{servicio}'] and (Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= {(long)periodo.TotalMilliseconds}]]]")
        { TolerateQueryErrors = true, ReverseDirection = true };
        int n = 0;
        DateTimeOffset? ultimo = null;
        using var lector = new EventLogReader(consulta);
        EventRecord? r;
        while ((r = lector.ReadEvent()) is not null)
        {
            using (r)
            {
                if (n++ == 0 && r.TimeCreated is DateTime d) ultimo = new DateTimeOffset(d);
            }
        }
        return (n, ultimo);
    }

    private static (string Nivel, string? Texto) Traducir(
        string proveedor, int id, byte? nivel, Guid? guid, string? razon,
        Dictionary<Guid, Tarjeta> porGuid, Dictionary<string, Tarjeta> porServicio)
    {
        switch (proveedor, id)
        {
            case (Wlan, 8001): return ("info", "Wi-Fi conectado");
            case (Wlan, 8003):
                return ("aviso", string.IsNullOrWhiteSpace(razon) ? "Wi-Fi desconectado"
                    : $"Wi-Fi desconectado: {char.ToLower(razon[0])}{razon[1..].TrimEnd('.', ' ')}");
            case (Wcm, 1009) when guid is { } g1 && porGuid.TryGetValue(g1, out var t1):
                return ("info", $"{t1.Titulo}: tarjeta disponible (activada o reiniciada)");
            case (Wcm, 1010) when guid is { } g2 && porGuid.TryGetValue(g2, out var t2):
                return ("aviso", $"{t2.Titulo}: tarjeta retirada (desactivada o el driver se reinició)");
            case (Ndis, 10317): return ("error", "Error interno de una tarjeta de red (NDIS 10317)");
            case (Energia, 42): return ("info", Suspension);
            case (Energia, 107): return ("info", Reanudacion);
        }
        if (porServicio.TryGetValue(proveedor, out var t))
            return nivel is <= 2
                ? ("error", $"El driver de la {t.Titulo} anotó un error (evento {id})")
                : ("aviso", $"El driver de la {t.Titulo} anotó un aviso (evento {id})");
        return ("info", null);
    }

    /// <summary>Solo letras, números y guiones: el nombre va dentro de una consulta XPath.</summary>
    private static bool Seguro(string s) => s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
