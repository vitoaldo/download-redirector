using System.IO.Pipes;
using System.Text;

namespace download_redirector.Services;

/// <summary>
/// Garante uma única instância por arquivo de configuração (lock exclusivo com PID)
/// e sinaliza via named pipe para a instância ativa abrir Configurações numa segunda execução.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string ShowCommand = "SHOW";

    private readonly FileStream _lockStream;
    private readonly string _lockPath;
    private readonly string _pipeName;
    private readonly AppLogger? _logger;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenerTask;
    private bool _disposed;

    public string LockFilePath => _lockPath;

    private SingleInstanceGuard(FileStream lockStream, string lockPath, string pipeName, AppLogger? logger)
    {
        _lockStream = lockStream;
        _lockPath = lockPath;
        _pipeName = pipeName;
        _logger = logger;
    }

    public static SingleInstanceGuard? TryAcquire(
        string scopeKey,
        string? lockDirectory = null,
        bool useDefaultLockName = true,
        AppLogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);

        var hash = ComputeScopeHash(scopeKey);
        var pipeName = $"download-redirector-{hash}";
        var dir = string.IsNullOrWhiteSpace(lockDirectory)
            ? (Path.GetDirectoryName(AppLogger.GetDefaultLogPath()) ?? Path.GetTempPath())
            : lockDirectory;

        Directory.CreateDirectory(dir);
        var lockPath = Path.Combine(dir, useDefaultLockName ? "app.lock" : $"app-{hash}.lock");

        try
        {
            var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            WritePid(stream);
            return new SingleInstanceGuard(stream, lockPath, pipeName, logger);
        }
        catch (IOException)
        {
            NotifyExistingInstance(pipeName, logger);
            return null;
        }
    }

    public void StartListening(Action onShowRequested)
    {
        ArgumentNullException.ThrowIfNull(onShowRequested);
        if (_listenerTask is not null) return;

        TryDeleteStaleLinuxPipeSocket(_pipeName, _logger);
        _listenerTask = Task.Run(() => ListenLoopAsync(onShowRequested, _cts.Token));
    }

    private async Task ListenLoopAsync(Action onShowRequested, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                if (string.Equals(line, ShowCommand, StringComparison.Ordinal))
                {
                    onShowRequested();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.Warn($"Falha no listener de instância única: {ex.Message}");
                try { await Task.Delay(250, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private static void NotifyExistingInstance(string pipeName, AppLogger? logger)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            client.Connect(timeout: 1500);
            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: false) { AutoFlush = true };
            writer.WriteLine(ShowCommand);
        }
        catch (Exception ex)
        {
            logger?.Warn($"Instância já em execução, mas não respondeu ao sinal de foco: {ex.Message}");
        }
    }

    private static void WritePid(FileStream stream)
    {
        stream.SetLength(0);
        stream.Position = 0;
        var pidBytes = Encoding.ASCII.GetBytes(Environment.ProcessId.ToString() + Environment.NewLine);
        stream.Write(pidBytes);
        stream.Flush(flushToDisk: true);
    }

    private static string ComputeScopeHash(string scopeKey)
    {
        // FNV-1a 64-bit: evita carregar OpenSSL/libcrypto (~5 MB RSS) apenas para nomear o pipe local.
        var normalized = OperatingSystem.IsWindows() ? scopeKey.ToLowerInvariant() : scopeKey;
        ulong hash = 14695981039346656037UL;
        foreach (char c in normalized)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return hash.ToString("x16");
    }

    private static void TryDeleteStaleLinuxPipeSocket(string pipeName, AppLogger? logger)
    {
        if (OperatingSystem.IsWindows()) return;

        // No Linux, NamedPipeServerStream usa /tmp/CoreFxPipe_<nome>; remove resíduo de SIGKILL antes de bind.
        var socketPath = Path.Combine(Path.GetTempPath(), $"CoreFxPipe_{pipeName}");
        if (!Path.Exists(socketPath)) return;

        try { File.Delete(socketPath); }
        catch (IOException ex) { logger?.Warn($"Não foi possível remover socket antigo '{socketPath}': {ex.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _cts.Cancel();
        try { _listenerTask?.Wait(TimeSpan.FromMilliseconds(500)); }
        catch (Exception ex) when (ex is OperationCanceledException or AggregateException)
        {
            _logger?.Warn($"Listener de instância única encerrou com atraso: {ex.Message}");
        }

        _cts.Dispose();
        _lockStream.Dispose();
        TryDeleteStaleLinuxPipeSocket(_pipeName, _logger);
        try { File.Delete(_lockPath); }
        catch (IOException ex) { _logger?.Warn($"Não foi possível remover lock '{_lockPath}': {ex.Message}"); }
    }
}
