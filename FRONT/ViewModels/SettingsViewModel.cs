using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DigitalBrain.UI.Models;
using DigitalBrain.UI.Services.Dialogs;
using DigitalBrain.UI.Services.Theme;
using DigitalBrain.UI.UseCases.Ports;

namespace DigitalBrain.UI.ViewModels;

/// <summary>Comando que el robot ejecuta cuando se detecta una clase.</summary>
public sealed record RobotCommandOption(string Id, string Name)
{
    // ComboStyle dibuja el elemento elegido con ToString().
    public override string ToString() => Name;

    public static readonly IReadOnlyList<RobotCommandOption> All =
    [
        new("forward", "Avanzar (adelante)"),
        new("backward", "Retroceder (atrás)"),
        new("turn_left", "Girar a la izquierda"),
        new("turn_right", "Girar a la derecha"),
        new("stop", "Detenerse"),
    ];
}

/// <summary>
/// Pantalla «Configuración»: casco, procesamiento (solo lectura, lo fija el backend), modelo y decisión, robot UGOT y
/// tema. Los cambios se escriben en <see cref="UserSettings"/> al pulsar «Guardar cambios»; el tema se aplica al instante.
/// </summary>
public partial class SettingsViewModel : BaseViewModel
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private readonly ISettingsStore _settings;
    private readonly IModelStore _models;
    private readonly IDialogService _dialogs;
    private readonly IThemeService _themeService;
    private readonly IRobotGateway _robot;
    private bool _loading;

    public SettingsViewModel(
        ISettingsStore settings,
        IModelStore models,
        IDialogService dialogs,
        IThemeService themeService,
        IRobotGateway robot,
        SystemStatusViewModel status)
    {
        Title = "Configuración";
        _settings = settings;
        _models = models;
        _dialogs = dialogs;
        _themeService = themeService;
        _robot = robot;
        Status = status;

        Status.PropertyChanged += OnStatusChanged;
        _themeService.ThemeChanged += SyncTheme;
        AcquisitionParameters.SampleRateChanged += RefreshProcessing;
        RefreshHeadset();
        RefreshProcessing();
        SyncTheme();
    }

    public SystemStatusViewModel Status { get; }
    public IReadOnlyList<string> Themes { get; } = ["Claro", "Oscuro"];
    public IReadOnlyList<string> Channels => AcquisitionParameters.ChannelNames;
    public IReadOnlyList<RobotCommandOption> RobotCommands => RobotCommandOption.All;
    public ObservableCollection<ModelOption> Models { get; } = [];

    // Casco y adquisición
    [ObservableProperty] private string _headsetState = "";
    /// <summary>El programa de lectura es fijo: aquí solo se muestra. Su ruta se configura en la pantalla Capturar.</summary>
    [ObservableProperty] private string _executablePath = "";
    public string ExecutableName => Path.GetFileName(ExecutablePath);

    // Procesamiento (no se edita: debe ser igual al entrenar y en tiempo real)
    [ObservableProperty] private string _sampleRateText = "";
    [ObservableProperty] private string _windowText = "";
    [ObservableProperty] private string _stepText = "";
    [ObservableProperty] private string _overlapText = "";
    [ObservableProperty] private string _saturationText = $"±{AcquisitionParameters.SaturationMicroVolts:0} µV";
    [ObservableProperty] private bool _discardSaturated = true;

    // Modelo y decisión
    [ObservableProperty] private ModelOption? _selectedModel;
    [ObservableProperty] private string _modelDetail = "";
    /// <summary>Probabilidad mínima en porcentaje (50–95).</summary>
    [ObservableProperty] private double _thresholdPercent = 70;
    [ObservableProperty] private int _confirmations = 2;
    [ObservableProperty] private string _decisionSummary = "";

    // Robot
    [ObservableProperty] private string _robotIp = "";
    [ObservableProperty] private RobotCommandOption _rightArmCommand = RobotCommandOption.All[0];
    [ObservableProperty] private RobotCommandOption _leftLegCommand = RobotCommandOption.All[1];
    [ObservableProperty] private string _robotStatus = "Sin probar";
    [ObservableProperty] private bool _isRobotConnected;
    [ObservableProperty] private bool _isTestingRobot;

    // Apariencia
    [ObservableProperty] private string _selectedTheme = "Claro";

    // Estado de la pantalla
    [ObservableProperty] private bool _hasUnsavedChanges;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isError;

    public override void OnNavigatedTo()
    {
        LoadFromSettings();
        RefreshProcessing();
        RefreshHeadset();
    }

    private void LoadFromSettings()
    {
        var saved = _settings.Load();
        _loading = true;
        try
        {
            ExecutablePath = saved.CaptureExecutablePath;
            DiscardSaturated = saved.DiscardSaturated;
            ThresholdPercent = Math.Clamp(Math.Round(saved.ConfidenceThreshold * 100), 50, 95);
            Confirmations = Math.Clamp(saved.RequiredConfirmations, 1, 5);
            RobotIp = saved.RobotIp;
            RightArmCommand = RobotCommandOption.All.FirstOrDefault(c => c.Id == saved.RightArmCommand) ?? RobotCommandOption.All[0];
            LeftLegCommand = RobotCommandOption.All.FirstOrDefault(c => c.Id == saved.LeftLegCommand) ?? RobotCommandOption.All[1];

            Models.Clear();
            IReadOnlyList<ModelInfo> all;
            try { all = _models.GetAllModels(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { all = []; }
            foreach (var model in all)
                Models.Add(new ModelOption(model.FilePath));
            // Un modelo elegido a mano que no está en las carpetas del sujeto también se conserva.
            if (saved.ModelPath is { Length: > 0 } path && File.Exists(path) && Models.All(m => m.FilePath != path))
                Models.Insert(0, new ModelOption(path));
            SelectedModel = Models.FirstOrDefault(m => m.FilePath == saved.ModelPath) ?? Models.FirstOrDefault();
            _modelInfos = all;
        }
        finally
        {
            _loading = false;
        }
        UpdateModelDetail();
        UpdateDecisionSummary();
        HasUnsavedChanges = false;
        Message = "";
    }

    private IReadOnlyList<ModelInfo> _modelInfos = [];

    private void MarkDirty()
    {
        if (_loading) return;
        HasUnsavedChanges = true;
        Message = "";
    }

    private void RefreshProcessing()
    {
        var fs = AcquisitionParameters.SampleRateHz;
        SampleRateText = $"{fs.ToString("0.##", Es)} Hz";
        WindowText = $"{AcquisitionParameters.WindowSize} muestras · {(AcquisitionParameters.WindowSize / fs).ToString("0.#", Es)} s";
        StepText = $"{AcquisitionParameters.WindowStep} muestras · {(AcquisitionParameters.WindowStep / fs).ToString("0.#", Es)} s";
        OverlapText = $"{(AcquisitionParameters.OverlapRatio * 100).ToString("0", Es)} % de solapamiento";
        UpdateDecisionSummary();
    }

    private void RefreshHeadset() =>
        HeadsetState = Status.IsHeadsetConnected ? "Conectado por USB" : "Sin conexión";

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SystemStatusViewModel.IsHeadsetConnected))
            RefreshHeadset();
    }

    private void SyncTheme() =>
        SelectedTheme = _themeService.Current == AppTheme.Dark ? "Oscuro" : "Claro";

    private void UpdateModelDetail()
    {
        var info = _modelInfos.FirstOrDefault(m => SelectedModel is not null && m.FilePath == SelectedModel.FilePath);
        ModelDetail = SelectedModel is null
            ? "Aún no hay modelos: entrena uno en Entrenar."
            : info is null
                ? "Modelo elegido a mano"
                : string.Join(" · ", new[]
                {
                    info.Algorithm?.DisplayName,
                    info.Movements.Count > 0 ? $"{info.Movements.Count} clases" : null,
                    info.Accuracy is { } accuracy ? $"exactitud {accuracy.ToString("P0", Es)}" : null,
                }.OfType<string>());
    }

    private void UpdateDecisionSummary()
    {
        var seconds = Confirmations * AcquisitionParameters.WindowStep / AcquisitionParameters.SampleRateHz;
        DecisionSummary =
            $"El robot recibe un comando cuando la probabilidad llega a {ThresholdPercent.ToString("0", Es)} % en " +
            $"{Confirmations} {(Confirmations == 1 ? "decisión" : "decisiones seguidas")}, es decir, en unos {seconds.ToString("0.0", Es)} s.";
    }

    partial void OnSelectedModelChanged(ModelOption? value)
    {
        UpdateModelDetail();
        MarkDirty();
    }

    partial void OnThresholdPercentChanged(double value)
    {
        UpdateDecisionSummary();
        MarkDirty();
    }

    partial void OnConfirmationsChanged(int value)
    {
        UpdateDecisionSummary();
        MarkDirty();
    }

    partial void OnDiscardSaturatedChanged(bool value) => MarkDirty();
    partial void OnRightArmCommandChanged(RobotCommandOption value) => MarkDirty();
    partial void OnLeftLegCommandChanged(RobotCommandOption value) => MarkDirty();

    partial void OnExecutablePathChanged(string value) => OnPropertyChanged(nameof(ExecutableName));

    partial void OnRobotIpChanged(string value)
    {
        // Otra dirección invalida la última prueba de conexión.
        IsRobotConnected = false;
        RobotStatus = "Sin probar";
        MarkDirty();
    }

    partial void OnSelectedThemeChanged(string value)
    {
        // El tema se aplica y se guarda al instante: es lo único que no espera a «Guardar cambios».
        var theme = value == "Oscuro" ? AppTheme.Dark : AppTheme.Light;
        if (theme != _themeService.Current) _themeService.Apply(theme);
    }

    [RelayCommand]
    private void IncreaseConfirmations() => Confirmations = Math.Min(5, Confirmations + 1);

    [RelayCommand]
    private void DecreaseConfirmations() => Confirmations = Math.Max(1, Confirmations - 1);

    [RelayCommand]
    private void Save()
    {
        if (!IsValidHost(RobotIp))
        {
            ShowMessage("La dirección IP del robot no es válida (ejemplo: 192.168.1.40).", isError: true);
            return;
        }

        _settings.Save(_settings.Load() with
        {
            ModelPath = SelectedModel?.FilePath,
            ConfidenceThreshold = ThresholdPercent / 100.0,
            RequiredConfirmations = Confirmations,
            DiscardSaturated = DiscardSaturated,
            RobotIp = RobotIp.Trim(),
            RightArmCommand = RightArmCommand.Id,
            LeftLegCommand = LeftLegCommand.Id,
        });
        if (SelectedModel is { } model) Status.RefreshModel(model.FilePath);
        HasUnsavedChanges = false;
        ShowMessage("Cambios guardados.");
    }

    [RelayCommand(CanExecute = nameof(CanTestRobot))]
    private async Task TestConnectionAsync()
    {
        if (!IsValidHost(RobotIp))
        {
            ShowMessage("La dirección IP del robot no es válida (ejemplo: 192.168.1.40).", isError: true);
            return;
        }

        IsTestingRobot = true;
        RobotStatus = "Probando…";
        try
        {
            // Igual que ReadRealTime.py: UGOT().initialize(ip), pero desde el backend Python.
            var result = await _robot.CheckConnectionAsync(RobotIp.Trim());
            IsRobotConnected = result.Connected;
            RobotStatus = result.Connected ? "Conectado" : "Sin conexión";
            ShowMessage(result.Message, isError: !result.Connected);
        }
        finally
        {
            IsTestingRobot = false;
        }
    }

    private bool CanTestRobot() => !IsTestingRobot;
    partial void OnIsTestingRobotChanged(bool value) => TestConnectionCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void MoveTestStep() =>
        ShowMessage("El envío de comandos al robot UGOT todavía no está conectado: por ahora solo se prueba la conexión.", isError: true);

    private static bool IsValidHost(string value) =>
        System.Net.IPAddress.TryParse(value.Trim(), out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private void ShowMessage(string text, bool isError = false)
    {
        Message = text;
        IsError = isError;
    }
}
