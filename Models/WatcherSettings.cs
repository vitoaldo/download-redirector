using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace download_redirector.Models;

public sealed class WatcherSettings
{
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 1440;
    public const int DefaultIntervalMinutes = 20;

    public int ExecutionIntervalMinutes { get; set; } = DefaultIntervalMinutes;
    public List<WatchedFolder> Folders { get; set; } = [];

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Lê tanto o formato direto quanto o formato legado envolvido em "WatcherSettings",
    /// removendo entradas nulas em listas para evitar falhas por JSON editado à mão.
    /// </summary>
    public static WatcherSettings FromJson(string json)
    {
        using var document = JsonDocument.Parse(json, DocumentOptions);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("O arquivo de configuração deve conter um objeto JSON.");
        }

        JsonElement target = document.RootElement;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Name.Equals("WatcherSettings", StringComparison.OrdinalIgnoreCase))
            {
                if (property.Value.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("A seção WatcherSettings deve ser um objeto JSON.");
                }

                target = property.Value;
                break;
            }
        }

        var settings = target.Deserialize(AppJsonContext.Default.WatcherSettings)
            ?? throw new JsonException("Não foi possível desserializar as configurações.");

        settings.RemoveNullEntries();
        return settings;
    }

    private void RemoveNullEntries()
    {
        Folders = (Folders ?? [])
            .Where(static folder => folder is not null)
            .ToList();

        foreach (var folder in Folders)
        {
            folder.Targets = (folder.Targets ?? [])
                .Where(static target => target is not null)
                .ToList();

            foreach (var target in folder.Targets)
            {
                target.Extensions = (target.Extensions ?? [])
                    .Where(static ext => !string.IsNullOrWhiteSpace(ext))
                    .ToList();
            }
        }
    }
}

public sealed class WatchedFolder
{
    public string SourcePath { get; set; } = string.Empty;
    public string DefaultTargetPath { get; set; } = string.Empty;
    public List<TargetFolder> Targets { get; set; } = [];
}

public sealed class TargetFolder
{
    public string TargetPath { get; set; } = string.Empty;
    public List<string> Extensions { get; set; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(WatcherSettings))]
internal partial class AppJsonContext : JsonSerializerContext
{
    public static AppJsonContext WriteContext { get; } = new(new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    });
}
