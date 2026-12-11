namespace DigitalBrain.UI.UseCases.Ports;

/// <summary>
/// Puerto hacia el backend que ejecuta el capturador y clasifica su salida hasta que se cancela.
/// </summary>
public interface IRealtimeGateway
{
    /// <param name="onPrediction">Se invoca desde un hilo de fondo con la decisión de cada ventana.</param>
    /// <param name="onLog">Se invoca desde un hilo de fondo con las líneas de estado del capturador.</param>
    Task<RealtimeOutcome> RunAsync(
        RealtimeRequest request,
        Action<RealtimePrediction> onPrediction,
        Action<string> onLog,
        CancellationToken cancellationToken);
}

/// <param name="ExecutablePath">Ruta completa del ejecutable (p. ej. ConDumpAuto.exe).</param>
/// <param name="ModelPath">Modelo <c>.pkl</c> entrenado en la aplicación o con MachineLearning.py.</param>
/// <param name="Robot">Robot que mueven las predicciones, o <c>null</c> para solo clasificar.</param>
public sealed record RealtimeRequest(string ExecutablePath, string ModelPath, RobotControl? Robot = null);

/// <param name="Label">Etiqueta del dataset.</param>
/// <param name="Confidence">Probabilidad de 0 a 1 que el modelo da a su etiqueta, o <c>null</c> si el modelo no la calcula. No es una exactitud medida.</param>
/// <param name="RobotActionId">Orden que recibió el robot en esta ventana (<c>forward</c>, <c>stop</c>…), o <c>null</c> si no hay robot.</param>
public sealed record RealtimePrediction(string Label, double? Confidence, string? RobotActionId = null);

public sealed record RealtimeOutcome(bool Cancelled, string? Error)
{
    public static RealtimeOutcome Canceled() => new(true, null);
    public static RealtimeOutcome Failed(string error) => new(false, error);
}
