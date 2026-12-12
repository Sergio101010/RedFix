using System.IO;

namespace RedFix;

/// <summary>Acceso directo a RedFix en el menú Inicio del usuario.</summary>
public static class AccesoDirecto
{
    public static string RutaMenuInicio =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "RedFix.lnk");

    /// <summary>Solo tiene sentido ofrecerlo desde el exe publicado, no desde una compilación de depuración.</summary>
    public static bool ConvieneOfrecer(string? exe) =>
        exe is not null && !File.Exists(RutaMenuInicio)
        && !exe.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
        && !exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase);

    /// <summary>Crea (o reemplaza) un acceso directo .lnk que apunta a <paramref name="exe"/>.</summary>
    public static void Crear(string ruta, string exe)
    {
        var tipo = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host no está disponible.");
        dynamic shell = Activator.CreateInstance(tipo)!;
        try
        {
            dynamic acceso = shell.CreateShortcut(ruta);
            acceso.TargetPath = exe;
            acceso.WorkingDirectory = Path.GetDirectoryName(exe);
            acceso.Description = "RedFix: diagnóstico de tus tarjetas de red";
            acceso.IconLocation = exe + ",0";
            acceso.Save();
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
