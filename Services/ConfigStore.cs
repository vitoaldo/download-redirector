using System.Text.Json;
using download_redirector.Models;

namespace download_redirector.Services;

public sealed class ConfigStore
{
    private readonly AppLogger? _logger;
    private readonly string? _legacyConfigPath;
    private readonly bool _initializeIfMissing;
    private readonly string? _homeOverride;
    private readonly Lock _sync = new();

    private WatcherSettings? _lastValidSettings;
    private string? _lastError;

    public string ConfigPath { get; }

    /// <summary>True quando a última carga usou padrões em memória porque ainda não há config salva (nem migrada).</summary>
    public bool CreatedDefaultsOnLastLoad { get; private set; }

    public ConfigStore(
        string? configPath = null,
        string? legacyConfigPath = null,
        bool initializeIfMissing = true,
        AppLogger? logger = null,
        string? homeOverride = null)
    {
        _homeOverride = homeOverride;
        _initializeIfMissing = initializeIfMissing;
        _logger = logger;

        bool useDefault = string.IsNullOrWhiteSpace(configPath);
        ConfigPath = useDefault ? GetDefaultConfigPath(homeOverride) : Path.GetFullPath(configPath!);
        _legacyConfigPath = legacyConfigPath ?? (useDefault ? Path.Combine(AppContext.BaseDirectory, "appsettings.json") : null);
    }

    public WatcherSettings? Load(bool fallbackToLastValid = false)
    {
        lock (_sync)
        {
            try
            {
                WatcherSettings settings;
                if (File.Exists(ConfigPath))
                {
                    settings = WatcherSettings.FromJson(File.ReadAllText(ConfigPath));
                }
                else if (!_initializeIfMissing || _lastValidSettings is not null)
                {
                    throw new FileNotFoundException($"Arquivo de configuração não encontrado: {ConfigPath}", ConfigPath);
                }
                else if (!string.IsNullOrWhiteSpace(_legacyConfigPath) && File.Exists(_legacyConfigPath))
                {
                    settings = WatcherSettings.FromJson(File.ReadAllText(_legacyConfigPath));
                    WriteAtomically(settings);
                    _logger?.Info($"Configuração migrada de '{_legacyConfigPath}' para '{ConfigPath}' (arquivo antigo preservado).");
                }
                else
                {
                    CreatedDefaultsOnLastLoad = true;
                    // Não grava no disco até o usuário salvar explicitamente (evita organizar Downloads após reinício).
                    return fallbackToLastValid ? null : CreateDefaultSettings(_homeOverride);
                }

                CreatedDefaultsOnLastLoad = false;
                _lastValidSettings = settings;
                _lastError = null;
                return settings;
            }
            catch (Exception ex) when (fallbackToLastValid)
            {
                if (!string.Equals(_lastError, ex.Message, StringComparison.Ordinal))
                {
                    _lastError = ex.Message;
                    var action = _lastValidSettings is not null ? "mantendo última configuração válida" : "ciclo pulado";
                    _logger?.Error($"Configuração inválida em '{ConfigPath}'; {action} sem sobrescrever o arquivo.", ex);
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
            throw new InvalidOperationException("Configuração inválida: " + string.Join(" ", errors));

        WriteAtomically(settings);

        lock (_sync)
        {
            CreatedDefaultsOnLastLoad = false;
            _lastValidSettings = settings;
            _lastError = null;
        }
    }

    public static IReadOnlyList<string> Validate(WatcherSettings settings, string? homeOverride = null)
    {
        var errors = new List<string>();
        if (settings is null) { errors.Add("Configuração nula."); return errors; }

        if (settings.ExecutionIntervalMinutes is < WatcherSettings.MinIntervalMinutes or > WatcherSettings.MaxIntervalMinutes)
            errors.Add($"O intervalo deve ficar entre {WatcherSettings.MinIntervalMinutes} e {WatcherSettings.MaxIntervalMinutes} minutos.");

        if (settings.Folders is not { Count: > 0 })
        {
            errors.Add("Configure ao menos uma pasta monitorada.");
            return errors;
        }

        void CheckPath(string? path, string label)
        {
            if (!TryResolvePath(path, out _, out var err, homeOverride))
                errors.Add($"{label}: {err}");
        }

        for (int i = 0; i < settings.Folders.Count; i++)
        {
            var folder = settings.Folders[i];
            int n = i + 1;
            if (folder is null) { errors.Add($"Pasta #{n}: entrada nula."); continue; }

            CheckPath(folder.SourcePath, $"Pasta #{n} (Origem)");
            if (!string.IsNullOrWhiteSpace(folder.DefaultTargetPath))
                CheckPath(folder.DefaultTargetPath, $"Pasta #{n} (Destino padrão)");

            if (folder.Targets is null) continue;
            for (int j = 0; j < folder.Targets.Count; j++)
            {
                var target = folder.Targets[j];
                int r = j + 1;
                if (target is null) { errors.Add($"Pasta #{n}, Regra #{r}: entrada nula."); continue; }

                CheckPath(target.TargetPath, $"Pasta #{n}, Regra #{r} (Destino)");
                if (target.Extensions is null || !target.Extensions.Any(static e => !string.IsNullOrWhiteSpace(e)))
                    errors.Add($"Pasta #{n}, Regra #{r}: informe ao menos uma extensão.");
            }
        }

        return errors;
    }

    /// <summary>Expande '~' e '%VAR%' e rejeita caminhos relativos.</summary>
    public static bool TryResolvePath(string? rawPath, out string resolvedPath, out string? error, string? homeOverride = null)
    {
        resolvedPath = string.Empty;
        error = null;
        static bool Fail(string message, out string? err) { err = message; return false; }

        if (string.IsNullOrWhiteSpace(rawPath)) return Fail("caminho vazio.", out error);

        var path = rawPath.Trim();
        if (path.StartsWith('~'))
        {
            if (path.Length > 1 && path[1] is not ('/' or '\\'))
                return Fail($"caminho relativo ou prefixo '~' não suportado: '{rawPath}'. Use '~/' ou um caminho absoluto.", out error);

            var home = ResolveHome(homeOverride);
            if (string.IsNullOrWhiteSpace(home) || !Path.IsPathFullyQualified(home))
                return Fail("não foi possível resolver '~' porque a pasta do usuário está indisponível.", out error);

            path = path.Length == 1
                ? home
                : Path.Combine(home, path[2..].Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar));
        }

        path = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathFullyQualified(path))
            return Fail($"caminho relativo não permitido: '{rawPath}'. Use um caminho absoluto ou iniciado por '~/'.", out error);

        try
        {
            resolvedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return true;
        }
        catch (Exception ex)
        {
            return Fail($"caminho inválido '{rawPath}': {ex.Message}", out error);
        }
    }

    public static string GetDefaultConfigPath(string? homeOverride = null) =>
        OperatingSystem.IsWindows()
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData) is { Length: > 0 } appData ? appData : ResolveHome(homeOverride),
                "DownloadRedirector",
                "config.json")
            : Path.Combine(GetLinuxXdgConfigHome(homeOverride), "download-redirector", "config.json");

    public static string GetDefaultDownloadsDirectory(string? homeOverride = null)
    {
        var home = ResolveHome(homeOverride);
        if (!OperatingSystem.IsWindows())
        {
            var userDirs = Path.Combine(GetLinuxXdgConfigHome(homeOverride), "user-dirs.dirs");
            if (TryReadXdgDownloadDir(userDirs, home) is { Length: > 0 } xdgDownloads)
                return xdgDownloads;
        }

        return Path.Combine(home, "Downloads");
    }

    public static WatcherSettings CreateDefaultSettings(string? homeOverride = null)
    {
        var downloads = GetDefaultDownloadsDirectory(homeOverride);
        (string Folder, string[] Extensions)[] rules =
        [
            ("Documentos", [".txt", ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv"]),
            ("Videos", [".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm"]),
            ("Imagens", [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"]),
            ("Musicas", [".mp3", ".wav", ".flac", ".ogg", ".aac"]),
            ("Executaveis", OperatingSystem.IsWindows() ? [".exe", ".msi", ".bat", ".cmd", ".ps1"] : [".AppImage", ".deb", ".rpm", ".flatpakref", ".sh"]),
            ("Compactados", [".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".zst"]),
            ("Codigos", [".cs", ".js", ".html", ".css", ".json", ".xml", ".py", ".cpp", ".c"]),
            ("Isos_e_Imagens", [".iso", ".img", ".vdi", ".vmdk"])
        ];

        var folder = new WatchedFolder
        {
            SourcePath = downloads,
            DefaultTargetPath = Path.Combine(downloads, "Outros"),
            Targets = rules.Select(r => new TargetFolder { TargetPath = Path.Combine(downloads, r.Folder), Extensions = [.. r.Extensions] }).ToList()
        };

        return new WatcherSettings { ExecutionIntervalMinutes = WatcherSettings.DefaultIntervalMinutes, Folders = [folder] };
    }

    internal static string? TryReadXdgDownloadDir(string userDirsFilePath, string homeDir)
    {
        if (!File.Exists(userDirsFilePath) || string.IsNullOrWhiteSpace(homeDir) || !Path.IsPathFullyQualified(homeDir))
            return null;

        var normalizedHome = Path.TrimEndingDirectorySeparator(Path.GetFullPath(homeDir));
        foreach (var rawLine in File.ReadLines(userDirsFilePath))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal)) continue;

            var value = line["XDG_DOWNLOAD_DIR=".Length..].Trim().Trim('"');
            if (value is "$HOME" or "$HOME/") return null; // Desabilitado na spec xdg-user-dirs.
            if (value.StartsWith("$HOME/", StringComparison.Ordinal))
                value = Path.Combine(normalizedHome, value["$HOME/".Length..]);
            if (!Path.IsPathFullyQualified(value)) return null;

            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            return string.Equals(normalized, normalizedHome, StringComparison.Ordinal) ? null : normalized;
        }

        return null;
    }

    private static string ResolveHome(string? homeOverride) =>
        homeOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string GetLinuxXdgConfigHome(string? homeOverride)
    {
        if (homeOverride is null)
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg))
                return xdg;
        }

        return Path.Combine(ResolveHome(homeOverride), ".config");
    }

    private void WriteAtomically(WatcherSettings settings)
    {
        var directory = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(settings, AppJsonContext.WriteContext.WatcherSettings) + Environment.NewLine;
        var tempPath = Path.Combine(string.IsNullOrEmpty(directory) ? Path.GetTempPath() : directory, $".{Path.GetFileName(ConfigPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) { _logger?.Warn($"Não foi possível remover temporário '{tempPath}': {ex.Message}"); }
            }

            throw;
        }
    }
}
