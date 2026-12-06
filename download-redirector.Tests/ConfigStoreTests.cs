using System.Text.Json;
using download_redirector.Models;
using download_redirector.Services;

namespace download_redirector.Tests;

public sealed class ConfigStoreTests
{
    private static AppLogger CreateMemoryLogger(List<string>? sink = null) =>
        new(line => sink?.Add(line));

    [Fact]
    public void LoadOrInitialize_FirstRun_CreatesPlatformDefaultConfig()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-init-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");
        var fakeXdgConfig = Path.Combine(tempDir, "xdg-config");
        var configPath = Path.Combine(fakeXdgConfig, "download-redirector", "config.json");
        var missingLegacy = Path.Combine(tempDir, "app", "appsettings.json");
        Directory.CreateDirectory(fakeHome);

        try
        {
            var logs = new List<string>();
            var store = new ConfigStore(
                configPath: configPath,
                legacyConfigPath: missingLegacy,
                logger: CreateMemoryLogger(logs),
                homeOverride: fakeHome);

            var settings = store.Load()!;

            // Primeira execução segura (#15): retorna padrões em memória sem gravar até o usuário salvar
            Assert.True(store.CreatedDefaultsOnLastLoad);
            Assert.False(File.Exists(configPath));
            Assert.Equal(WatcherSettings.DefaultIntervalMinutes, settings.ExecutionIntervalMinutes);
            Assert.Single(settings.Folders);
            Assert.Equal(Path.Combine(fakeHome, "Downloads"), settings.Folders[0].SourcePath);
            Assert.Equal(Path.Combine(fakeHome, "Downloads", "Outros"), settings.Folders[0].DefaultTargetPath);
            Assert.NotEmpty(settings.Folders[0].Targets);

            // Após o usuário salvar explicitamente, o arquivo existe e recarrega limpo
            store.Save(settings);
            Assert.True(File.Exists(configPath));
            Assert.False(store.CreatedDefaultsOnLastLoad);

            var reloaded = store.Load()!;
            Assert.False(store.CreatedDefaultsOnLastLoad);
            Assert.Equal(settings.Folders[0].SourcePath, reloaded.Folders[0].SourcePath);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TryReadXdgDownloadDir_RespectsCustomPathAbsolutePathAndDisabledHome()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-xdg-dirs-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");
        var customAbs = Path.Combine(tempDir, "custom-downloads");
        Directory.CreateDirectory(fakeHome);

        try
        {
            var userDirsPath = Path.Combine(tempDir, "user-dirs.dirs");

            // 1. $HOME/subpasta com acentos e espaços
            File.WriteAllText(userDirsPath, """
                # Comentário
                XDG_DESKTOP_DIR="$HOME/Área de trabalho"
                XDG_DOWNLOAD_DIR="$HOME/Meus Downloads"
                """);
            Assert.Equal(
                Path.Combine(fakeHome, "Meus Downloads"),
                ConfigStore.TryReadXdgDownloadDir(userDirsPath, fakeHome));

            // 2. Caminho absoluto
            File.WriteAllText(userDirsPath, $"XDG_DOWNLOAD_DIR=\"{customAbs}\"\n");
            Assert.Equal(customAbs, ConfigStore.TryReadXdgDownloadDir(userDirsPath, fakeHome));

            // 3. "$HOME" (desabilitado na spec XDG) -> retorna null para cair no fallback ~/Downloads
            File.WriteAllText(userDirsPath, "XDG_DOWNLOAD_DIR=\"$HOME\"\n");
            Assert.Null(ConfigStore.TryReadXdgDownloadDir(userDirsPath, fakeHome));

            // 4. Caminho relativo inválido -> retorna null
            File.WriteAllText(userDirsPath, "XDG_DOWNLOAD_DIR=\"DownloadsRelativo\"\n");
            Assert.Null(ConfigStore.TryReadXdgDownloadDir(userDirsPath, fakeHome));

            // 5. GetDefaultDownloadsDirectory respeita user-dirs.dirs no Linux
            if (!OperatingSystem.IsWindows())
            {
                var dotConfig = Path.Combine(fakeHome, ".config");
                Directory.CreateDirectory(dotConfig);
                File.WriteAllText(
                    Path.Combine(dotConfig, "user-dirs.dirs"),
                    "XDG_DOWNLOAD_DIR=\"$HOME/Transferências\"\n");

                Assert.Equal(
                    Path.Combine(fakeHome, "Transferências"),
                    ConfigStore.GetDefaultDownloadsDirectory(fakeHome));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LoadOrInitialize_MigratesLegacyWithoutDeletingAndNeverOverwritesExisting()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-migrate-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempDir, "user-config", "config.json");
        var legacyPath = Path.Combine(tempDir, "app-dir", "appsettings.json");
        var customSource = Path.Combine(tempDir, "my-downloads");
        var customDocs = Path.Combine(tempDir, "my-docs");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);

        try
        {
            var legacyContent = $$"""
                {
                  "Logging": { "LogLevel": { "Default": "Information" } },
                  "WatcherSettings": {
                    "ExecutionIntervalMinutes": 7,
                    "Folders": [
                      {
                        "SourcePath": {{JsonSerializer.Serialize(customSource)}},
                        "DefaultTargetPath": {{JsonSerializer.Serialize(Path.Combine(customSource, "Outros"))}},
                        "Targets": [
                          { "TargetPath": {{JsonSerializer.Serialize(customDocs)}}, "Extensions": [".pdf"] }
                        ]
                      }
                    ]
                  }
                }
                """;
            File.WriteAllText(legacyPath, legacyContent);

            var logs = new List<string>();
            var store = new ConfigStore(configPath, legacyPath, logger: CreateMemoryLogger(logs));

            // 1. Primeira carga migra o legado e preserva o arquivo antigo
            var migrated = store.Load()!;

            Assert.True(File.Exists(configPath));
            Assert.True(File.Exists(legacyPath));
            Assert.Equal(legacyContent, File.ReadAllText(legacyPath));
            Assert.Equal(7, migrated.ExecutionIntervalMinutes);
            Assert.Equal(customSource, migrated.Folders[0].SourcePath);
            Assert.DoesNotContain("\"Logging\"", File.ReadAllText(configPath), StringComparison.Ordinal);

            // 2. Alterar legado depois que config.json já existe NÃO sobrescreve config.json
            File.WriteAllText(legacyPath, """{ "ExecutionIntervalMinutes": 99, "Folders": [] }""");

            var store2 = new ConfigStore(configPath, legacyPath, logger: CreateMemoryLogger());
            var existing = store2.Load()!;

            Assert.Equal(7, existing.ExecutionIntervalMinutes);
            Assert.Equal(customSource, existing.Folders[0].SourcePath);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TryResolvePath_ExpandsTildeAndEnvVarsAndRejectsRelativePaths()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-paths-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");

        Assert.True(ConfigStore.TryResolvePath("~", out var homeResolved, out _, fakeHome));
        Assert.Equal(fakeHome, homeResolved);

        Assert.True(ConfigStore.TryResolvePath("~/Downloads/", out var tildeSlash, out _, fakeHome));
        Assert.Equal(Path.Combine(fakeHome, "Downloads"), tildeSlash);

        Assert.True(ConfigStore.TryResolvePath(@"~\Downloads\Docs", out var tildeBackslash, out _, fakeHome));
        Assert.Equal(Path.Combine(fakeHome, "Downloads", "Docs"), tildeBackslash);

        string[] invalidPaths =
        [
            "",
            "   ",
            "Downloads",
            "./Downloads",
            "../Downloads",
            "~outrousuario/Downloads",
            "%VAR_INEXISTENTE_DR_TEST_999%/Downloads"
        ];

        foreach (var bad in invalidPaths)
        {
            Assert.False(ConfigStore.TryResolvePath(bad, out _, out var err, fakeHome), $"Caminho '{bad}' deveria ter sido rejeitado.");
            Assert.False(string.IsNullOrWhiteSpace(err));
        }
    }

    [Fact]
    public void Save_InvalidOrEmptySettings_ThrowsAndPreservesExistingFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-save-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempDir, "config.json");
        var sourceDir = Path.Combine(tempDir, "in");
        var targetDir = Path.Combine(tempDir, "docs");

        try
        {
            var store = new ConfigStore(configPath, initializeIfMissing: false, logger: CreateMemoryLogger());
            var valid = new WatcherSettings
            {
                ExecutionIntervalMinutes = 15,
                Folders =
                [
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = Path.Combine(sourceDir, "Outros"),
                        Targets = [new TargetFolder { TargetPath = targetDir, Extensions = [".pdf"] }]
                    }
                ]
            };

            store.Save(valid);
            var originalContent = File.ReadAllText(configPath);

            WatcherSettings[] invalidCases =
            [
                new WatcherSettings { ExecutionIntervalMinutes = 15, Folders = [] },
                new WatcherSettings { ExecutionIntervalMinutes = 0, Folders = valid.Folders },
                new WatcherSettings { ExecutionIntervalMinutes = 1500, Folders = valid.Folders },
                new WatcherSettings { ExecutionIntervalMinutes = 15, Folders = [new WatchedFolder { SourcePath = "Downloads" }] },
                new WatcherSettings { ExecutionIntervalMinutes = 15, Folders = [new WatchedFolder { SourcePath = sourceDir, DefaultTargetPath = "Outros" }] },
                new WatcherSettings
                {
                    ExecutionIntervalMinutes = 15,
                    Folders = [new WatchedFolder { SourcePath = sourceDir, Targets = [new TargetFolder { TargetPath = "Docs", Extensions = [".pdf"] }] }]
                },
                new WatcherSettings
                {
                    ExecutionIntervalMinutes = 15,
                    Folders = [new WatchedFolder { SourcePath = sourceDir, Targets = [new TargetFolder { TargetPath = targetDir, Extensions = [] }] }]
                }
            ];

            foreach (var invalid in invalidCases)
            {
                Assert.Throws<InvalidOperationException>(() => store.Save(invalid));
                Assert.Equal(originalContent, File.ReadAllText(configPath));
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LoadForCycle_InvalidJsonOnDisk_LogsOnceKeepsLastValidNeverOverwritesAndReloadsWhenFixed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-reload-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempDir, "config.json");
        var sourceDir = Path.Combine(tempDir, "in");

        try
        {
            var logs = new List<string>();
            var store = new ConfigStore(configPath, initializeIfMissing: false, logger: CreateMemoryLogger(logs));
            store.Save(new WatcherSettings
            {
                ExecutionIntervalMinutes = 12,
                Folders = [new WatchedFolder { SourcePath = sourceDir }]
            });

            var first = store.Load(fallbackToLastValid: true);
            Assert.NotNull(first);
            Assert.Equal(12, first!.ExecutionIntervalMinutes);

            // Corrompe JSON no disco
            const string brokenJson = "{ \"ExecutionIntervalMinutes\": 12, ";
            File.WriteAllText(configPath, brokenJson);

            var duringError1 = store.Load(fallbackToLastValid: true);
            var duringError2 = store.Load(fallbackToLastValid: true);

            Assert.NotNull(duringError1);
            Assert.Equal(12, duringError1!.ExecutionIntervalMinutes);
            Assert.Equal(12, duringError2!.ExecutionIntervalMinutes);
            Assert.Equal(brokenJson, File.ReadAllText(configPath));
            Assert.Equal(1, logs.Count(line => line.Contains("[ERROR]", StringComparison.Ordinal)));

            // Corrige JSON no disco -> recarrega automaticamente
            File.WriteAllText(configPath, $$"""
                {
                  "ExecutionIntervalMinutes": 5,
                  "Folders": [{ "SourcePath": {{JsonSerializer.Serialize(sourceDir)}} }]
                }
                """);

            var recovered = store.Load(fallbackToLastValid: true);
            Assert.NotNull(recovered);
            Assert.Equal(5, recovered!.ExecutionIntervalMinutes);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void LoadOrInitialize_ExistingInvalidConfig_ThrowsWithoutOverwritingOrMigrating()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-corrupt-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempDir, "config.json");
        var legacyPath = Path.Combine(tempDir, "appsettings.json");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string broken = "{ invalido";
            File.WriteAllText(configPath, broken);
            File.WriteAllText(legacyPath, """{ "ExecutionIntervalMinutes": 5, "Folders": [] }""");

            var store = new ConfigStore(configPath, legacyPath, logger: CreateMemoryLogger());

            Assert.ThrowsAny<JsonException>(() => store.Load());
            Assert.Equal(broken, File.ReadAllText(configPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void Save_PreservesAccentedPortuguesePathsWithoutUnicodeEscapes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-cfg-utf8-{Guid.NewGuid():N}");
        var configPath = Path.Combine(tempDir, "config.json");
        var sourceDir = Path.Combine(tempDir, "Transferências");
        var musicDir = Path.Combine(tempDir, "Músicas");
        var actionDir = Path.Combine(tempDir, "Ação");

        try
        {
            var store = new ConfigStore(configPath, initializeIfMissing: false, logger: CreateMemoryLogger());
            store.Save(new WatcherSettings
            {
                ExecutionIntervalMinutes = 10,
                Folders =
                [
                    new WatchedFolder
                    {
                        SourcePath = sourceDir,
                        DefaultTargetPath = actionDir,
                        Targets = [new TargetFolder { TargetPath = musicDir, Extensions = [".mp3"] }]
                    }
                ]
            });

            var rawJson = File.ReadAllText(configPath);
            Assert.Contains("Transferências", rawJson, StringComparison.Ordinal);
            Assert.Contains("Músicas", rawJson, StringComparison.Ordinal);
            Assert.Contains("Ação", rawJson, StringComparison.Ordinal);
            Assert.DoesNotContain(@"\u00", rawJson, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
