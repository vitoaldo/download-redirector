using download_redirector.Models;

namespace download_redirector.Services;

public sealed class Organizer
{
    /// <summary>
    /// Tempo mínimo sem modificação antes de mover um arquivo, evitando mover downloads em andamento (Windows e Linux).
    /// </summary>
    public static readonly TimeSpan RecentFileAgeLimit = TimeSpan.FromSeconds(60);

    private static readonly EnumerationOptions FileEnumerationOptions = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
    };

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly string[] TemporaryExtensions =
    [
        ".crdownload",
        ".part",
        ".tmp",
        ".opdownload",
        ".download",
        ".!qb",
        ".aria2"
    ];

    private static readonly HashSet<string> TemporaryExtensionSet =
        new(TemporaryExtensions, StringComparer.OrdinalIgnoreCase);

    private readonly AppLogger _logger;
    private readonly Lock _wakeLock = new();
    private CancellationTokenSource? _wakeCts;
    private bool _settingsDirty;
    private bool _isPaused;

    public bool IsPaused => Volatile.Read(ref _isPaused);

    public Organizer(AppLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Pause() => Volatile.Write(ref _isPaused, true);
    public void Resume() => Volatile.Write(ref _isPaused, false);

    public void NotifySettingsChanged()
    {
        lock (_wakeLock)
        {
            _settingsDirty = true;
            _wakeCts?.Cancel();
        }
    }

    public Task RunAsync(Func<WatcherSettings?> loadSettings, CancellationToken stoppingToken) =>
        RunAsync(loadSettings, OrganizeOnce, stoppingToken);

    internal async Task RunAsync(
        Func<WatcherSettings?> loadSettings,
        Action<WatcherSettings> executeCycle,
        CancellationToken stoppingToken)
    {
        ArgumentNullException.ThrowIfNull(loadSettings);
        ArgumentNullException.ThrowIfNull(executeCycle);
        _logger.Info("Organizer iniciado.");

        int lastIntervalMinutes = WatcherSettings.DefaultIntervalMinutes;

        while (!stoppingToken.IsCancellationRequested)
        {
            lock (_wakeLock)
            {
                _settingsDirty = false;
            }

            WatcherSettings? settings = null;
            try
            {
                settings = loadSettings();
                if (settings is not null)
                {
                    lastIntervalMinutes = ResolveIntervalMinutes(settings.ExecutionIntervalMinutes);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("Falha ao carregar configurações; ciclo pulado.", ex);
            }

            if (settings is not null && !IsPaused)
            {
                try
                {
                    executeCycle(settings);
                }
                catch (Exception ex)
                {
                    _logger.Error("Erro inesperado no ciclo de organização; continuando no próximo ciclo.", ex);
                }
            }

            if (!await WaitNextCycleAsync(TimeSpan.FromMinutes(lastIntervalMinutes), stoppingToken).ConfigureAwait(false))
            {
                break;
            }
        }

        _logger.Info("Organizer encerrado.");
    }

    private int ResolveIntervalMinutes(int configuredMinutes)
    {
        if (configuredMinutes < WatcherSettings.MinIntervalMinutes)
        {
            _logger.Warn(
                $"ExecutionIntervalMinutes inválido ({configuredMinutes}); usando padrão de {WatcherSettings.DefaultIntervalMinutes} min.");
            return WatcherSettings.DefaultIntervalMinutes;
        }

        if (configuredMinutes > WatcherSettings.MaxIntervalMinutes)
        {
            _logger.Warn(
                $"ExecutionIntervalMinutes ({configuredMinutes}) excede o máximo de {WatcherSettings.MaxIntervalMinutes} min; ajustado para {WatcherSettings.MaxIntervalMinutes} min.");
            return WatcherSettings.MaxIntervalMinutes;
        }

        return configuredMinutes;
    }

    public void OrganizeOnce(WatcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var foldersToWatch = settings.Folders ?? [];

        foreach (var folder in foldersToWatch)
        {
            if (folder is null)
            {
                _logger.Warn("Entrada nula ignorada em Folders.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(folder.SourcePath))
            {
                _logger.Warn("Pasta monitorada sem SourcePath ignorada.");
                continue;
            }

            OrganizeFolder(folder);
        }
    }

    private void OrganizeFolder(WatchedFolder folder)
    {
        try
        {
            if (!ConfigStore.TryResolvePath(folder.SourcePath, out var normalizedSourceDir, out var sourceError))
            {
                _logger.Warn($"Pasta monitorada ignorada ({sourceError})");
                return;
            }

            string defaultTargetPath;
            if (string.IsNullOrWhiteSpace(folder.DefaultTargetPath))
            {
                defaultTargetPath = Path.Combine(normalizedSourceDir, "Outros");
            }
            else if (!ConfigStore.TryResolvePath(folder.DefaultTargetPath, out defaultTargetPath, out var defaultError))
            {
                _logger.Warn($"Pasta '{folder.SourcePath}' ignorada: DefaultTargetPath inválido ({defaultError})");
                return;
            }

            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(normalizedSourceDir);
                if (!string.IsNullOrEmpty(root) && root.Length >= 2 && root[1] == ':')
                {
                    var driveInfo = new DriveInfo(root);
                    if (driveInfo.DriveType == DriveType.Removable && !driveInfo.IsReady)
                    {
                        _logger.Warn($"Disco removível não está pronto ou desconectado: {root}");
                        return;
                    }
                }
            }

            if (!Directory.Exists(normalizedSourceDir))
            {
                _logger.Warn($"Pasta monitorada não encontrada: {normalizedSourceDir}");
                return;
            }

            var targetCache = BuildTargetCache(folder.SourcePath, folder.Targets);
            var files = Directory.EnumerateFiles(normalizedSourceDir, "*", FileEnumerationOptions).ToList();
            var existingNames = new HashSet<string>(
                files.Select(Path.GetFileName).OfType<string>(),
                StringComparer.OrdinalIgnoreCase);

            foreach (var file in files)
            {
                try
                {
                    ProcessFile(file, normalizedSourceDir, defaultTargetPath, targetCache, existingNames);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.Warn($"Não foi possível mover '{Path.GetFileName(file)}': {ex.Message}");
                }
                catch (Exception ex)
                {
                    _logger.Error($"Erro inesperado ao processar '{Path.GetFileName(file)}'.", ex);
                }
            }
        }
        catch (DirectoryNotFoundException ex)
        {
            _logger.Warn($"Diretório inacessível durante a varredura ({folder.SourcePath}): {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warn($"Erro ao acessar a pasta '{folder.SourcePath}': {ex.Message}");
        }
        catch (Exception ex)
        {
            _logger.Error($"Erro inesperado ao organizar a pasta: {folder.SourcePath}", ex);
        }
    }

    private void ProcessFile(
        string file,
        string normalizedSourceDir,
        string defaultTargetPath,
        List<(string? TargetPath, HashSet<string> Extensions)> targetCache,
        HashSet<string> existingNames)
    {
        var fileName = Path.GetFileName(file);
        if (string.IsNullOrEmpty(fileName) || fileName.StartsWith('.'))
        {
            return;
        }

        var extension = Path.GetExtension(file);
        if (TemporaryExtensionSet.Contains(extension) || HasTemporarySibling(file, fileName, existingNames))
        {
            return;
        }

        var fileInfo = new FileInfo(file);
        if (!fileInfo.Exists || DateTime.UtcNow - fileInfo.LastWriteTimeUtc < RecentFileAgeLimit)
        {
            return;
        }

        if (OperatingSystem.IsWindows() && IsFileLocked(file))
        {
            return;
        }

        string targetDirectoryPath = defaultTargetPath;
        foreach (var target in targetCache)
        {
            if (target.Extensions.Contains(extension))
            {
                if (target.TargetPath is null)
                {
                    // Regra com destino inválido: mantém o arquivo na origem em vez de desviá-lo para o destino padrão.
                    return;
                }

                targetDirectoryPath = target.TargetPath;
                break;
            }
        }

        if (string.Equals(normalizedSourceDir, targetDirectoryPath, PathComparison))
        {
            return;
        }

        Directory.CreateDirectory(targetDirectoryPath);
        var targetFilePath = ResolveUniqueTargetPath(targetDirectoryPath, fileName);

        File.Move(file, targetFilePath, overwrite: false);
        _logger.Info($"Arquivo movido: {fileName} -> {targetFilePath}");
    }

    private List<(string? TargetPath, HashSet<string> Extensions)> BuildTargetCache(string sourceLabel, List<TargetFolder>? targets)
    {
        var cache = new List<(string? TargetPath, HashSet<string> Extensions)>();
        if (targets is null)
        {
            return cache;
        }

        foreach (var target in targets)
        {
            if (target is null || target.Extensions is not { Count: > 0 })
            {
                continue;
            }

            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in target.Extensions)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                var trimmed = raw.Trim();
                extensions.Add(trimmed.StartsWith('.') ? trimmed : "." + trimmed);
            }

            if (extensions.Count == 0)
            {
                continue;
            }

            if (!ConfigStore.TryResolvePath(target.TargetPath, out var resolvedTarget, out var targetError))
            {
                _logger.Warn($"Regra ignorada em '{sourceLabel}': TargetPath inválido ({targetError})");
                cache.Add((null, extensions));
                continue;
            }

            cache.Add((resolvedTarget, extensions));
        }

        return cache;
    }

    private static bool HasTemporarySibling(string filePath, string fileName, HashSet<string> existingNames)
    {
        foreach (var suffix in TemporaryExtensions)
        {
            if (existingNames.Contains(fileName + suffix) ||
                (OperatingSystem.IsWindows() && File.Exists(filePath + suffix)))
            {
                return true;
            }
        }

        return false;
    }

    private static string ResolveUniqueTargetPath(string targetDirectoryPath, string fileName)
    {
        var candidate = Path.Combine(targetDirectoryPath, fileName);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);

        for (int counter = 1; ; counter++)
        {
            candidate = Path.Combine(targetDirectoryPath, $"{nameWithoutExt} ({counter}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private async Task<bool> WaitNextCycleAsync(TimeSpan interval, CancellationToken stoppingToken)
    {
        CancellationTokenSource wakeCts;
        lock (_wakeLock)
        {
            if (stoppingToken.IsCancellationRequested)
            {
                return false;
            }

            if (_settingsDirty)
            {
                _settingsDirty = false;
                return true;
            }

            _wakeCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            wakeCts = _wakeCts;
        }

        try
        {
            await Task.Delay(interval, wakeCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            lock (_wakeLock)
            {
                if (ReferenceEquals(_wakeCts, wakeCts))
                {
                    _wakeCts = null;
                }
            }

            wakeCts.Dispose();
        }
    }

    private static bool IsFileLocked(string filePath)
    {
        try
        {
            using var stream = new FileInfo(filePath).Open(FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }
}
