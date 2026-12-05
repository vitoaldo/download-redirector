using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using download_redirector.Models;

namespace download_redirector.Services;

public sealed partial class ConfigStore
{
    private readonly AppLogger? _logger;
    private readonly string? _legacyConfigPath;
    private readonly bool _initializeIfMissing;
    private readonly string? _homeOverride;
    private readonly string? _xdgConfigHomeOverride;
    private readonly Lock _sync = new();

    private WatcherSettings? _lastValidSettings;
    private (DateTime WriteTimeUtc, long Length)? _cachedStamp;
    private (DateTime WriteTimeUtc, long Length)? _lastErrorStamp;
    private bool _missingLogged;

    public string ConfigPath { get; }

    [GeneratedRegex(@"\$(?:\{(?<name>[A-Za-z_][A-Za-z0-9_]*)\}|(?<name>[A-Za-z_][A-Za-z0-9_]*))")]
    private static partial Regex UnixEnvVarRegex();

    public ConfigStore(
        string? configPath = null,
        string? legacyConfigPath = null,
        bool initializeIfMissing = true,
        AppLogger? logger = null,
        string? homeOverride = null,
        string? xdgConfigHomeOverride = null)
    {
        _homeOverride = homeOverride;
        _xdgConfigHomeOverride = xdgConfigHomeOverride;
        _initializeIfMissing = initializeIfMissing;
        _logger = logger;

        bool usingDefaultPath = string.IsNullOrWhiteSpace(configPath);
        ConfigPath = usingDefaultPath
            ? GetDefaultConfigPath(homeOverride, xdgConfigHomeOverride)
            : Path.GetFullPath(configPath!);

        _legacyConfigPath = legacyConfigPath
            ?? (usingDefaultPath ? Path.Combine(AppContext.BaseDirectory, "appsettings.json") : null);
    }

    public WatcherSettings Load()
    {
        if (!File.Exists(ConfigPath))
        {
            throw new FileNotFoundException($"Arquivo de configuração não encontrado: {ConfigPath}", ConfigPath);
        }

        var json = File.ReadAllText(ConfigPath);
        var settings = WatcherSettings.FromJson(json);

        lock (_sync)
        {
            UpdateCacheLocked(settings);
        }

        return settings;
    }

    public WatcherSettings LoadOrInitialize()
    {
        if (File.Exists(ConfigPath))
        {
            return Load();
        }

        if (!string.IsNullOrWhiteSpace(_legacyConfigPath) && File.Exists(_legacyConfigPath))
        {
            var legacyJson = File.ReadAllText(_legacyConfigPath);
            var migrated = WatcherSettings.FromJson(legacyJson);
            WriteAtomically(ConfigPath, migrated);

            lock (_sync)
            {
                UpdateCacheLocked(migrated);
            }

            _logger?.Info($"Configuração migrada de '{_legacyConfigPath}' para '{ConfigPath}' (arquivo antigo preservado).");
            return migrated;
        }

        var defaults = CreateDefaultSettings(_homeOverride, _xdgConfigHomeOverride);
        WriteAtomically(ConfigPath, defaults);

        lock (_sync)
        {
            UpdateCacheLocked(defaults);
        }

        _logger?.Info($"Configuração padrão criada em '{ConfigPath}'.");
        return defaults;
    }

    /// <summary>
    /// Carrega configurações para um ciclo do daemon usando cache por mtime/tamanho.
    /// Se o arquivo no disco ficar inválido, registra o erro uma vez, nunca sobrescreve
    /// o arquivo e mantém a última configuração válida em memória (ou null se nunca carregou).
    /// </summary>
    public WatcherSettings? LoadForCycle()
    {
        lock (_sync)
        {
            if (_lastValidSettings is null && _initializeIfMissing && !File.Exists(ConfigPath))
            {
                try
                {
                    return LoadOrInitialize();
                }
                catch (Exception ex)
                {
                    _logger?.Error($"Falha ao inicializar configuração em '{ConfigPath}'.", ex);
                    return null;
                }
            }

            var fileInfo = new FileInfo(ConfigPath);
            if (!fileInfo.Exists)
            {
                if (!_missingLogged)
                {
                    _missingLogged = true;
                    _logger?.Warn(_lastValidSettings is not null
                        ? $"Arquivo de configuração não encontrado em '{ConfigPath}'; mantendo última configuração válida em memória."
                        : $"Arquivo de configuração não encontrado em '{ConfigPath}'; ciclo pulado.");
                }

                return _lastValidSettings;
            }

            _missingLogged = false;
            var currentStamp = (fileInfo.LastWriteTimeUtc, fileInfo.Length);

            if (_lastValidSettings is not null && _cachedStamp == currentStamp)
            {
                return _lastValidSettings;
            }

            try
            {
                var json = File.ReadAllText(ConfigPath);
                var settings = WatcherSettings.FromJson(json);
                _lastValidSettings = settings;
                _cachedStamp = currentStamp;
                _lastErrorStamp = null;
                return settings;
            }
            catch (Exception ex)
            {
                if (_lastErrorStamp != currentStamp)
                {
                    _lastErrorStamp = currentStamp;
                    _logger?.Error(
                        _lastValidSettings is not null
                            ? $"Configuração inválida em '{ConfigPath}'; mantendo última configuração válida em memória sem sobrescrever o arquivo."
                            : $"Configuração inválida em '{ConfigPath}'; ciclo pulado sem sobrescrever o arquivo.",
                        ex);
                }

                return _lastValidSettings;
            }
        }
    }

    public void Save(WatcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = Validate(settings, _homeOverride);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("Configuração inválida: " + string.Join(" ", errors));
        }

        WriteAtomically(ConfigPath, settings);

        lock (_sync)
        {
            UpdateCacheLocked(settings);
        }
    }

    public static IReadOnlyList<string> Validate(WatcherSettings settings, string? homeOverride = null)
    {
        var errors = new List<string>();
        if (settings is null)
        {
            errors.Add("Configuração nula.");
            return errors;
        }

        if (settings.ExecutionIntervalMinutes < WatcherSettings.MinIntervalMinutes ||
            settings.ExecutionIntervalMinutes > WatcherSettings.MaxIntervalMinutes)
        {
            errors.Add(
                $"O intervalo deve ficar entre {WatcherSettings.MinIntervalMinutes} e {WatcherSettings.MaxIntervalMinutes} minutos.");
        }

        if (settings.Folders is not { Count: > 0 })
        {
            errors.Add("Configure ao menos uma pasta monitorada.");
            return errors;
        }

        for (int i = 0; i < settings.Folders.Count; i++)
        {
            var folder = settings.Folders[i];
            int folderNum = i + 1;
            if (folder is null)
            {
                errors.Add($"Pasta #{folderNum}: entrada nula.");
                continue;
            }

            if (!TryResolvePath(folder.SourcePath, out _, out var sourceErr, homeOverride))
            {
                errors.Add($"Pasta #{folderNum} (Origem): {sourceErr}");
            }

            if (!string.IsNullOrWhiteSpace(folder.DefaultTargetPath) &&
                !TryResolvePath(folder.DefaultTargetPath, out _, out var defaultErr, homeOverride))
            {
                errors.Add($"Pasta #{folderNum} (Destino padrão): {defaultErr}");
            }

            if (folder.Targets is null)
            {
                continue;
            }

            for (int j = 0; j < folder.Targets.Count; j++)
            {
                var target = folder.Targets[j];
                int ruleNum = j + 1;
                if (target is null)
                {
                    errors.Add($"Pasta #{folderNum}, Regra #{ruleNum}: entrada nula.");
                    continue;
                }

                if (!TryResolvePath(target.TargetPath, out _, out var targetErr, homeOverride))
                {
                    errors.Add($"Pasta #{folderNum}, Regra #{ruleNum} (Destino): {targetErr}");
                }

                if (target.Extensions is null || !target.Extensions.Any(static e => !string.IsNullOrWhiteSpace(e)))
                {
                    errors.Add($"Pasta #{folderNum}, Regra #{ruleNum}: informe ao menos uma extensão.");
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Expande '~' e variáveis de ambiente e exige caminho totalmente qualificado.
    /// Caminhos relativos são rejeitados para nunca resolver contra o diretório atual.
    /// </summary>
    public static bool TryResolvePath(
        string? rawPath,
        out string resolvedPath,
        out string? error,
        string? homeOverride = null)
    {
        resolvedPath = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "caminho vazio.";
            return false;
        }

        var path = rawPath.Trim();

        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = GetUserHomeDirectory(homeOverride);
            if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home))
            {
                error = "não foi possível resolver '~' porque a pasta do usuário está indisponível.";
                return false;
            }

            if (path.Length == 1)
            {
                path = home;
            }
            else
            {
                var relativePart = path[2..]
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                path = Path.Combine(home, relativePart);
            }
        }
        else if (path.StartsWith('~'))
        {
            error = $"caminho relativo ou prefixo '~' não suportado: '{rawPath}'. Use '~/' ou um caminho absoluto.";
            return false;
        }

        path = Environment.ExpandEnvironmentVariables(path);
        if (!OperatingSystem.IsWindows() && path.Contains('$', StringComparison.Ordinal))
        {
            path = ExpandUnixEnvVars(path, homeOverride);
        }

        if (!Path.IsPathFullyQualified(path))
        {
            error = $"caminho relativo não permitido: '{rawPath}'. Use um caminho absoluto ou iniciado por '~/'.";
            return false;
        }

        try
        {
            resolvedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception ex)
        {
            error = $"caminho inválido '{rawPath}': {ex.Message}";
            return false;
        }
    }

    public static string GetUserHomeDirectory(string? homeOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(homeOverride))
        {
            return homeOverride;
        }

        if (!OperatingSystem.IsWindows())
        {
            var envHome = Environment.GetEnvironmentVariable("HOME");
            if (!string.IsNullOrWhiteSpace(envHome) && Path.IsPathFullyQualified(envHome))
            {
                return envHome;
            }
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public static string GetDefaultConfigPath(string? homeOverride = null, string? xdgConfigHomeOverride = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var root = string.IsNullOrWhiteSpace(appData) ? GetUserHomeDirectory(homeOverride) : appData;
            return Path.Combine(root, "DownloadRedirector", "config.json");
        }

        var configRoot = GetLinuxXdgConfigHome(homeOverride, xdgConfigHomeOverride);
        return Path.Combine(configRoot, "download-redirector", "config.json");
    }

    public static string GetDefaultDownloadsDirectory(string? homeOverride = null, string? xdgConfigHomeOverride = null)
    {
        var home = GetUserHomeDirectory(homeOverride);
        if (!OperatingSystem.IsWindows())
        {
            var xdgConfigDir = GetLinuxXdgConfigHome(homeOverride, xdgConfigHomeOverride);
            var userDirsPath = Path.Combine(xdgConfigDir, "user-dirs.dirs");
            var xdgDownloads = TryReadXdgDownloadDir(userDirsPath, home);
            if (!string.IsNullOrWhiteSpace(xdgDownloads))
            {
                return xdgDownloads;
            }
        }

        return Path.Combine(home, "Downloads");
    }

    public static WatcherSettings CreateDefaultSettings(string? homeOverride = null, string? xdgConfigHomeOverride = null)
    {
        var downloads = GetDefaultDownloadsDirectory(homeOverride, xdgConfigHomeOverride);
        List<string> executableExtensions = OperatingSystem.IsWindows()
            ? [".exe", ".msi", ".bat", ".cmd", ".ps1"]
            : [".AppImage", ".deb", ".rpm", ".flatpakref", ".sh"];

        return new WatcherSettings
        {
            ExecutionIntervalMinutes = WatcherSettings.DefaultIntervalMinutes,
            Folders =
            [
                new WatchedFolder
                {
                    SourcePath = downloads,
                    DefaultTargetPath = Path.Combine(downloads, "Outros"),
                    Targets =
                    [
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Documentos"),
                            Extensions = [".txt", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Videos"),
                            Extensions = [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Imagens"),
                            Extensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Musicas"),
                            Extensions = [".mp3", ".wav", ".flac", ".ogg", ".aac"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Executaveis"),
                            Extensions = executableExtensions
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Compactados"),
                            Extensions = [".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".zst"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Codigos"),
                            Extensions = [".cs", ".js", ".html", ".css", ".json", ".xml", ".py", ".cpp", ".c"]
                        },
                        new TargetFolder
                        {
                            TargetPath = Path.Combine(downloads, "Isos_e_Imagens"),
                            Extensions = [".iso", ".img", ".vdi", ".vmdk"]
                        }
                    ]
                }
            ]
        };
    }

    internal static string? TryReadXdgDownloadDir(string userDirsFilePath, string homeDir)
    {
        if (!File.Exists(userDirsFilePath) || string.IsNullOrWhiteSpace(homeDir) || !Path.IsPathFullyQualified(homeDir))
        {
            return null;
        }

        string normalizedHome = Path.TrimEndingDirectorySeparator(Path.GetFullPath(homeDir));

        foreach (var rawLine in File.ReadLines(userDirsFilePath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || !line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal))
            {
                continue;
            }

            var value = line["XDG_DOWNLOAD_DIR=".Length..].Trim();
            if (value.Length >= 2 && value.StartsWith('"') && value.EndsWith('"'))
            {
                value = value[1..^1];
            }

            if (value == "$HOME" || value == "$HOME/")
            {
                // Na especificação xdg-user-dirs, "$HOME" significa diretório desabilitado.
                return null;
            }

            if (value.StartsWith("$HOME/", StringComparison.Ordinal))
            {
                var suffix = UnescapeShellDoubleQuoted(value["$HOME/".Length..]);
                value = Path.Combine(normalizedHome, suffix);
            }
            else
            {
                value = UnescapeShellDoubleQuoted(value);
            }

            if (!Path.IsPathFullyQualified(value))
            {
                return null;
            }

            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            return string.Equals(normalized, normalizedHome, StringComparison.Ordinal) ? null : normalized;
        }

        return null;
    }

    private static string UnescapeShellDoubleQuoted(string input)
    {
        if (!input.Contains('\\', StringComparison.Ordinal))
        {
            return input;
        }

        var sb = new StringBuilder(input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            if (input[i] == '\\' && i + 1 < input.Length && input[i + 1] is '"' or '\\' or '$' or '`')
            {
                sb.Append(input[++i]);
            }
            else
            {
                sb.Append(input[i]);
            }
        }

        return sb.ToString();
    }

    private static string GetLinuxXdgConfigHome(string? homeOverride, string? xdgConfigHomeOverride)
    {
        var xdgConfig = !string.IsNullOrWhiteSpace(xdgConfigHomeOverride)
            ? xdgConfigHomeOverride
            : Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");

        if (!string.IsNullOrWhiteSpace(xdgConfig) && Path.IsPathFullyQualified(xdgConfig))
        {
            return xdgConfig;
        }

        return Path.Combine(GetUserHomeDirectory(homeOverride), ".config");
    }

    private static string ExpandUnixEnvVars(string path, string? homeOverride)
    {
        return UnixEnvVarRegex().Replace(path, match =>
        {
            var name = match.Groups["name"].Value;
            if (name == "HOME" && !string.IsNullOrWhiteSpace(homeOverride))
            {
                return homeOverride;
            }

            return Environment.GetEnvironmentVariable(name) ?? match.Value;
        });
    }

    private void WriteAtomically(string path, WatcherSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.WatcherSettings) + Environment.NewLine;
        var tempPath = Path.Combine(
            string.IsNullOrEmpty(directory) ? Path.GetTempPath() : directory,
            $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteTempFile(tempPath);
            throw;
        }
    }

    private void TryDeleteTempFile(string tempPath)
    {
        if (!File.Exists(tempPath))
        {
            return;
        }

        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex)
        {
            _logger?.Warn($"Não foi possível remover arquivo temporário '{tempPath}': {ex.Message}");
        }
    }

    private void UpdateCacheLocked(WatcherSettings settings)
    {
        _lastValidSettings = settings;
        _lastErrorStamp = null;
        _missingLogged = false;

        var info = new FileInfo(ConfigPath);
        _cachedStamp = info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
    }
}
