using System.Text.Json;
using download_redirector.Models;
using download_redirector.Services;
using download_redirector.UI;

namespace download_redirector.Tests;

public sealed class UiAndInstanceTests
{
    [Fact]
    public void RuleRow_ParseExtensions_NormalizesSeparatorsDotCaseAndDeduplicates()
    {
        var parsed = RuleRow.ParseExtensions(" pdf, .DOCX;  ..txt   PDF\n.csv ,  .  ");

        Assert.Equal([".pdf", ".docx", ".txt", ".csv"], parsed);
        Assert.Empty(RuleRow.ParseExtensions("   , ; . "));
    }

    [Fact]
    public async Task SingleInstanceGuard_BlocksSecondInstanceSignalsFirstAndCleansUpOnDispose()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-single-{Guid.NewGuid():N}");
        var scopeKey = Path.Combine(tempDir, "config.json");
        var showTriggered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            using (var first = SingleInstanceGuard.TryAcquire(scopeKey, lockDirectory: tempDir))
            {
                Assert.NotNull(first);
                Assert.True(File.Exists(first!.LockFilePath));

                first.StartListening(() => showTriggered.TrySetResult());

                // Aguarda um instante mínimo para o servidor de pipe começar a aceitar conexões
                await Task.Delay(50);

                var second = SingleInstanceGuard.TryAcquire(scopeKey, lockDirectory: tempDir);
                Assert.Null(second);

                await showTriggered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }

            // Após Dispose da 1ª instância, o lock foi liberado e nova instância consegue adquirir
            using var third = SingleInstanceGuard.TryAcquire(scopeKey, lockDirectory: tempDir);
            Assert.NotNull(third);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ConfigStore_CreatedDefaultsOnLastLoad_DistinguishesFirstRunMigrationAndExisting()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-firstrun-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");
        var freshConfig = Path.Combine(tempDir, "fresh", "config.json");
        var migratedConfig = Path.Combine(tempDir, "migrated", "config.json");
        var legacyFile = Path.Combine(tempDir, "legacy", "appsettings.json");
        Directory.CreateDirectory(fakeHome);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyFile)!);

        try
        {
            // 1. Primeira execução limpa -> CreatedDefaultsOnLastLoad == true, sem gravar no disco
            var freshStore = new ConfigStore(freshConfig, legacyConfigPath: Path.Combine(tempDir, "none.json"), homeOverride: fakeHome);
            var defaults = freshStore.Load()!;
            Assert.True(freshStore.CreatedDefaultsOnLastLoad);
            Assert.False(File.Exists(freshConfig));

            // 2. Após salvar, recarregar do disco -> false
            freshStore.Save(defaults);
            freshStore.Load();
            Assert.False(freshStore.CreatedDefaultsOnLastLoad);

            // 3. Migração de appsettings.json legado -> false (grava e não pausa quem já usava)
            File.WriteAllText(legacyFile, """{ "WatcherSettings": { "ExecutionIntervalMinutes": 10, "Folders": [] } }""");
            var migratedStore = new ConfigStore(migratedConfig, legacyConfigPath: legacyFile, homeOverride: fakeHome);
            migratedStore.Load();
            Assert.False(migratedStore.CreatedDefaultsOnLastLoad);
            Assert.True(File.Exists(migratedConfig));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FirstRun_RestartWithoutSaving_DoesNotWriteConfigAndMovesNothing()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dr-firstrun-restart-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");
        var downloadsDir = Path.Combine(fakeHome, "Downloads");
        var configPath = Path.Combine(tempDir, "config", "config.json");
        var missingLegacy = Path.Combine(tempDir, "none.json");
        Directory.CreateDirectory(downloadsDir);

        try
        {
            var pdfPath = Path.Combine(downloadsDir, "importante.pdf");
            File.WriteAllText(pdfPath, "dados");
            File.SetLastWriteTimeUtc(pdfPath, DateTime.UtcNow.AddMinutes(-5));

            // 1ª execução: inicia e encerra sem salvar
            var run1 = new ConfigStore(configPath, legacyConfigPath: missingLegacy, homeOverride: fakeHome);
            run1.Load();
            Assert.True(run1.CreatedDefaultsOnLastLoad);
            Assert.False(File.Exists(configPath));

            // 2ª execução (após reinício sem salvar): ainda em primeira execução, daemon não move nada
            var run2 = new ConfigStore(configPath, legacyConfigPath: missingLegacy, homeOverride: fakeHome);
            run2.Load();
            Assert.True(run2.CreatedDefaultsOnLastLoad);
            Assert.False(File.Exists(configPath));

            var cycleSettings = run2.Load(fallbackToLastValid: true);
            Assert.Null(cycleSettings);
            Assert.True(File.Exists(pdfPath));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SettingsWindow_FormatLoadError_ReturnsPortugueseLineAndColumnForJsonSyntaxErrors()
    {
        var syntaxEx = Assert.ThrowsAny<JsonException>(() => WatcherSettings.FromJson("{ quebrado"));
        Assert.Equal("JSON inválido na linha 1, coluna 3.", SettingsWindow.FormatLoadError(syntaxEx));

        var semanticEx = Assert.Throws<JsonException>(() => WatcherSettings.FromJson("[1, 2]"));
        Assert.Contains("objeto JSON", SettingsWindow.FormatLoadError(semanticEx), StringComparison.Ordinal);
    }
}
