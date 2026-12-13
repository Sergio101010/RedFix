# RedFix

Herramienta de escritorio para Windows que reviso cuando la conexión falla. Muestra el estado de las
tarjetas de red, diagnostica dónde está el problema y permite desactivar, activar, reiniciar o reparar
una tarjeta sin entrar al Panel de control.

No se queda abierta en segundo plano ni vigila nada: se abre, se revisa y se cierra.

## Qué hace

- **Tarjetas.** Wi-Fi y Ethernet con su estado, IP, router, DNS, señal y banda (Wi-Fi), versión del
  driver, fecha de instalación y errores que el driver ha anotado desde entonces (o en la última semana).
- **Diagnóstico.** Siete pruebas en orden: tarjeta, enlace, IP, router, Internet, DNS y web. Termina con
  una conclusión en una frase y, si aplica, un botón con la acción sugerida.
- **Probar por.** El diagnóstico y la prueba de estabilidad pueden ir por una tarjeta concreta, por
  ejemplo la Wi-Fi aunque el cable esté conectado.
- **Prueba de estabilidad.** Un ping por segundo al router y a Internet durante 60 s. Detecta cortes
  breves y dice si el fallo está entre el PC y el router o más allá.
- **Acciones.** Desactivar, Activar, Reiniciar y Reparar (vaciar la caché de DNS y pedir una IP nueva).
  Antes de cortar la única conexión, la app avisa.
- **Registro.** Junta las acciones de la app con lo que Windows anotó sobre la red en los últimos 7 días
  (conexiones, desconexiones, errores del driver, suspensiones). Se puede filtrar y exportar a CSV.
- **Copiar resultado.** Copia el diagnóstico como texto para pegarlo en un chat de soporte.

Atajos: `F5` actualiza, `Ctrl+D` diagnostica.

## Descargar

Descarga `RedFix.exe` de la [última versión](https://github.com/Sergio101010/RedFix/releases/latest). Necesita el
[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

El ejecutable no está firmado, así que Windows SmartScreen puede avisar la primera vez: **Más información** >
**Ejecutar de todas formas**. Si prefieres, compílalo tú mismo (ver [Compilar](#compilar)).

## Requisitos

- Windows 10 u 11 (64 bits).
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) para ejecutarla, o el
  .NET 10 SDK para compilarla.
- Permiso de administrador para las acciones. Sin él la app funciona en modo solo lectura.

## Uso

Abrir `RedFix.exe` y aceptar el aviso de Windows. La primera vez aparece al final de la ventana un
enlace para crear un acceso directo en el menú Inicio.

## Compilar

```powershell
dotnet build src
```

En Debug la app arranca sin pedir administrador (solo lectura), lo que permite depurar con F5.

Para generar el ejecutable de un solo archivo:

```powershell
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=embedded -o publish
```

## Dónde guarda datos

`%LOCALAPPDATA%\RedFix\registro.jsonl`, una línea JSON por acción o diagnóstico. Se conservan 90 días.
Los eventos de Windows no se copian: se leen del Visor de eventos cada vez.

## Código

Todo está en `src`, en C# con WPF (.NET 10).

| Archivo | Contenido |
| --- | --- |
| `Tarjetas.cs` | Lectura de tarjetas (WMI `MSFT_NetAdapter`, API de Wi-Fi) y las acciones |
| `Diagnostico.cs` | Las siete pruebas y la conclusión |
| `Estabilidad.cs` | Prueba de estabilidad y su resumen |
| `Sondeo.cs` | Ping, DNS, web y TCP, con opción de salir por una tarjeta concreta |
| `Dispositivo.cs` | Fecha de instalación del driver |
| `EventosWindows.cs` | Lectura y traducción de los eventos de red de Windows |
| `Registro.cs` | Registro propio, historial combinado y exportación a CSV |
| `AccesoDirecto.cs` | Acceso directo en el menú Inicio |
| `MainWindow.xaml`, `RegistroWindow.xaml` | Ventanas |

Dependencias: `System.Management` y `ManagedNativeWifi`.

## Licencia

[MIT](LICENSE).
