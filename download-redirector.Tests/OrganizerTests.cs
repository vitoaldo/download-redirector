using System.Text.Json;
using download_redirector.Models;
using download_redirector.Services;

namespace download_redirector.Tests;

public sealed class OrganizerTests
{
    private static AppLogger CreateMemoryLogger(List<string>? sink = null) =>
        new(line => sink?.Add(line));

    [Fact]
    public void Pause_ShouldSetIsPausedToTrue()
    {
        var organizer = new Organizer(CreateMemoryLogger());

        organizer.Pause();

        Assert.True(organizer.IsPaused);
    }

    [Fact]
    public void Resume_ShouldSetIsPausedToFalse()
    {
        var organizer = new Organizer(CreateMemoryLogger());
        organizer.Pause();

        organizer.Resume();

        Assert.False(organizer.IsPaused);
    }

    [Fact]
    public async Task RunAsync_ExecutesCycleAndStopsCleanlyOnCancellation()
    {
        var organizer = new Organizer(CreateMemoryLogger());
        using var cts = new CancellationTokenSource();
        int loadCount = 0;

        await organizer.RunAsync(() =>
        {
            loadCount++;
            cts.Cancel();
            return new WatcherSettings { ExecutionIntervalMinutes = 20 };
        }, cts.Token);

        Assert.Equal(1, loadCount);
    }

    [Fact]
    public async Task RunAsync_NotifySettingsChanged_WakesBeforeInterval()
    {
        var organizer = new Organizer(CreateMemoryLogger());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstCycleDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int loadCount = 0;

        var runTask = organizer.RunAsync(() =>
        {
            int count = Interlocked.Increment(ref loadCount);
            if (count == 1)
            {
                firstCycleDone.TrySetResult();
            }
            else if (count >= 2)
            {
                cts.Cancel();
            }

            return new WatcherSettings { ExecutionIntervalMinutes = 20 };
        }, cts.Token);

        await firstCycleDone.Task;
        organizer.NotifySettingsChanged();
        await runTask;

        Assert.Equal(2, loadCount);
    }

    [Fact]
    public async Task RunAsync_ConfigLoadError_LogsAndContinuesNextCycle()
    {
        var logs = new List<string>();
        var organizer = new Organizer(CreateMemoryLogger(logs));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var firstCycleFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;

        var runTask = organizer.RunAsync(() =>
        {
            int attempt = Interlocked.Increment(ref attempts);
            if (attempt == 1)
            {
                firstCycleFailed.TrySetResult();
                throw new JsonException("JSON malformado");
            }

            cts.Cancel();
            return new WatcherSettings { ExecutionIntervalMinutes = 20 };
        }, cts.Token);

        await firstCycleFailed.Task;
        organizer.NotifySettingsChanged();
        await runTask;

        Assert.Equal(2, attempts);
        Assert.Contains(logs, line => line.Contains("[ERROR]", StringComparison.Ordinal) && line.Contains("JSON malformado", StringComparison.Ordinal));
    }

    [Fact]
    public void WatcherSettings_FromJson_ReadsLegacyEnvelopeAndFlatFormats()
    {
        const string legacyJson = """
            {
              "Logging": { "LogLevel": { "Default": "Information" } },
              "WatcherSettings": {
                "ExecutionIntervalMinutes": 5,
                "Folders": [
                  { "SourcePath": "/tmp/in", "DefaultTargetPath": "/tmp/out", "Targets": [] }
                ]
              }
            }
            """;

        const string flatJson = """
            {
              "ExecutionIntervalMinutes": 10,
              "Folders": [
                { "SourcePath": "/tmp/a", "DefaultTargetPath": "/tmp/b", "Targets": [] }
              ]
            }
            """;

        var legacy = WatcherSettings.FromJson(legacyJson);
        var flat = WatcherSettings.FromJson(flatJson);

        Assert.Equal(5, legacy.ExecutionIntervalMinutes);
        Assert.Single(legacy.Folders);
        Assert.Equal("/tmp/in", legacy.Folders[0].SourcePath);

        Assert.Equal(10, flat.ExecutionIntervalMinutes);
        Assert.Single(flat.Folders);
        Assert.Equal("/tmp/a", flat.Folders[0].SourcePath);
    }

    [Fact]
    public void WatcherSettings_FromJson_InvalidJson_ThrowsJsonException()
    {
        Assert.ThrowsAny<JsonException>(() => WatcherSettings.FromJson("{ invalido"));
        Assert.Throws<JsonException>(() => WatcherSettings.FromJson("[1, 2, 3]"));
    }

    [Fact]
    public void AppLogger_RotatesFileWhenExceedingMaxBytes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-logger-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var logPath = Path.Combine(tempDir, "app.log");
            var logger = new AppLogger(logPath, writeToStderr: false, maxFileBytes: 64);

            logger.Info("Primeira linha longa o suficiente para ultrapassar o limite de 64 bytes.");
            logger.Info("Segunda linha apos rotacao.");

            Assert.True(File.Exists(logPath));
            Assert.True(File.Exists(logPath + ".old"));
            Assert.Contains("Segunda linha", File.ReadAllText(logPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
