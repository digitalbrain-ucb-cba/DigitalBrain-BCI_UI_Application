using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using DigitalBrain.UI.Services.Hardware;
using DigitalBrain.UI.Services.Backend;
using DigitalBrain.UI.Services.Dialogs;
using DigitalBrain.UI.Services.Navigation;
using DigitalBrain.UI.Services.Shell;
using DigitalBrain.UI.Services.Signal;
using DigitalBrain.UI.Services.Storage;
using DigitalBrain.UI.Services.Theme;
using DigitalBrain.UI.UseCases;
using DigitalBrain.UI.UseCases.Ports;
using DigitalBrain.UI.ViewModels;
using DigitalBrain.UI.Views;

namespace DigitalBrain.UI;

public partial class App : Application
{
    private readonly IServiceProvider _serviceProvider;

    public App()
    {
        var services = new ServiceCollection();

        // Servicios base de infraestructura y hardware (reutilizables)
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<IBackendEnvironment, BackendEnvironment>();
        services.AddSingleton<ICaptureService, ConDumpCaptureService>();
        services.AddSingleton<IHeadsetDetector, WindowsHeadsetDetector>();
        services.AddSingleton<IBackendBridge>(sp =>
        {
            var environment = sp.GetRequiredService<IBackendEnvironment>();
            return new PythonCliBridge(environment.PythonExecutable, environment.BackendRoot);
        });
        services.AddSingleton<ICaptureGateway, PythonCliCaptureGateway>();
        services.AddSingleton<IRealtimeGateway, PythonCliRealtimeGateway>();
        services.AddSingleton<ISignalMonitorGateway, PythonCliMonitorGateway>();
        services.AddSingleton<IRobotGateway, PythonCliRobotGateway>();
        services.AddSingleton<IRecordingPlayback, FileRecordingPlayback>();
        services.AddSingleton<ISessionLog, JsonlSessionLog>();
        services.AddSingleton<IDataCatalog, FileSystemDataCatalog>();
        services.AddSingleton<IModelStore, FileSystemModelStore>();
        services.AddSingleton<IRecordingRepository, FileSystemRecordingRepository>();
        services.AddSingleton<SignalRingBuffer>();
        services.AddSingleton<IDialogService, WpfDialogService>();
        services.AddSingleton<IThemeService, ThemeService>();

        // Casos de uso
        services.AddTransient<RecordSessionUseCase>();
        services.AddTransient<TrainModelUseCase>();

        // Servicio de navegación entre vistas
        services.AddSingleton<Func<Type, BaseViewModel>>(sp => viewModelType => (BaseViewModel)sp.GetRequiredService(viewModelType));
        services.AddSingleton<INavigationService, NavigationService>();

        // ViewModels y Ventana Principal
        services.AddSingleton<SystemStatusViewModel>();
        services.AddSingleton<HomeViewModel>();
        // Singletons: una captura sigue en curso aunque se cambie de pestaña.
        services.AddSingleton<CaptureViewModel>();
        services.AddSingleton<TrainingViewModel>();
        services.AddSingleton<DatabaseViewModel>();
        services.AddSingleton<RobotControlViewModel>();
        services.AddSingleton<RealtimeViewModel>();
        services.AddSingleton<OscilloscopeViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        _serviceProvider = services.BuildServiceProvider();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settingsStore = _serviceProvider.GetRequiredService<ISettingsStore>();
        var userSettings = settingsStore.Load();
        if (userSettings.SampleRateHz > 0)
        {
            DigitalBrain.UI.Models.AcquisitionParameters.SampleRateHz = userSettings.SampleRateHz;
        }

        // Antes de mostrar nada: las pantallas leen las carpetas con la organización por sujeto.
        LegacyDataMigration.Run(_serviceProvider.GetRequiredService<IBackendEnvironment>());

        var themeService = _serviceProvider.GetRequiredService<IThemeService>();
        themeService.Apply(themeService.Current);

        var status = _serviceProvider.GetRequiredService<SystemStatusViewModel>();
        var backendEnv = _serviceProvider.GetRequiredService<IBackendEnvironment>();
        status.RefreshModel(_serviceProvider.GetRequiredService<IModelStore>().GetAllModels().FirstOrDefault()?.FilePath);
        // Lee la configuración del robot para que la barra lateral muestre su estado desde el inicio.
        _serviceProvider.GetRequiredService<RobotControlViewModel>();

        var detector = _serviceProvider.GetRequiredService<IHeadsetDetector>();
        detector.StartMonitoring();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        _serviceProvider.GetRequiredService<INavigationService>().NavigateTo<HomeViewModel>();
        mainWindow.Show();

        var backendRoot = backendEnv.BackendRoot;
        _ = Task.Run(() => DesktopShortcut.Ensure(backendRoot));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider.GetRequiredService<IHeadsetDetector>().StopMonitoring();
        // La predicción no tiene duración: sin esto, Python y el capturador seguirían abiertos con el casco ocupado.
        _serviceProvider.GetRequiredService<RealtimeViewModel>().Stop();
        _serviceProvider.GetRequiredService<OscilloscopeViewModel>().Stop();
        base.OnExit(e);
    }
}
