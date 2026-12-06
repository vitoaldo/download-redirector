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

    private static string CreateReadyFile(string directory, string fileName, string content = "conteudo")
    {
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
        return path;
    }

    [Fact]
    public void OrganizeOnce_MovesByExtensionCaseInsensitiveAndDefaultTarget()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-rules-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var sourceFallbackDir = Path.Combine(tempDir, "in-fallback");
        var docsDir = Path.Combine(tempDir, "docs");
        var imgsDir = Path.Combine(tempDir, "imgs");
        var defaultDir = Path.Combine(tempDir, "default");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(sourceFallbackDir);

        try
        {
            CreateReadyFile(sourceDir, "RELATORIO.PDF");
            CreateReadyFile(sourceDir, "foto.jpg");
            CreateReadyFile(sourceDir, "desconhecido.xyz");
            CreateReadyFile(sourceFallbackDir, "solto.bin");

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders =
                [
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = defaultDir,
                        Targets =
                        [
                            new TargetFolder { TargetPath = docsDir, Extensions = [".pdf"] },
                            new TargetFolder { TargetPath = imgsDir, Extensions = [".JPG"] }
                        ]
                    },
                    new WatchedFolder
                    {
                        SourcePath = sourceFallbackDir,
                        DefaultTargetPath = string.Empty
                    }
                ]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(Path.Combine(docsDir, "RELATORIO.PDF")));
            Assert.True(File.Exists(Path.Combine(imgsDir, "foto.jpg")));
            Assert.True(File.Exists(Path.Combine(defaultDir, "desconhecido.xyz")));
            Assert.True(File.Exists(Path.Combine(sourceFallbackDir, "Outros", "solto.bin")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_RepeatedNameCollisions_UsesIncrementalCountersWithoutException()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-collision-{Guid.NewGuid():N}");
        var sourceA = Path.Combine(tempDir, "in-a");
        var sourceB = Path.Combine(tempDir, "in-b");
        var targetDir = Path.Combine(tempDir, "docs");
        Directory.CreateDirectory(sourceA);
        Directory.CreateDirectory(sourceB);
        Directory.CreateDirectory(targetDir);

        try
        {
            File.WriteAllText(Path.Combine(targetDir, "relatorio.pdf"), "existente-0");
            File.WriteAllText(Path.Combine(targetDir, "relatorio (1).pdf"), "existente-1");
            File.WriteAllText(Path.Combine(targetDir, "README"), "readme-0");

            CreateReadyFile(sourceA, "relatorio.pdf", "novo-a");
            CreateReadyFile(sourceB, "relatorio.pdf", "novo-b");
            CreateReadyFile(sourceA, "README", "readme-novo");

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));
            var settings = new WatcherSettings
            {
                Folders =
                [
                    new WatchedFolder { SourcePath = sourceA, DefaultTargetPath = targetDir },
                    new WatchedFolder { SourcePath = sourceB, DefaultTargetPath = targetDir }
                ]
            };

            organizer.OrganizeOnce(settings);

            Assert.Equal("existente-0", File.ReadAllText(Path.Combine(targetDir, "relatorio.pdf")));
            Assert.Equal("existente-1", File.ReadAllText(Path.Combine(targetDir, "relatorio (1).pdf")));
            Assert.Equal("novo-a", File.ReadAllText(Path.Combine(targetDir, "relatorio (2).pdf")));
            Assert.Equal("novo-b", File.ReadAllText(Path.Combine(targetDir, "relatorio (3).pdf")));
            Assert.Equal("readme-novo", File.ReadAllText(Path.Combine(targetDir, "README (1)")));
            Assert.DoesNotContain(logs, line => line.Contains("[WARN]", StringComparison.Ordinal) || line.Contains("[ERROR]", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_ErrorOnOneFile_LogsRealReasonAndMovesRemainingFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-per-file-err-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var okDir = Path.Combine(tempDir, "ok");
        var blockingFileAsTargetDir = Path.Combine(tempDir, "not-a-directory");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllText(blockingFileAsTargetDir, "bloqueia criacao de pasta");

        try
        {
            // Múltiplos arquivos .bad e .ok garantem erro antes de vários .ok independentemente da ordem do filesystem.
            for (int i = 0; i < 15; i++)
            {
                CreateReadyFile(sourceDir, $"falha_{i:D2}.bad");
                CreateReadyFile(sourceDir, $"valido_{i:D2}.ok");
            }

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));
            var settings = new WatcherSettings
            {
                Folders =
                [
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = okDir,
                        Targets =
                        [
                            new TargetFolder { TargetPath = blockingFileAsTargetDir, Extensions = [".bad"] }
                        ]
                    }
                ]
            };

            organizer.OrganizeOnce(settings);

            for (int i = 0; i < 15; i++)
            {
                Assert.True(File.Exists(Path.Combine(okDir, $"valido_{i:D2}.ok")));
                Assert.True(File.Exists(Path.Combine(sourceDir, $"falha_{i:D2}.bad")));
            }

            Assert.Contains(logs, line => line.Contains("falha_", StringComparison.Ordinal) && line.Contains("[WARN]", StringComparison.Ordinal));
            Assert.DoesNotContain(logs, line => line.Contains("disco pode ter sido removido", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_SkipsHiddenSystemAndDotfiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-hidden-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            CreateReadyFile(sourceDir, ".directory");
            CreateReadyFile(sourceDir, ".env");
            CreateReadyFile(sourceDir, "visivel.txt");

            string? desktopIni = null;
            if (OperatingSystem.IsWindows())
            {
                desktopIni = CreateReadyFile(sourceDir, "desktop.ini");
                File.SetAttributes(desktopIni, FileAttributes.Hidden | FileAttributes.System);
            }

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(Path.Combine(outDir, "visivel.txt")));
            Assert.True(File.Exists(Path.Combine(sourceDir, ".directory")));
            Assert.True(File.Exists(Path.Combine(sourceDir, ".env")));
            Assert.False(File.Exists(Path.Combine(outDir, ".directory")));
            Assert.False(File.Exists(Path.Combine(outDir, ".env")));

            if (desktopIni is not null)
            {
                Assert.True(File.Exists(desktopIni));
                Assert.False(File.Exists(Path.Combine(outDir, "desktop.ini")));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_TargetSameAsSource_DoesNotMoveOrRename()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-same-dir-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "downloads");
        Directory.CreateDirectory(sourceDir);

        try
        {
            CreateReadyFile(sourceDir, "solto.bin");
            CreateReadyFile(sourceDir, "manter.pdf");

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders =
                [
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = sourceDir + Path.DirectorySeparatorChar,
                        Targets =
                        [
                            new TargetFolder
                            {
                                TargetPath = Path.Combine(sourceDir, "sub", ".."),
                                Extensions = [".pdf"]
                            }
                        ]
                    }
                ]
            };

            organizer.OrganizeOnce(settings);

            var remaining = Directory.GetFiles(sourceDir)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(["manter.pdf", "solto.bin"], remaining);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_SkipsRecentFilesWithinAgeLimit()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-mtime-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            var recentFile = Path.Combine(sourceDir, "baixando.iso");
            File.WriteAllText(recentFile, "parcial");
            File.SetLastWriteTimeUtc(recentFile, DateTime.UtcNow.AddSeconds(-30));

            var readyFile = Path.Combine(sourceDir, "pronto.iso");
            File.WriteAllText(readyFile, "completo");
            File.SetLastWriteTimeUtc(readyFile, DateTime.UtcNow.AddSeconds(-70));

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(recentFile));
            Assert.False(File.Exists(Path.Combine(outDir, "baixando.iso")));
            Assert.True(File.Exists(Path.Combine(outDir, "pronto.iso")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_SkipsTemporaryDownloadExtensions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-temp-ext-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        string[] tempFiles =
        [
            "chrome.crdownload",
            "firefox.part",
            "generico.tmp",
            "opera.opdownload",
            "safari.download",
            "torrent.!qB",
            "aria.aria2"
        ];

        try
        {
            foreach (var name in tempFiles)
            {
                CreateReadyFile(sourceDir, name);
            }

            CreateReadyFile(sourceDir, "pronto.txt");

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(Path.Combine(outDir, "pronto.txt")));
            foreach (var name in tempFiles)
            {
                Assert.True(File.Exists(Path.Combine(sourceDir, name)), $"Temporário '{name}' não deveria ter sido movido.");
                Assert.False(File.Exists(Path.Combine(outDir, name)));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_SkipsFileWithTemporarySibling()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-sibling-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            // Firefox placeholder (0 byte) + .part
            CreateReadyFile(sourceDir, "pacote.zip", string.Empty);
            CreateReadyFile(sourceDir, "pacote.zip.part", "parcial");

            // aria2 arquivo real + arquivo de controle .aria2
            CreateReadyFile(sourceDir, "imagem.iso", "parcial");
            CreateReadyFile(sourceDir, "imagem.iso.aria2", "controle");

            // qBittorrent case-sensitive no Linux (.!qB)
            CreateReadyFile(sourceDir, "filme.mkv", "parcial");
            CreateReadyFile(sourceDir, "filme.mkv.!qB", "parcial");

            // Arquivo sem irmão temporário deve ser movido normalmente
            CreateReadyFile(sourceDir, "completo.zip", "ok");

            var organizer = new Organizer(CreateMemoryLogger());
            var settings = new WatcherSettings
            {
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(Path.Combine(outDir, "completo.zip")));
            Assert.True(File.Exists(Path.Combine(sourceDir, "pacote.zip")));
            Assert.True(File.Exists(Path.Combine(sourceDir, "imagem.iso")));
            Assert.True(File.Exists(Path.Combine(sourceDir, "filme.mkv")));
            Assert.False(File.Exists(Path.Combine(outDir, "pacote.zip")));
            Assert.False(File.Exists(Path.Combine(outDir, "imagem.iso")));
            Assert.False(File.Exists(Path.Combine(outDir, "filme.mkv")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_RelativePaths_AreRejectedWithWarningAndDoNotMoveOrCreateFolders()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-relative-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var validOutDir = Path.Combine(tempDir, "valid-out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            CreateReadyFile(sourceDir, "doc.pdf");
            CreateReadyFile(sourceDir, "solto.txt");

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));

            var settings = new WatcherSettings
            {
                Folders =
                [
                    // SourcePath relativo (incluindo ~outro que não é ~/): deve ser rejeitado
                    new WatchedFolder { SourcePath = "pasta-relativa-inexistente", DefaultTargetPath = validOutDir },
                    new WatchedFolder { SourcePath = "~usuario-invalido/Downloads", DefaultTargetPath = validOutDir },
                    // DefaultTargetPath relativo: deve rejeitar a pasta sem mover arquivos
                    new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = "OutrosRelativo" },
                    // TargetPath relativo na regra .pdf: .pdf fica na origem (não cai em validOutDir), mas .txt segue normalmente
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = validOutDir,
                        Targets = [new TargetFolder { TargetPath = "DocsRelativo", Extensions = [".pdf"] }]
                    }
                ]
            };

            organizer.OrganizeOnce(settings);

            Assert.True(File.Exists(Path.Combine(sourceDir, "doc.pdf")));
            Assert.False(File.Exists(Path.Combine(validOutDir, "doc.pdf")));
            Assert.True(File.Exists(Path.Combine(validOutDir, "solto.txt")));
            Assert.False(Directory.Exists("OutrosRelativo"));
            Assert.False(Directory.Exists("DocsRelativo"));
            Assert.Contains(logs, line => line.Contains("[WARN]", StringComparison.Ordinal) && line.Contains("relativo", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
            if (Directory.Exists("OutrosRelativo")) Directory.Delete("OutrosRelativo", recursive: true);
            if (Directory.Exists("DocsRelativo")) Directory.Delete("DocsRelativo", recursive: true);
        }
    }

    [Fact]
    public void OrganizeOnce_WindowsLockedFile_SkipsWhileLockedAndMovesAfterRelease()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-win-lock-{Guid.NewGuid():N}");
        var sourceDir = Path.Combine(tempDir, "in");
        var outDir = Path.Combine(tempDir, "out");
        Directory.CreateDirectory(sourceDir);

        try
        {
            var lockedFile = CreateReadyFile(sourceDir, "gravando.iso", "parcial");
            CreateReadyFile(sourceDir, "livre.iso", "pronto");

            var logs = new List<string>();
            var organizer = new Organizer(CreateMemoryLogger(logs));
            var settings = new WatcherSettings
            {
                Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = outDir }]
            };

            using (new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                organizer.OrganizeOnce(settings);

                Assert.True(File.Exists(lockedFile));
                Assert.False(File.Exists(Path.Combine(outDir, "gravando.iso")));
                Assert.True(File.Exists(Path.Combine(outDir, "livre.iso")));
            }

            // Após fechar o handle, o próximo ciclo move o arquivo normalmente.
            File.SetLastWriteTimeUtc(lockedFile, DateTime.UtcNow.AddMinutes(-5));
            organizer.OrganizeOnce(settings);

            Assert.False(File.Exists(lockedFile));
            Assert.True(File.Exists(Path.Combine(outDir, "gravando.iso")));
            Assert.DoesNotContain(logs, line => line.Contains("[WARN]", StringComparison.Ordinal) || line.Contains("[ERROR]", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
