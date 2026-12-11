using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DigitalBrain.UI.Models;
using DigitalBrain.UI.UseCases.Ports;

namespace DigitalBrain.UI.ViewModels;

/// <summary>Fila «movimiento detectado → orden del robot».</summary>
public sealed partial class RobotActionRow : ObservableObject
{
    private readonly Action<RobotActionRow> _onChanged;

    public RobotActionRow(string label, string displayName, string accentHex, IReadOnlyList<RobotAction> actions, RobotAction action,
        Action<RobotActionRow> onChanged)
    {
        Label = label;
        DisplayName = displayName;
        AccentHex = accentHex;
        Actions = actions;
        _action = action;
        _onChanged = onChanged;
    }

    /// <summary>Etiqueta que predice el modelo.</summary>
    public string Label { get; }
    public string DisplayName { get; }
    public string AccentHex { get; }
    /// <summary>Órdenes que admite el montaje elegido.</summary>
    public IReadOnlyList<RobotAction> Actions { get; }

    [ObservableProperty] private RobotAction _action;

    partial void OnActionChanged(RobotAction value) => _onChanged(this);
}

/// <summary>
/// Sección «Robot UGOT» de la pantalla «Tiempo real»: montaje, IP, velocidades, qué hace el robot con cada movimiento
/// detectado y qué hace cuando el modelo duda. Se guarda al cambiar cualquier valor. Las pruebas conectan, actúan
/// <see cref="TestSeconds"/> y dejan el robot detenido; durante la predicción el robot lo controla el backend y aquí no se
/// puede editar nada. Mientras haya una IP válida se comprueba cada <see cref="ProbeInterval"/> si el robot responde, para que
/// la barra lateral muestre su estado real y no el de la última prueba.
/// </summary>
public sealed partial class RobotControlViewModel : ObservableObject
{
    /// <summary>Duración de la prueba de una orden: lo justo para ver que el robot responde.</summary>
    public const double TestSeconds = 1;
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(4);

    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    /// <summary>Orden por defecto de los movimientos sin configurar, por su posición en el modelo.</summary>
    private static readonly RobotAction[] DefaultActions = [RobotAction.Forward, RobotAction.Backward, RobotAction.TurnRight, RobotAction.TurnLeft];

    private readonly IRobotGateway _gateway;
    private readonly ISettingsStore _settings;
    /// <summary>Órdenes elegidas para todas las etiquetas usadas alguna vez, no solo las del modelo actual.</summary>
    private readonly Dictionary<string, string> _savedActions;
    private IReadOnlyList<MovementClass> _movements = [];
    private bool _loading;
    private bool _probing;
    /// <summary>Se pidió comprobar mientras otra comprobación seguía en curso (p. ej. cambió la IP): se repite al acabar.</summary>
    private bool _probeAgain;
    /// <summary>Se ha comprobado la IP actual al menos una vez.</summary>
    private bool _probed;

    public RobotControlViewModel(IRobotGateway gateway, ISettingsStore settings, SystemStatusViewModel status)
    {
        _gateway = gateway;
        _settings = settings;
        Status = status;

        var saved = settings.Load().Robot ?? new RobotSettings();
        _savedActions = new Dictionary<string, string>(saved.Actions ?? new Dictionary<string, string>());
        _loading = true;
        _selectedModel = RobotModel.FromId(saved.ModelId);
        _isEnabled = saved.Enabled;
        _ip = saved.Ip;
        _speed = Math.Clamp(saved.Speed, _selectedModel.MinSpeed, _selectedModel.MaxSpeed);
        _turnSpeed = Math.Clamp(saved.TurnSpeed, _selectedModel.MinTurnSpeed, _selectedModel.MaxTurnSpeed);
        _minConfidence = Math.Clamp(saved.MinConfidence, 0, 1);
        _selectedLowConfidence = LowConfidenceOptions[saved.KeepOnLowConfidence ? 1 : 0];
        _loading = false;
        UpdateStatus();

        var timer = new DispatcherTimer { Interval = ProbeInterval };
        timer.Tick += async (_, _) => await ProbeAsync();
        timer.Start();
        _ = ProbeAsync();
    }

    public SystemStatusViewModel Status { get; }
    public IReadOnlyList<RobotModel> Models => RobotModel.All;
    public IReadOnlyList<ScopeOption<bool>> LowConfidenceOptions { get; } =
    [
        new("Detener el robot", false),
        new("Mantener la última orden", true),
    ];
    public ObservableCollection<RobotActionRow> Rows { get; } = [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Summary))] private bool _isEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SpeedRangeText), nameof(TurnSpeedRangeText), nameof(Summary))]
    private RobotModel _selectedModel;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IpError), nameof(Summary))] private string _ip;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(SpeedText))] private double _speed;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TurnSpeedText))] private double _turnSpeed;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MinConfidenceText))] private double _minConfidence;
    [ObservableProperty] private ScopeOption<bool> _selectedLowConfidence;

    /// <summary>Hay una prueba en curso: no se puede lanzar otra ni empezar la predicción.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanTest))] private bool _isTesting;
    /// <summary>La predicción está en curso: el robot lo controla el backend.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanEdit), nameof(CanTest), nameof(Summary))] private bool _isLocked;
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isError;

    public bool CanEdit => !IsLocked;
    public bool CanTest => !IsLocked && !IsTesting;

    public string SpeedText => $"{Speed:0} cm/s";
    public string TurnSpeedText => $"{TurnSpeed:0} °/s";
    public string MinConfidenceText => MinConfidence.ToString("P0", Es);
    public string SpeedRangeText => $"{SelectedModel.MinSpeed:0}–{SelectedModel.MaxSpeed:0} cm/s";
    public string TurnSpeedRangeText => $"{SelectedModel.MinTurnSpeed:0}–{SelectedModel.MaxTurnSpeed:0} °/s";

    /// <summary>Error de la IP escrita, o vacío si es válida o aún no se escribió.</summary>
    public string IpError => string.IsNullOrWhiteSpace(Ip) || IsValidIp(Ip) ? "" : "Escribe una IPv4 como 192.168.1.20.";

    /// <summary>Qué pasará al iniciar la predicción, en una frase.</summary>
    public string Summary => !IsEnabled
        ? "Desactivado: la predicción solo clasifica, no mueve el robot."
        : IsLocked
            ? "El robot obedece las predicciones. Al detener la predicción se detiene también el robot."
            : string.IsNullOrWhiteSpace(Ip)
                ? "Escribe la IP del robot para poder moverlo."
                : $"Al iniciar la predicción, el robot ({SelectedModel.Title}, {Ip.Trim()}) se moverá según el movimiento detectado.";

    /// <summary>Muestra una fila por movimiento que reconoce el modelo elegido.</summary>
    /// <param name="labels">Etiquetas del modelo; vacías si no se conocen.</param>
    /// <param name="catalog">Movimientos conocidos, para el nombre y color; también se usan si el modelo no dice sus etiquetas.</param>
    public void SetMovements(IReadOnlyList<string> labels, IReadOnlyList<MovementClass> catalog)
    {
        _movements = labels.Count == 0
            ? catalog
            : labels.Select(label => catalog.FirstOrDefault(m => m.Label == label) ?? new MovementClass(label, label, label, label, "#8A8A8A"))
                .ToArray();
        BuildRows();
    }

    private void BuildRows()
    {
        var actions = SelectedModel.Actions;
        Rows.Clear();
        for (var i = 0; i < _movements.Count; i++)
        {
            var movement = _movements[i];
            var action = RobotAction.FromId(_savedActions.GetValueOrDefault(movement.Label)) ?? (i < DefaultActions.Length ? DefaultActions[i] : RobotAction.Stop);
            // Una orden que este montaje no admite (desplazarse en el perro) se muestra como «Detenerse» sin olvidar la guardada.
            if (!actions.Contains(action)) action = RobotAction.Stop;
            Rows.Add(new RobotActionRow(movement.Label, movement.DisplayName, movement.AccentHex, actions, action, OnRowChanged));
        }
    }

    private void OnRowChanged(RobotActionRow row)
    {
        _savedActions[row.Label] = row.Action.Id;
        Save();
    }

    partial void OnIsEnabledChanged(bool value) => SaveAndRefreshStatus();

    partial void OnSelectedModelChanged(RobotModel value)
    {
        // Antes de que la vista cambie los límites de los deslizadores.
        Speed = Math.Clamp(Speed, value.MinSpeed, value.MaxSpeed);
        TurnSpeed = Math.Clamp(TurnSpeed, value.MinTurnSpeed, value.MaxTurnSpeed);
        BuildRows();
        Status.IsRobotConnected = false;
        SaveAndRefreshStatus();
    }

    partial void OnIpChanged(string value)
    {
        Status.IsRobotConnected = false;
        _probed = false;
        SaveAndRefreshStatus();
        _ = ProbeAsync();
    }

    partial void OnSpeedChanged(double value) => Save();
    partial void OnTurnSpeedChanged(double value) => Save();
    partial void OnMinConfidenceChanged(double value) => Save();
    partial void OnSelectedLowConfidenceChanged(ScopeOption<bool> value) => Save();

    partial void OnIsLockedChanged(bool value)
    {
        UpdateStatus();
        TestConnectionCommand.NotifyCanExecuteChanged();
        TestActionCommand.NotifyCanExecuteChanged();
        StopRobotCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsTestingChanged(bool value)
    {
        TestConnectionCommand.NotifyCanExecuteChanged();
        TestActionCommand.NotifyCanExecuteChanged();
        StopRobotCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Configuración para la predicción, o <c>null</c> si el robot está desactivado. Si falta algo, lo explica en
    /// <paramref name="error"/>.
    /// </summary>
    public RobotControl? BuildControl(out string? error)
    {
        error = null;
        if (!IsEnabled) return null;
        if (ConnectionError() is { } connectionError)
        {
            error = connectionError;
            return null;
        }
        if (Rows.Count == 0)
        {
            error = "El modelo no tiene movimientos que asignar al robot.";
            return null;
        }
        // Las órdenes por defecto que se usaron se guardan: así no cambian si otro modelo trae las etiquetas en otro orden.
        foreach (var row in Rows)
            _savedActions.TryAdd(row.Label, row.Action.Id);
        Save();
        return new RobotControl(
            Connection(),
            Rows.ToDictionary(row => row.Label, row => row.Action.Id),
            MinConfidence,
            SelectedLowConfidence.Value);
    }

    /// <summary>La predicción ya envió órdenes al robot: está conectado.</summary>
    public void MarkConnected()
    {
        if (Status.IsRobotConnected) return;
        Status.IsRobotConnected = true;
        _probed = true;
        UpdateStatus();
    }

    /// <summary>Comprueba si el robot de la IP escrita responde y actualiza la barra lateral. Sin IP válida, no está conectado.</summary>
    private async Task ProbeAsync()
    {
        if (_probing)
        {
            _probeAgain = true;
            return;
        }
        if (IsTesting) return;
        var ip = Ip.Trim();
        if (!IsValidIp(ip))
        {
            Status.IsRobotConnected = false;
            UpdateStatus();
            return;
        }
        _probing = true;
        try
        {
            var reachable = await _gateway.IsReachableAsync(ip, CancellationToken.None);
            // Si la IP cambió mientras se comprobaba, este resultado ya no vale.
            if (ip != Ip.Trim() || IsTesting) return;
            Status.IsRobotConnected = reachable;
            _probed = true;
            UpdateStatus();
        }
        finally
        {
            _probing = false;
        }
        if (_probeAgain)
        {
            _probeAgain = false;
            await ProbeAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanTest))]
    private Task TestConnectionAsync() =>
        RunTestAsync(RobotAction.Stop, $"Conectando con {Ip.Trim()}…", "Conexión correcta; el robot está detenido.");

    [RelayCommand(CanExecute = nameof(CanTest))]
    private Task TestActionAsync(RobotActionRow? row) => row is null
        ? Task.CompletedTask
        : RunTestAsync(row.Action, $"{row.Action.DisplayName} durante {TestSeconds:0} s…",
            row.Action == RobotAction.Stop
                ? "Conexión correcta; el robot está detenido."
                : $"«{row.Action.DisplayName}» funcionó durante {TestSeconds:0} s y el robot se detuvo.");

    [RelayCommand(CanExecute = nameof(CanTest))]
    private Task StopRobotAsync() => RunTestAsync(RobotAction.Stop, "Deteniendo el robot…", "Robot detenido.");

    private async Task RunTestAsync(RobotAction action, string progress, string success)
    {
        if (ConnectionError() is { } error)
        {
            ShowMessage(error, isError: true);
            return;
        }
        IsTesting = true;
        ShowMessage(progress);
        try
        {
            var seconds = action == RobotAction.Stop ? 0 : TestSeconds;
            var outcome = await _gateway.TestAsync(Connection(), action.Id, seconds, CancellationToken.None);
            Status.IsRobotConnected = outcome.Succeeded;
            _probed = true;
            ShowMessage(outcome.Succeeded ? success : outcome.Message, isError: !outcome.Succeeded);
        }
        catch (Exception ex)
        {
            Status.IsRobotConnected = false;
            ShowMessage($"Error al probar el robot: {ex.Message}", isError: true);
        }
        finally
        {
            IsTesting = false;
            UpdateStatus();
        }
    }

    private string? ConnectionError() =>
        string.IsNullOrWhiteSpace(Ip) ? "Escribe la IP del robot: aparece en su pantalla al encenderlo."
        : !IsValidIp(Ip) ? $"«{Ip.Trim()}» no es una IP válida. Debe tener la forma 192.168.1.20."
        : null;

    private RobotConnection Connection() => new(SelectedModel.Id, Ip.Trim(), Speed, TurnSpeed);

    /// <summary>Solo IPv4 con sus cuatro números: <see cref="IPAddress.TryParse(string, out IPAddress)"/> también acepta «1».</summary>
    private static bool IsValidIp(string text)
    {
        text = text.Trim();
        return text.Split('.').Length == 4
               && IPAddress.TryParse(text, out var address)
               && address.AddressFamily == AddressFamily.InterNetwork;
    }

    private void SaveAndRefreshStatus()
    {
        Save();
        UpdateStatus();
    }

    private void Save()
    {
        if (_loading) return;
        var robot = new RobotSettings(
            IsEnabled, SelectedModel.Id, Ip.Trim(), Speed, TurnSpeed, MinConfidence, SelectedLowConfidence.Value,
            new Dictionary<string, string>(_savedActions));
        _settings.Save(_settings.Load() with { Robot = robot });
    }

    /// <summary>Texto y punto del robot en la barra lateral: verde solo si respondió en la última comprobación.</summary>
    private void UpdateStatus() =>
        Status.RobotDetail = Status.IsRobotConnected ? "Conectado"
            : !IsEnabled ? "Desactivado"
            : !IsValidIp(Ip) ? "Sin IP"
            : _probed ? "Sin respuesta"
            : "Comprobando…";

    private void ShowMessage(string text, bool isError = false)
    {
        Message = text;
        IsError = isError;
    }
}
