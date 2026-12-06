using System.Globalization;

namespace download_redirector.Services;

public sealed class AppLogger
{
    private const long DefaultMaxFileBytes = 512 * 1024;

    private readonly Lock _sync = new();
    private readonly string? _logFilePath;
    private readonly long _maxFileBytes;
    private readonly bool _writeToStderr;
    private readonly Action<string>? _sink;

    public AppLogger(string? logFilePath = null, bool writeToStderr = false, long maxFileBytes = DefaultMaxFileBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxFileBytes);
        _logFilePath = string.IsNullOrWhiteSpace(logFilePath) ? GetDefaultLogPath() : logFilePath;
        _writeToStderr = writeToStderr;
        _maxFileBytes = maxFileBytes;
    }

    public AppLogger(Action<string> sink)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
    }

    public void Info(string message) => Write("INFO", message, null);
    public void Warn(string message) => Write("WARN", message, null);
    public void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private void Write(string level, string message, Exception? ex)
    {
        var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var line = ex is null
            ? $"[{timestamp}] [{level}] {message}"
            : $"[{timestamp}] [{level}] {message} — {ex.GetType().Name}: {ex.Message}";

        lock (_sync)
        {
            if (_sink is not null)
            {
                _sink(line);
                return;
            }

            if (_writeToStderr)
            {
                Console.Error.WriteLine(line);
            }

            if (_logFilePath is null)
            {
                return;
            }

            try
            {
                var directory = Path.GetDirectoryName(_logFilePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(_logFilePath) && new FileInfo(_logFilePath).Length >= _maxFileBytes)
                {
                    File.Move(_logFilePath, _logFilePath + ".old", overwrite: true);
                }

                File.AppendAllText(_logFilePath, line + Environment.NewLine);
            }
            catch (Exception logEx)
            {
                Console.Error.WriteLine($"[{timestamp}] [ERROR] Falha ao gravar log em '{_logFilePath}': {logEx.Message}");
                if (!_writeToStderr)
                {
                    Console.Error.WriteLine(line);
                }
            }
        }
    }

    public static string GetDefaultLogPath()
    {
        if (OperatingSystem.IsWindows())
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var root = string.IsNullOrWhiteSpace(localAppData) ? Path.GetTempPath() : localAppData;
            return Path.Combine(root, "DownloadRedirector", "app.log");
        }

        var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var stateRoot = !string.IsNullOrWhiteSpace(xdgState) && Path.IsPathFullyQualified(xdgState)
            ? xdgState
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } home && Path.IsPathFullyQualified(home)
                ? Path.Combine(home, ".local", "state")
                : Path.GetTempPath();

        return Path.Combine(stateRoot, "download-redirector", "app.log");
    }
}
