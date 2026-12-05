using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using download_redirector.Services;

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

    private static async Task<int> Main(string[] args)
    {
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

        var logger = new AppLogger(writeToStderr: runOnce);
        ApplyLowPriority(logger);

        bool explicitConfig = !string.IsNullOrWhiteSpace(configPath);
        var configStore = new ConfigStore(
            configPath: explicitConfig ? Path.GetFullPath(configPath!) : null,
            initializeIfMissing: !explicitConfig,
            logger: logger);

        var organizer = new Organizer(logger);

        if (runOnce)
        {
            try
            {
                var settings = explicitConfig
                    ? configStore.Load()
                    : configStore.LoadOrInitialize();
                organizer.OrganizeOnce(settings);
                return 0;
            }
            catch (Exception ex)
            {
                logger.Error($"Falha ao executar com configuração '{configStore.ConfigPath}'.", ex);
                return 1;
            }
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            cts.Cancel();
        });

        try
        {
            await organizer.RunAsync(configStore.LoadForCycle, cts.Token);
            return 0;
        }
        catch (Exception ex)
        {
            logger.Error("Erro fatal na execução do Organizer.", ex);
            return 1;
        }
    }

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
