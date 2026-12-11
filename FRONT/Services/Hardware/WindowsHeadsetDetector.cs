using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Microsoft.Win32;
using DigitalBrain.UI.ViewModels;

namespace DigitalBrain.UI.Services.Hardware;

/// <summary>
/// Detecta si el Neurobit Optima+ 4 USB está enchufado. Pide a Windows los dispositivos USB <b>presentes</b> y busca el del
/// casco: uno cuyo nombre o fabricante diga «Neurobit», o uno con el chip USB de FTDI (VID 0403) que usa el Neurobit.
/// No basta con que exista algún puerto COM: los de Bluetooth, el COM1 de la placa o el de Intel AMT siguen ahí aunque el
/// casco esté desenchufado. Se comprueba cada 1,5 s y al recibir <c>WM_DEVICECHANGE</c> (ver <c>MainWindow</c>).
/// </summary>
public sealed partial class WindowsHeadsetDetector : IHeadsetDetector, IDisposable
{
    /// <summary>Identificador USB de FTDI, el fabricante del chip USB del Neurobit Optima.</summary>
    private const string FtdiVendor = "VID_0403";
    /// <summary>Enumeradores de Windows donde aparecen el casco (USB) y el puerto que crea el controlador de FTDI (FTDIBUS).</summary>
    private static readonly string[] Enumerators = ["USB", "FTDIBUS"];

    private readonly SystemStatusViewModel _status;
    private readonly DispatcherTimer _timer;
    private bool _isConnected;
    private string? _portName;

    public WindowsHeadsetDetector(SystemStatusViewModel status)
    {
        _status = status;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.5)
        };
        _timer.Tick += (_, _) => Poll();
    }

    public bool IsConnected => _isConnected;
    public string? PortName => _portName;

    public event EventHandler? StatusChanged;

    public void StartMonitoring()
    {
        Poll();
        _timer.Start();
    }

    public void StopMonitoring()
    {
        _timer.Stop();
    }

    public (bool IsConnected, string? PortName) CheckConnection()
    {
        var devices = Enumerators.SelectMany(PresentDevices).Select(Describe).ToArray();
        // Primero un dispositivo que se llame Neurobit; si el controlador no lo nombra, el chip FTDI.
        var headset = devices.FirstOrDefault(d => d.Text.Contains("Neurobit", StringComparison.OrdinalIgnoreCase))
                      ?? devices.FirstOrDefault(d => d.InstanceId.Contains(FtdiVendor, StringComparison.OrdinalIgnoreCase));
        if (headset is null)
            return (false, null);
        // El puerto COM lo tiene el propio dispositivo o, con el controlador de FTDI, su hijo en FTDIBUS.
        var port = headset.Port ?? devices.FirstOrDefault(d => d.Port is not null &&
            d.InstanceId.Contains(FtdiVendor, StringComparison.OrdinalIgnoreCase))?.Port;
        return (true, port);
    }

    public void Poll()
    {
        var (connected, port) = CheckConnection();
        var changed = connected != _isConnected || port != _portName;
        _isConnected = connected;
        _portName = port;

        _status.UpdateHeadsetStatus(connected, port);

        if (changed)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
    }

    private sealed record Device(string InstanceId, string Text, string? Port);

    /// <summary>Nombre, descripción y fabricante del dispositivo (del registro de Windows) y su puerto COM si tiene.</summary>
    private static Device Describe(string instanceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
            using var parameters = key?.OpenSubKey("Device Parameters");
            var text = string.Join(" | ", new[] { "FriendlyName", "DeviceDesc", "Mfg" }
                .Select(name => key?.GetValue(name) as string)
                .OfType<string>()
                .Select(value => value[(value.LastIndexOf(';') + 1)..])); // «@oem12.inf,%desc%;USB Serial Converter»
            var match = ComPortRegex().Match(text);
            var port = parameters?.GetValue("PortName") as string ?? (match.Success ? match.Value : null);
            return new Device(instanceId, text, port);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new Device(instanceId, "", null);
        }
    }

    [GeneratedRegex(@"COM\d+")]
    private static partial Regex ComPortRegex();

    /// <summary>Identificadores (<c>USB\VID_0403&amp;PID_6001\A1B2C3</c>) de los dispositivos conectados ahora de un enumerador.</summary>
    private static IEnumerable<string> PresentDevices(string enumerator)
    {
        const int flags = CmGetIdListFilterEnumerator | CmGetIdListFilterPresent;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (CM_Get_Device_ID_List_SizeW(out var length, enumerator, flags) != CrSuccess || length <= 1)
                return [];
            var buffer = new char[length];
            var result = CM_Get_Device_ID_ListW(enumerator, buffer, length, flags);
            if (result == CrBufferSmall)
                continue; // Se conectó un dispositivo entre las dos llamadas.
            if (result != CrSuccess)
                return [];
            return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        return [];
    }

    private const int CmGetIdListFilterEnumerator = 0x1;
    private const int CmGetIdListFilterPresent = 0x100;
    private const int CrSuccess = 0;
    private const int CrBufferSmall = 0x1A;

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_List_SizeW(out int length, string filter, int flags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_ID_ListW(string filter, [Out] char[] buffer, int length, int flags);
}
