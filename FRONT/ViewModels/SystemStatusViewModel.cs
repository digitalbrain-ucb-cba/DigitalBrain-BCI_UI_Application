using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DigitalBrain.UI.ViewModels;

/// <summary>Estado compartido que muestran la barra lateral y el panel «Estado».</summary>
public partial class SystemStatusViewModel : ObservableObject
{
    [ObservableProperty] private bool _isHeadsetConnected;
    [ObservableProperty] private bool _isHeadsetStreaming;
    [ObservableProperty] private string _headsetDetail = "Desconectado";
    [ObservableProperty] private string _connectedPortName = "";

    [ObservableProperty] private bool _isModelReady;
    [ObservableProperty] private string _modelDetail = "sin entrenar";

    /// <summary>La última prueba o la predicción en curso llegaron al robot.</summary>
    [ObservableProperty] private bool _isRobotConnected;
    [ObservableProperty] private string _robotDetail = "Desactivado";
    [ObservableProperty] private int _recordingCount;
    [ObservableProperty] private string _recordingCountText = "— grabaciones";

    /// <summary>Hay una captura en curso; las pantallas lo usan para no entrenar a la vez.</summary>
    [ObservableProperty] private bool _isCapturing;
    /// <summary>Hay un entrenamiento en curso; las pantallas lo usan para no capturar a la vez.</summary>
    [ObservableProperty] private bool _isTraining;
    /// <summary>La pantalla «Tiempo real» está usando el casco; no se puede capturar a la vez.</summary>
    [ObservableProperty] private bool _isPredicting;
    /// <summary>El osciloscopio está leyendo el casco en vivo; no se puede capturar ni predecir a la vez.</summary>
    [ObservableProperty] private bool _isMonitoring;

    /// <summary>Algún proceso tiene abierto el casco: solo uno puede usarlo a la vez.</summary>
    public bool IsHeadsetBusy => IsCapturing || IsPredicting || IsMonitoring;

    public void RefreshModel(string? modelPath)
    {
        IsModelReady = !string.IsNullOrWhiteSpace(modelPath) && File.Exists(modelPath);
        ModelDetail = IsModelReady ? Path.GetFileName(modelPath)! : "sin entrenar";
    }

    /// <summary>El detector encontró el casco enchufado en su última comprobación.</summary>
    private bool _isHeadsetPresent;

    /// <summary>Resultado del detector de hardware: si el casco está enchufado y en qué puerto COM, si tiene uno.</summary>
    public void UpdateHeadsetStatus(bool isPresent, string? portName = null)
    {
        _isHeadsetPresent = isPresent;
        ConnectedPortName = isPresent ? portName ?? "" : "";
        RefreshHeadset();
    }

    /// <summary>
    /// Verde si el detector ve el casco o si están llegando muestras suyas (eso prueba la conexión aunque el detector no
    /// reconozca el dispositivo). Una captura en curso sola no basta: el casco pudo desenchufarse.
    /// </summary>
    private void RefreshHeadset()
    {
        IsHeadsetConnected = _isHeadsetPresent || IsHeadsetStreaming;
        HeadsetDetail = !IsHeadsetConnected ? "Desconectado"
            : IsHeadsetStreaming || IsHeadsetBusy ? "Transmitiendo"
            : string.IsNullOrWhiteSpace(ConnectedPortName) ? "Conectado"
            : $"Conectado ({ConnectedPortName})";
    }

    partial void OnIsCapturingChanged(bool value) => RefreshHeadset();

    partial void OnIsPredictingChanged(bool value) => RefreshHeadset();

    partial void OnIsMonitoringChanged(bool value) => RefreshHeadset();

    partial void OnIsHeadsetStreamingChanged(bool value) => RefreshHeadset();

    partial void OnRecordingCountChanged(int value) =>
        RecordingCountText = value == 1 ? "1 grabación" : $"{value} grabaciones";
}
