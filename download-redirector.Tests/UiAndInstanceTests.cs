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
            // 1. Primeira execução limpa -> CreatedDefaultsOnLastLoad == true
            var freshStore = new ConfigStore(freshConfig, legacyConfigPath: Path.Combine(tempDir, "none.json"), homeOverride: fakeHome);
            freshStore.Load();
            Assert.True(freshStore.CreatedDefaultsOnLastLoad);

            // 2. Segunda carga do mesmo arquivo já existente -> false
            freshStore.Load();
            Assert.False(freshStore.CreatedDefaultsOnLastLoad);

            // 3. Migração de appsettings.json legado -> false (não pausa quem já usava)
            File.WriteAllText(legacyFile, """{ "WatcherSettings": { "ExecutionIntervalMinutes": 10, "Folders": [] } }""");
            var migratedStore = new ConfigStore(migratedConfig, legacyConfigPath: legacyFile, homeOverride: fakeHome);
            migratedStore.Load();
            Assert.False(migratedStore.CreatedDefaultsOnLastLoad);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
