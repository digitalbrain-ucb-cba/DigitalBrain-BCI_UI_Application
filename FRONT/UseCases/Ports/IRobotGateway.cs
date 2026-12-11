namespace DigitalBrain.UI.UseCases.Ports;

/// <summary>
/// Puerto hacia el backend que habla con el robot UGOT fuera de la predicción: comprobar la conexión, probar una orden
/// o detenerlo. Cada llamada conecta, actúa y deja el robot detenido.
/// </summary>
public interface IRobotGateway
{
    /// <param name="actionId">Orden que se ejecuta durante <paramref name="seconds"/> antes de detenerlo; <c>stop</c> solo comprueba la conexión y lo detiene.</param>
    Task<RobotTestOutcome> TestAsync(RobotConnection connection, string actionId, double seconds, CancellationToken cancellationToken);

    /// <summary>Si el robot de esa IP acepta conexiones ahora mismo; no le envía órdenes. Para el indicador de la barra lateral.</summary>
    Task<bool> IsReachableAsync(string ip, CancellationToken cancellationToken);

    /// <summary>Inicializa la conexión con el robot en <paramref name="ip"/>.</summary>
    Task<RobotCheckResult> CheckConnectionAsync(string ip, CancellationToken cancellationToken = default);
}

/// <param name="ModelId">Montaje (<c>--robot-type</c>).</param>
/// <param name="Ip">IPv4 que muestra la pantalla del robot.</param>
/// <param name="Speed">cm/s al avanzar, retroceder o desplazarse.</param>
/// <param name="TurnSpeed">Grados/s al girar.</param>
public sealed record RobotConnection(string ModelId, string Ip, double Speed, double TurnSpeed);

/// <summary>Cómo mueven las predicciones al robot.</summary>
/// <param name="Actions">Orden (<c>forward</c>, <c>stop</c>…) para cada etiqueta del modelo; las demás detienen el robot.</param>
/// <param name="MinConfidence">Confianza mínima, de 0 a 1, para obedecer una predicción.</param>
/// <param name="KeepOnLowConfidence">Con poca confianza mantiene la orden anterior en lugar de detenerse.</param>
public sealed record RobotControl(
    RobotConnection Connection,
    IReadOnlyDictionary<string, string> Actions,
    double MinConfidence,
    bool KeepOnLowConfidence);

public sealed record RobotTestOutcome(bool Succeeded, string Message);

public sealed record RobotCheckResult(bool Connected, string Message);
