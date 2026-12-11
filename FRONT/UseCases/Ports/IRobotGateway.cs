namespace DigitalBrain.UI.UseCases.Ports;

/// <summary>Puerto hacia el robot UGOT (a través de la librería <c>ugot</c> del backend).</summary>
public interface IRobotGateway
{
    /// <summary>Inicializa la conexión con el robot en <paramref name="ip"/>.</summary>
    Task<RobotCheckResult> CheckConnectionAsync(string ip, CancellationToken cancellationToken = default);
}

public sealed record RobotCheckResult(bool Connected, string Message);
