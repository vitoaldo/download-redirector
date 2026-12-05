using System.Text.Json;
using System.Text.Json.Serialization;

namespace download_redirector.Models;

public sealed class WatcherSettings
{
    public int ExecutionIntervalMinutes { get; set; } = 20;
    public List<WatchedFolder> Folders { get; set; } = [];

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Lê tanto o formato direto quanto o formato legado envolvido em "WatcherSettings".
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

        return target.Deserialize(AppJsonContext.Default.WatcherSettings)
            ?? throw new JsonException("Não foi possível desserializar as configurações.");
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
internal partial class AppJsonContext : JsonSerializerContext;
