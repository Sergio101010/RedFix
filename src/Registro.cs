using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace RedFix;

/// <summary>Una entrada del registro propio, tal como se guarda en registro.jsonl.</summary>
public sealed record Entrada(DateTimeOffset Fecha, string Tipo, string? Tarjeta, string Resultado, string Texto, long? DuracionMs);

/// <summary>
/// Una línea de la vista del registro: de la app o de Windows. Menor = evento rutinario
/// (una tarjeta que vuelve a estar disponible, o lo que pasa al suspender y reanudar el PC).
/// </summary>
public sealed record Linea(DateTimeOffset Fecha, string Fuente, string Nivel, string Texto, int Veces = 1, bool Menor = false)
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-CO");

    public string Cuando
    {
        get
        {
            var f = Fecha.LocalDateTime;
            if (f.Date == DateTime.Today) return "Hoy " + f.ToString("HH:mm", Es);
            if (f.Date == DateTime.Today.AddDays(-1)) return "Ayer " + f.ToString("HH:mm", Es);
            return f.ToString("d MMM HH:mm", Es);
        }
    }

    public string FechaCompleta => Fecha.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string TextoMostrado => Veces > 1 ? $"{Texto}  ×{Veces}" : Texto;
    public string Marca => Nivel switch { "ok" => "✓", "aviso" => "!", "error" => "✕", _ => "•" };
}

public static class Registro
{
    /// <summary>Carpeta del registro: %LOCALAPPDATA%\RedFix.</summary>
    public static string Carpeta { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RedFix");

    private static string Archivo => Path.Combine(Carpeta, "registro.jsonl");
    private static readonly object cerrojo = new();
    private static readonly JsonSerializerOptions opciones = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // las tildes se guardan tal cual
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Añade una entrada al final del archivo y la fuerza a disco.</summary>
    public static void Anotar(Entrada e)
    {
        lock (cerrojo)
        {
            Directory.CreateDirectory(Carpeta);
            byte[] linea = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(e, opciones) + "\n");
            using var fs = new FileStream(Archivo, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(linea);
            fs.Flush(true);
        }
    }

    /// <summary>Lee todas las entradas; salta las líneas que no se puedan leer (p. ej. si la app se cerró escribiendo).</summary>
    public static List<Entrada> Leer()
    {
        var lista = new List<Entrada>();
        lock (cerrojo)
        {
            if (!File.Exists(Archivo)) return lista;
            foreach (var linea in File.ReadLines(Archivo, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(linea)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<Entrada>(linea, opciones) is { } e) lista.Add(e);
                }
                catch (JsonException) { }
            }
        }
        return lista;
    }

    /// <summary>Conserva solo los últimos <paramref name="dias"/> días.</summary>
    public static void Recortar(int dias = 90)
    {
        var limite = DateTimeOffset.Now.AddDays(-dias);
        var todas = Leer();
        var quedan = todas.Where(e => e.Fecha >= limite).ToList();
        if (quedan.Count == todas.Count) return;
        lock (cerrojo)
        {
            string temporal = Archivo + ".tmp";
            File.WriteAllLines(temporal, quedan.Select(e => JsonSerializer.Serialize(e, opciones)), new UTF8Encoding(false));
            File.Move(temporal, Archivo, overwrite: true);
        }
    }

    /// <summary>
    /// Registro propio y eventos de Windows, juntos y del más reciente al más antiguo.
    /// Sin periodo, todo el registro propio y los eventos de Windows de 7 días. Sin <paramref name="menores"/>,
    /// quita los eventos rutinarios de Windows.
    /// </summary>
    public static List<Linea> Historial(IReadOnlyList<Tarjeta> tarjetas, TimeSpan? periodo, bool menores)
    {
        var desde = periodo is { } p ? DateTimeOffset.Now - p : DateTimeOffset.MinValue;
        var deWindows = EventosWindows.Leer(tarjetas, periodo is { } q && q < TimeSpan.FromDays(7) ? q : TimeSpan.FromDays(7))
            .Where(l => menores || !l.Menor);
        var deApp = Leer().Where(e => e.Fecha >= desde).Select(e => new Linea(e.Fecha, "App", e.Resultado, e.Texto));
        return Agrupar(deApp.Concat(deWindows).OrderByDescending(l => l.Fecha));
    }

    /// <summary>Junta en una línea «×N» las líneas iguales que se repiten con menos de 2 minutos entre sí.</summary>
    private static List<Linea> Agrupar(IEnumerable<Linea> ordenadas)
    {
        var lista = new List<Linea>();
        DateTimeOffset ultimaVez = default;
        foreach (var l in ordenadas)
        {
            if (lista.Count > 0 && lista[^1] is var previa
                && previa.Fuente == l.Fuente && previa.Texto == l.Texto && ultimaVez - l.Fecha < TimeSpan.FromMinutes(2))
            {
                lista[^1] = previa with { Veces = previa.Veces + 1 };
            }
            else lista.Add(l);
            ultimaVez = l.Fecha;
        }
        return lista;
    }

    /// <summary>CSV para Excel: separador de listas de Windows, UTF-8 con BOM y fechas yyyy-MM-dd HH:mm:ss.</summary>
    public static void ExportarCsv(string ruta, IEnumerable<Linea> lineas)
    {
        string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(sep, "Fecha", "Origen", "Nivel", "Texto", "Veces"));
        foreach (var l in lineas)
            sb.AppendLine(string.Join(sep, l.FechaCompleta, l.Fuente, l.Nivel, Campo(l.Texto), l.Veces.ToString(CultureInfo.InvariantCulture)));
        File.WriteAllText(ruta, sb.ToString(), new UTF8Encoding(true));

        string Campo(string s) =>
            s.Contains(sep) || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}
