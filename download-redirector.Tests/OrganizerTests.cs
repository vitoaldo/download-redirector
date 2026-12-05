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

    [Fact]
    public void OrganizeOnce_NullEntriesInFoldersTargetsAndExtensions_IgnoresNullsAndProcessesValidEntries()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-nulls-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var docsDir = Path.Combine(tempDir, "docs");
        var otherDir = Path.Combine(tempDir, "other");
        Directory.CreateDirectory(sourceDir);

        try
        {
            var pdfPath = Path.Combine(sourceDir, "arquivo.pdf");
            File.WriteAllText(pdfPath, "conteudo");
            File.SetLastWriteTimeUtc(pdfPath, DateTime.UtcNow.AddMinutes(-5));

            var json = $$"""
                {
                  "ExecutionIntervalMinutes": 5,
                  "Folders": [
                    null,
                    {
                      "SourcePath": {{JsonSerializer.Serialize(sourceDir)}},
                      "DefaultTargetPath": {{JsonSerializer.Serialize(otherDir)}},
                      "Targets": [
                        null,
                        {
                          "TargetPath": {{JsonSerializer.Serialize(docsDir)}},
                          "Extensions": [null, ".pdf"]
                        }
                      ]
                    }
                  ]
                }
                """;

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));

            var settingsFromJson = WatcherSettings.FromJson(json);
            organizer.OrganizeOnce(settingsFromJson);

            Assert.True(File.Exists(Path.Combine(docsDir, "arquivo.pdf")));

            // Também valida defesa direta em memória (sem passar por FromJson)
            var directSettings = new WatcherSettings
            {
                Folders =
                [
                    null!,
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = otherDir,
                        Targets = [null!, new TargetFolder { TargetPath = docsDir, Extensions = [null!, ".pdf"] }]
                    }
                ]
            };

            organizer.OrganizeOnce(directSettings);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(100000)]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task RunAsync_OutOfRangeInterval_ClampsWithWarningAndContinuesLoop(int invalidInterval)
    {
        var logs = new List<string>();
        var organizer = new Organizer(CreateMemoryLogger(logs));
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

            return new WatcherSettings { ExecutionIntervalMinutes = invalidInterval };
        }, cts.Token);

        await firstCycleDone.Task;
        organizer.NotifySettingsChanged();
        await runTask;

        Assert.Equal(2, loadCount);
        Assert.Contains(logs, line => line.Contains("[WARN]", StringComparison.Ordinal) && line.Contains("ExecutionIntervalMinutes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_UnexpectedExceptionDuringCycle_LogsAndContinuesNextCycle()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cycle-ex-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            var filePath = Path.Combine(sourceDir, "ok.txt");
            File.WriteAllText(filePath, "dados");
            File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow.AddMinutes(-5));

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var firstCycleDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int cycle = 0;

            var validSettings = new WatcherSettings
            {
                ExecutionIntervalMinutes = 5,
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            var runTask = organizer.RunAsync(
                () => validSettings,
                settings =>
                {
                    int current = Interlocked.Increment(ref cycle);
                    if (current == 1)
                    {
                        firstCycleDone.TrySetResult();
                        throw new InvalidOperationException("falha inesperada no ciclo");
                    }

                    organizer.OrganizeOnce(settings);
                    cts.Cancel();
                },
                cts.Token);

            await firstCycleDone.Task;
            organizer.NotifySettingsChanged();
            await runTask;

            Assert.Equal(2, cycle);
            Assert.True(File.Exists(Path.Combine(outDir, "ok.txt")));
            Assert.Contains(logs, line => line.Contains("[ERROR]", StringComparison.Ordinal) && line.Contains("falha inesperada no ciclo", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
