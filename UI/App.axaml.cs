using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using download_redirector.Services;
using Tmds.DBus.Protocol;

namespace download_redirector.UI;

public sealed class App : Application
{
    private static AppRuntime? _runtime;

    private WindowIcon? _appIcon;
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _statusItem;
    private NativeMenuItem? _togglePauseItem;
    private SettingsWindow? _settingsWindow;
    private CancellationTokenSource? _shutdownCts;
    private Task? _organizerTask;
    private bool _awaitingFirstRunSave;
    private bool _themeLoaded;
    private bool _hasInitialConfigError;

    internal sealed record AppRuntime(
        ConfigStore ConfigStore,
        Organizer Organizer,
        AppLogger Logger,
        SingleInstanceGuard SingleInstance,
        long StartTimestamp);

    internal static void ConfigureRuntime(AppRuntime runtime) => _runtime = runtime;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _runtime is not null)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.ShutdownRequested += OnShutdownRequested;

            InitializeInitialState();
            SetupTrayIcon(desktop);
            StartBackgroundServices(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void InitializeInitialState()
    {
        var runtime = _runtime!;
        try
        {
            runtime.ConfigStore.Load();
            if (runtime.ConfigStore.HasNoSavedConfig)
            {
                runtime.Organizer.Pause();
                _awaitingFirstRunSave = true;
                runtime.Logger.Info("Primeira execução: organização pausada até o usuário revisar e salvar as regras.");
            }
        }
        catch (Exception ex)
        {
            _hasInitialConfigError = true;
            runtime.Logger.Error($"Configuração inválida ao iniciar ('{runtime.ConfigStore.ConfigPath}'); aguardando correção sem sobrescrever.", ex);
        }
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var runtime = _runtime!;

        _statusItem = new NativeMenuItem { IsEnabled = false };
        _togglePauseItem = new NativeMenuItem();
        _togglePauseItem.Click += OnTogglePauseClick;

        var settingsItem = new NativeMenuItem("Configurações...");
        settingsItem.Click += (_, _) => ShowSettingsWindow();

        var openConfigItem = new NativeMenuItem("Abrir arquivo de configuração");
        openConfigItem.Click += (_, _) => OpenConfigFile();

        var exitItem = new NativeMenuItem("Sair");
        exitItem.Click += (_, _) => desktop.Shutdown();

        var menu = new NativeMenu();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_togglePauseItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(openConfigItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        using var iconStream = AssetLoader.Open(new Uri("avares://download-redirector/Assets/tray-icon.png"));
        _appIcon = new WindowIcon(iconStream);
        _trayIcon = new TrayIcon
        {
            Icon = _appIcon,
            // Mantido fixo porque o Avalonia deriva o Id/Title do SNI desse texto (KDE salva preferências pelo Id).
            ToolTipText = "Download Redirector",
            Menu = menu,
            IsVisible = true
        };
        _trayIcon.Clicked += (_, _) => ShowSettingsWindow();

        UpdateTrayState();
        TrayIcon.SetIcons(this, [_trayIcon]);

        var elapsedMs = Stopwatch.GetElapsedTime(runtime.StartTimestamp).TotalMilliseconds;
        runtime.Logger.Info($"Bandeja inicializada em {elapsedMs:F0} ms.");
    }

    private void StartBackgroundServices(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var runtime = _runtime!;
        _shutdownCts = new CancellationTokenSource();

        _organizerTask = Task.Run(async () =>
        {
            try
            {
                await runtime.Organizer.RunAsync(
                    () => runtime.ConfigStore.Load(fallbackToLastValid: true),
                    _shutdownCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                runtime.Logger.Error("Erro fatal no loop do organizador.", ex);
            }
        });

        runtime.SingleInstance.StartListening(() => Dispatcher.UIThread.Post(ShowSettingsWindow));

        if (_awaitingFirstRunSave || _hasInitialConfigError)
        {
            Dispatcher.UIThread.Post(ShowSettingsWindow);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            _ = Task.Run(async () =>
            {
                bool trayAvailable = await IsLinuxTrayAvailableAsync(runtime.Logger).ConfigureAwait(false);
                if (!trayAvailable)
                {
                    runtime.Logger.Info("Nenhuma bandeja StatusNotifierWatcher detectada; abrindo Configurações.");
                    Dispatcher.UIThread.Post(ShowSettingsWindow);
                }
            });
        }
    }

    private void OnTogglePauseClick(object? sender, EventArgs e)
    {
        var runtime = _runtime!;
        if (runtime.Organizer.IsPaused)
        {
            if (_awaitingFirstRunSave)
            {
                ShowSettingsWindow();
                return;
            }

            runtime.Organizer.Resume();
            runtime.Organizer.NotifySettingsChanged();
            runtime.Logger.Info("Organização retomada pela bandeja.");
        }
        else
        {
            runtime.Organizer.Pause();
            runtime.Logger.Info("Organização pausada pela bandeja.");
        }

        UpdateTrayState();
    }

    private void UpdateTrayState()
    {
        if (_runtime is null || _statusItem is null || _togglePauseItem is null)
            return;

        bool paused = _runtime.Organizer.IsPaused;
        _statusItem.Header = paused ? "Status: Pausado" : "Status: Ativo";
        _togglePauseItem.Header = paused ? "Retomar" : "Pausar";
    }

    private void ShowSettingsWindow()
    {
        if (_runtime is null) return;

        if (_settingsWindow is not null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
                _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.Show();
            _settingsWindow.Activate();
            return;
        }

        if (!_themeLoaded)
        {
            Styles.Add(new FluentTheme());
            _themeLoaded = true;
        }

        var window = new SettingsWindow(
            _runtime.ConfigStore,
            isFirstRunPaused: _awaitingFirstRunSave,
            onOpenConfigFile: OpenConfigFile,
            onSavedOrReloaded: OnSettingsSavedOrReloaded)
        {
            Icon = _appIcon
        };

        window.Closed += OnSettingsWindowClosed;
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    private void OnSettingsWindowClosed(object? sender, EventArgs e)
    {
        if (sender is SettingsWindow window)
        {
            window.Closed -= OnSettingsWindowClosed;
        }

        _settingsWindow = null;
    }

    private void OnSettingsSavedOrReloaded(bool wasExplicitSave)
    {
        if (_runtime is null) return;

        _hasInitialConfigError = false;
        if (wasExplicitSave && _awaitingFirstRunSave)
        {
            _awaitingFirstRunSave = false;
            _runtime.Organizer.Resume();
            _runtime.Logger.Info("Primeira configuração salva: organização ativada.");
        }

        _runtime.Organizer.NotifySettingsChanged();
        UpdateTrayState();
    }

    private void OpenConfigFile()
    {
        if (_runtime is null) return;

        var path = _runtime.ConfigStore.ConfigPath;
        if (!File.Exists(path))
        {
            _runtime.Logger.Warn($"Arquivo de configuração ainda não existe em '{path}'.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _runtime.Logger.Warn($"Não foi possível abrir '{path}' no editor padrão: {ex.Message}");
        }
    }

    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        _shutdownCts?.Cancel();
        try
        {
            _organizerTask?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is OperationCanceledException or AggregateException)
        {
            _runtime?.Logger.Warn($"Encerramento do organizador finalizado com atraso: {ex.Message}");
        }

        _shutdownCts?.Dispose();
        TrayIcon.SetIcons(this, null);
        _trayIcon?.Dispose();
        _trayIcon = null;
        _runtime?.SingleInstance.Dispose();
    }

    private static async Task<bool> IsLinuxTrayAvailableAsync(AppLogger logger)
    {
        var address = DBusAddress.Session;
        if (string.IsNullOrEmpty(address)) return false;

        try
        {
            using var connection = new DBusConnection(address);
            await connection.ConnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            var message = BuildNameHasOwnerMessage(connection, "org.kde.StatusNotifierWatcher");

            return await connection.CallMethodAsync(
                message,
                static (Message msg, object? _) => msg.GetBodyReader().ReadBool(),
                null).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.Warn($"Não foi possível consultar StatusNotifierWatcher no D-Bus: {ex.Message}");
            return false;
        }
    }

    private static MessageBuffer BuildNameHasOwnerMessage(DBusConnection connection, string busName)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(
            destination: "org.freedesktop.DBus",
            path: "/org/freedesktop/DBus",
            @interface: "org.freedesktop.DBus",
            member: "NameHasOwner",
            signature: "s");
        writer.WriteString(busName);
        return writer.CreateMessage();
    }
}
