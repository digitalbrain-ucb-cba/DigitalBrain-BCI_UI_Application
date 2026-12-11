using System.Diagnostics;
using System.Text;
using DigitalBrain.UI.UseCases.Ports;

namespace DigitalBrain.UI.Services.Backend;

/// <summary>Ejecuta <c>python -m digital_brain.cli robot-check &lt;ip&gt;</c>, que hace <c>UGOT().initialize(ip)</c>.</summary>
public sealed class PythonCliRobotGateway(IBackendEnvironment environment) : IRobotGateway
{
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
