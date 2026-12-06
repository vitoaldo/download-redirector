using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using download_redirector.Services;
using download_redirector.UI;

namespace download_redirector;

internal static class Program
{
    // Prioridade de I/O de background do kernel32 para ceder disco ao usuário no Windows.
    private const uint PROCESS_MODE_BACKGROUND_BEGIN = 0x00100000;

    [SupportedOSPlatform("windows")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(nint handle, uint priorityClass);

    [STAThread]
    private static int Main(string[] args)
    {
        long startTimestamp = Stopwatch.GetTimestamp();
        bool runOnce = false;
        string? configPath = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--help":
                case "-h":
                    Console.WriteLine("Uso: download-redirector [--once] [--config <arquivo>] [--version]");
                    return 0;

                case "--version":
                    Console.WriteLine($"download-redirector {GetVersion()}");
                    return 0;

                case "--once":
                    runOnce = true;
                    break;

                case "--config" when i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    configPath = args[++i];
                    break;

                default:
                    Console.Error.WriteLine($"Argumento inválido: {args[i]}");
                    Console.Error.WriteLine("Uso: download-redirector [--once] [--config <arquivo>] [--version]");
                    return 2;
            }
        }

        bool explicitConfig = !string.IsNullOrWhiteSpace(configPath);
        var logger = new AppLogger(writeToStderr: runOnce);
        var configStore = new ConfigStore(
            configPath: explicitConfig ? Path.GetFullPath(configPath!) : null,
            initializeIfMissing: !explicitConfig,
            logger: logger);

        if (runOnce)
        {
            ApplyLowPriority(logger);
            try
            {
                var settings = configStore.Load()!;
                if (configStore.CreatedDefaultsOnLastLoad)
                {
                    logger.Warn($"Nenhuma configuração salva em '{configStore.ConfigPath}'. Abra o aplicativo para revisar e salvar as regras, ou informe --config <arquivo>.");
                    return 0;
                }

                new Organizer(logger).OrganizeOnce(settings);
                return 0;
            }
            catch (Exception ex)
            {
                logger.Error($"Falha ao executar com configuração '{configStore.ConfigPath}'.", ex);
                return 1;
            }
        }

        using var singleInstance = SingleInstanceGuard.TryAcquire(
            configStore.ConfigPath,
            useDefaultLockName: !explicitConfig,
            logger: logger);

        if (singleInstance is null)
        {
            // Já existe instância ativa: sinal "SHOW" enviado para abrir Configurações.
            return 0;
        }

        ApplyLowPriority(logger);
        var organizer = new Organizer(logger);
        App.ConfigureRuntime(new App.AppRuntime(configStore, organizer, logger, singleInstance, startTimestamp));

        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            Dispatcher.UIThread.Post(() =>
                (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
        });

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            logger.Error("Erro fatal na interface do aplicativo.", ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { RenderingMode = [X11RenderingMode.Software] })
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] })
            .LogToTrace();

    private static void ApplyLowPriority(AppLogger logger)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.PriorityClass = ProcessPriorityClass.Idle;

            if (OperatingSystem.IsWindows() &&
                !SetPriorityClass(process.Handle, PROCESS_MODE_BACKGROUND_BEGIN))
            {
                int error = Marshal.GetLastPInvokeError();
                logger.Warn($"Não foi possível ativar modo Background I/O do Windows (erro Win32 {error}).");
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"Não foi possível ajustar a prioridade do processo para Idle: {ex.Message}");
        }
    }

    private static string GetVersion()
    {
        var infoVersion = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            int plusIndex = infoVersion.IndexOf('+');
            return plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion;
        }

        return typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
