using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace RedFix;

/// <summary>Colores por nivel ("ok", "aviso", "error", "neutro"), legibles en modo claro y oscuro.</summary>
public static class Colores
{
    private static SolidColorBrush Brocha(byte a, byte r, byte g, byte b)
    {
        var brocha = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brocha.Freeze();
        return brocha;
    }

    private static readonly SolidColorBrush FondoOk = Brocha(0x38, 0x2D, 0xA4, 0x4E);
    private static readonly SolidColorBrush FondoAviso = Brocha(0x44, 0xD2, 0x99, 0x22);
    private static readonly SolidColorBrush FondoError = Brocha(0x44, 0xE5, 0x53, 0x4B);
    private static readonly SolidColorBrush FondoNeutro = Brocha(0x26, 0x80, 0x80, 0x80);
    private static readonly SolidColorBrush TextoOk = Brocha(0xFF, 0x2D, 0xA4, 0x4E);
    private static readonly SolidColorBrush TextoAviso = Brocha(0xFF, 0xC6, 0x90, 0x26);
    private static readonly SolidColorBrush TextoError = Brocha(0xFF, 0xE5, 0x53, 0x4B);
    private static readonly SolidColorBrush TextoNeutro = Brocha(0xFF, 0x8C, 0x8C, 0x8C);

    public static Brush Fondo(string? nivel) => nivel switch
    {
        "ok" => FondoOk, "aviso" => FondoAviso, "error" => FondoError, _ => FondoNeutro,
    };

    public static Brush Texto(string? nivel) => nivel switch
    {
        "ok" => TextoOk, "aviso" => TextoAviso, "error" => TextoError, _ => TextoNeutro,
    };
}

/// <summary>Convierte un nivel en color; con ConverterParameter="fondo" devuelve el color de fondo.</summary>
public sealed class NivelAColor : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        parameter as string == "fondo" ? Colores.Fondo(value as string) : Colores.Texto(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
