using download_redirector.Models;

namespace download_redirector.Services;

public sealed class Organizer
{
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

    public Task RunAsync(Func<WatcherSettings> loadSettings, CancellationToken stoppingToken) =>
        RunAsync(loadSettings, OrganizeOnce, stoppingToken);

    internal async Task RunAsync(
        Func<WatcherSettings> loadSettings,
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

            try
            {
                var sourcePath = Environment.ExpandEnvironmentVariables(folder.SourcePath);
                var defaultTargetPath = string.IsNullOrWhiteSpace(folder.DefaultTargetPath)
                    ? Path.Combine(sourcePath, "Outros")
                    : Environment.ExpandEnvironmentVariables(folder.DefaultTargetPath);

                var root = Path.GetPathRoot(sourcePath);
                if (!string.IsNullOrEmpty(root))
                {
                    var driveInfo = new DriveInfo(root);
                    if (driveInfo.DriveType == DriveType.Removable && !driveInfo.IsReady)
                    {
                        _logger.Warn($"Disco removível não está pronto ou desconectado: {root}");
                        continue;
                    }
                }

                if (!Directory.Exists(sourcePath))
                {
                    _logger.Warn($"Pasta monitorada não encontrada: {sourcePath}");
                    continue;
                }

                var targetCache = new List<(string TargetPath, List<string> Extensions)>();
                if (folder.Targets is not null)
                {
                    foreach (var target in folder.Targets)
                    {
                        if (target is null || string.IsNullOrWhiteSpace(target.TargetPath) || target.Extensions is not { Count: > 0 })
                        {
                            continue;
                        }

                        var validExtensions = target.Extensions
                            .Where(static e => !string.IsNullOrWhiteSpace(e))
                            .Select(static e => e.Trim().ToLowerInvariant())
                            .ToList();

                        if (validExtensions.Count > 0)
                        {
                            targetCache.Add((
                                Environment.ExpandEnvironmentVariables(target.TargetPath),
                                validExtensions));
                        }
                    }
                }

                foreach (var file in Directory.EnumerateFiles(sourcePath))
                {
                    var extension = Path.GetExtension(file).ToLowerInvariant();
                    var fileName = Path.GetFileName(file);

                    if (extension is ".crdownload" or ".part" or ".tmp")
                    {
                        continue;
                    }

                    if (IsFileLocked(file))
                    {
                        continue;
                    }

                    string targetDirectoryPath = defaultTargetPath;
                    foreach (var target in targetCache)
                    {
                        if (target.Extensions.Contains(extension))
                        {
                            targetDirectoryPath = target.TargetPath;
                            break;
                        }
                    }

                    var targetFilePath = Path.Combine(targetDirectoryPath, fileName);

                    if (!Directory.Exists(targetDirectoryPath))
                    {
                        Directory.CreateDirectory(targetDirectoryPath);
                    }

                    if (File.Exists(targetFilePath))
                    {
                        var fileNameWithoutExt = Path.GetFileNameWithoutExtension(file);
                        targetFilePath = Path.Combine(
                            targetDirectoryPath,
                            $"{fileNameWithoutExt}_{DateTime.Now:yyyyMMddHHmmss}{extension}");
                    }

                    File.Move(file, targetFilePath);
                    _logger.Info($"Arquivo movido: {fileName} -> {targetDirectoryPath}");
                }
            }
            catch (DirectoryNotFoundException ex)
            {
                _logger.Warn($"Diretório desconectado durante a varredura ({folder.SourcePath}): {ex.Message}");
            }
            catch (IOException ex)
            {
                _logger.Warn($"Erro de I/O na pasta ({folder.SourcePath}): {ex.Message}");
            }
            catch (Exception ex)
            {
                _logger.Error($"Erro inesperado ao organizar a pasta: {folder.SourcePath}", ex);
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
