using System.Runtime.InteropServices;

namespace RedFix;

/// <summary>Propiedades del dispositivo que WMI no da, leídas con la API de configuración de Windows (cfgmgr32).</summary>
public static partial class Dispositivo
{
    // DEVPKEY_Device_InstallDate: la última vez que Windows instaló el dispositivo (cambia al actualizar el driver).
    private static readonly Guid Fechas = new("83da6326-97a6-4088-9453-a1923f573b29");
    private const uint FechaInstalacionId = 100;
    private const uint TipoFiletime = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct ClavePropiedad
    {
        public Guid Grupo;
        public uint Id;
    }

    public static DateTime? FechaInstalacion(string pnpId)
    {
        if (string.IsNullOrEmpty(pnpId) || CM_Locate_DevNodeW(out uint nodo, pnpId, 0) != 0) return null;
        var clave = new ClavePropiedad { Grupo = Fechas, Id = FechaInstalacionId };
        var datos = new byte[8];
        uint tamano = 8;
        if (CM_Get_DevNode_PropertyW(nodo, ref clave, out uint tipo, datos, ref tamano, 0) != 0 || tipo != TipoFiletime) return null;
        long filetime = BitConverter.ToInt64(datos);
        return filetime > 0 ? DateTime.FromFileTime(filetime) : null;
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Locate_DevNodeW(out uint nodo, string id, uint opciones);

    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Get_DevNode_PropertyW(uint nodo, ref ClavePropiedad clave, out uint tipo,
        byte[] datos, ref uint tamano, uint opciones);
}
