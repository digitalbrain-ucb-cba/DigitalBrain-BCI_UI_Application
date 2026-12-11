using System.Diagnostics;
using System.Globalization;
using System.Text;
using DigitalBrain.UI.UseCases.Ports;

namespace DigitalBrain.UI.Services.Backend;

/// <summary>
/// Pruebas del robot a través del backend: ejecuta <c>python -m digital_brain.cli robot-test</c>, que conecta con el robot,
/// ejecuta la orden unos segundos, lo detiene y escribe «Robot detenido.». La conexión usa el SDK <c>ugot</c>.
/// La pantalla Configuración usa <see cref="CheckConnectionAsync"/>, que ejecuta <c>robot-check &lt;ip&gt;</c>
/// (<c>UGOT().initialize(ip)</c>).
/// </summary>
public sealed class PythonCliRobotGateway(IBackendEnvironment environment) : IRobotGateway
{
    /// <summary>Margen para arrancar Python y conectar (Python ya renuncia a los 3 s si la IP no responde).</summary>
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Argumentos comunes a <c>predict</c> y <c>robot-test</c> para elegir y configurar el robot.</summary>
    internal static IEnumerable<string> ConnectionArguments(RobotConnection connection) =>
    [
        "--robot-type", connection.ModelId,
        "--robot-ip", connection.Ip,
        "--robot-speed", connection.Speed.ToString("0.#", CultureInfo.InvariantCulture),
        "--robot-turn-speed", connection.TurnSpeed.ToString("0.#", CultureInfo.InvariantCulture),
    ];

    /// <summary>Puerto gRPC del robot UGOT, el mismo que usa el SDK (<c>UGOT_PORT</c> en Python).</summary>
    private const int UgotPort = 50051;
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(1.5);

    /// <summary>Abre y cierra una conexión TCP con el puerto del robot: no hace falta Python para saber si responde.</summary>
    public async Task<bool> IsReachableAsync(string ip, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ReachTimeout);
        using var client = new System.Net.Sockets.TcpClient();
        try
        {
            await client.ConnectAsync(ip, UgotPort, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
    }

    public async Task<RobotTestOutcome> TestAsync(
        RobotConnection connection, string actionId, double seconds, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = environment.PythonExecutable,
            WorkingDirectory = environment.BackendRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var argument in new[] { "-u", "-m", "digital_brain.cli", "robot-test" }
                     .Concat(ConnectionArguments(connection))
                     .Concat(["--action", actionId, "--seconds", seconds.ToString("0.##", CultureInfo.InvariantCulture)]))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new RobotTestOutcome(false, $"No se pudo iniciar Python ({environment.PythonExecutable}): {ex.Message}");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).WaitAsync(StartupTimeout + TimeSpan.FromSeconds(seconds), cancellationToken);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            PythonCliCaptureGateway.KillTree(process);
            return new RobotTestOutcome(false, ex is TimeoutException
                ? "El robot no respondió a tiempo. Comprueba que está encendido y en la misma red Wi-Fi."
                : "Prueba cancelada.");
        }

        var stdout = await stdoutTask;
        var stderr = (await stderrTask).Trim();
        if (process.ExitCode == 0)
        {
            var connected = stdout.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Robot conectado", StringComparison.Ordinal));
            return new RobotTestOutcome(true, connected ?? "Robot conectado.");
        }
        return new RobotTestOutcome(false, string.IsNullOrEmpty(stderr)
            ? $"La prueba del robot terminó con código {process.ExitCode}."
            : PythonCliCaptureGateway.ErrorMessage(stderr));
    }

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public async Task<RobotCheckResult> CheckConnectionAsync(string ip, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = environment.PythonExecutable,
            WorkingDirectory = environment.BackendRoot,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var argument in new[] { "-u", "-m", "digital_brain.cli", "robot-check", ip })
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return new RobotCheckResult(false, $"No se pudo iniciar Python ({environment.PythonExecutable}): {ex.Message}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return new RobotCheckResult(false, "El robot no respondió a tiempo: revisa que esté encendido y en la misma red Wi-Fi.");
        }

        if (process.ExitCode == 0)
            return new RobotCheckResult(true, (await stdout).Trim());

        var error = (await stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return new RobotCheckResult(false, error ?? "No se pudo conectar con el robot.");
    }
}
