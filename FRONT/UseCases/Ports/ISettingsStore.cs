using System.Text.Json.Serialization;

namespace DigitalBrain.UI.UseCases.Ports;

public sealed record UserSettings(
    string? ExecutablePath = null,
    string Theme = "Light",
    string? PythonExecutable = null,
    double SampleRateHz = 125.0,
    RobotSettings? Robot = null,
    string? ModelPath = null,
    double ConfidenceThreshold = 0.70,
    int RequiredConfirmations = 2,
    bool DiscardSaturated = true,
    string RobotIp = "192.168.1.40",
    string RightArmCommand = "forward",
    string LeftLegCommand = "backward")
{
    /// <summary>Ruta del equipo de pruebas donde está instalado el capturador.</summary>
    public const string DefaultExecutablePath = @"D:\Documentos\DIGITAL BRAIN\SOFTWARE\LecturaEEG\ConDumpAuto\ConDumpAuto.exe";

    /// <summary>La ruta guardada por el usuario o, si no hay ninguna, la del equipo de pruebas.</summary>
    [JsonIgnore]
    public string CaptureExecutablePath => string.IsNullOrWhiteSpace(ExecutablePath) ? DefaultExecutablePath : ExecutablePath;
}

/// <summary>Configuración del robot UGOT en la pantalla «Tiempo real».</summary>
/// <param name="Enabled">Las predicciones mueven el robot.</param>
/// <param name="ModelId">Montaje (<c>--robot-type</c>).</param>
/// <param name="Speed">cm/s al avanzar, retroceder o desplazarse.</param>
/// <param name="TurnSpeed">Grados/s al girar.</param>
/// <param name="MinConfidence">Confianza mínima, de 0 a 1, para obedecer una predicción.</param>
/// <param name="KeepOnLowConfidence">Con poca confianza mantiene la orden anterior en lugar de detenerse.</param>
/// <param name="Actions">Orden para cada etiqueta de movimiento; se conservan las de todos los modelos usados.</param>
public sealed record RobotSettings(
    bool Enabled = false,
    string ModelId = "spider",
    string Ip = "",
    double Speed = 15,
    double TurnSpeed = 30,
    double MinConfidence = 0.6,
    bool KeepOnLowConfidence = false,
    IReadOnlyDictionary<string, string>? Actions = null);

/// <summary>Preferencias del usuario que se conservan entre ejecuciones.</summary>
public interface ISettingsStore
{
    UserSettings Load();
    void Save(UserSettings settings);
}
