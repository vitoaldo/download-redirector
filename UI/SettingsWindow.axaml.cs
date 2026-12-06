using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using download_redirector.Models;
using download_redirector.Services;

namespace download_redirector.UI;

public sealed partial class SettingsWindow : Window
{
    private readonly ConfigStore _configStore = null!;
    private readonly Action _onOpenConfigFile = null!;
    private readonly Action<bool> _onSavedOrReloaded = null!;
    private readonly SettingsViewState _state = null!;

    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(
        ConfigStore configStore,
        bool isFirstRunPaused,
        Action onOpenConfigFile,
        Action<bool> onSavedOrReloaded)
    {
        _configStore = configStore;
        _onOpenConfigFile = onOpenConfigFile;
        _onSavedOrReloaded = onSavedOrReloaded;

        _state = new SettingsViewState(configStore.ConfigPath, isFirstRunPaused);
        DataContext = _state;
        InitializeComponent();

        LoadIntoState();
    }

    public void ClearFirstRunState() => _state.IsFirstRunPaused = false;

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _state.Folders.Clear();
        Icon = null;
        DataContext = null;
    }

    private void LoadIntoState()
    {
        _state.ValidationErrorMessage = null;

        try
        {
            var settings = _configStore.Load()!;
            _state.LoadErrorMessage = null;
            PopulateFromSettings(settings);
        }
        catch (Exception ex)
        {
            _state.LoadErrorMessage = FormatLoadError(ex);

            // Se já existe uma última config válida em memória, mostra para referência sem sobrescrever o disco.
            var lastValid = _configStore.Load(fallbackToLastValid: true);
            if (lastValid is not null)
            {
                PopulateFromSettings(lastValid);
            }
            else
            {
                _state.IntervalMinutes = WatcherSettings.DefaultIntervalMinutes;
                _state.Folders.Clear();
            }
        }
    }

    private void PopulateFromSettings(WatcherSettings settings)
    {
        _state.IntervalMinutes = Math.Clamp(
            settings.ExecutionIntervalMinutes,
            WatcherSettings.MinIntervalMinutes,
            WatcherSettings.MaxIntervalMinutes);

        _state.Folders.Clear();
        foreach (var folder in settings.Folders)
        {
            if (folder is null) continue;
            var folderRow = new FolderRow
            {
                SourcePath = folder.SourcePath,
                DefaultTargetPath = folder.DefaultTargetPath
            };

            foreach (var target in folder.Targets ?? [])
            {
                if (target is null) continue;
                folderRow.Rules.Add(new RuleRow(folderRow)
                {
                    TargetPath = target.TargetPath,
                    ExtensionsText = string.Join(", ", target.Extensions ?? [])
                });
            }

            _state.Folders.Add(folderRow);
        }
    }

    private WatcherSettings BuildSettingsFromState()
    {
        int interval = (int)Math.Round(_state.IntervalMinutes ?? WatcherSettings.DefaultIntervalMinutes);
        var folders = new List<WatchedFolder>(_state.Folders.Count);

        foreach (var folderRow in _state.Folders)
        {
            var targets = new List<TargetFolder>(folderRow.Rules.Count);
            foreach (var ruleRow in folderRow.Rules)
            {
                var extensions = RuleRow.ParseExtensions(ruleRow.ExtensionsText);
                ruleRow.ExtensionsText = string.Join(", ", extensions);
                targets.Add(new TargetFolder
                {
                    TargetPath = ruleRow.TargetPath.Trim(),
                    Extensions = extensions
                });
            }

            folders.Add(new WatchedFolder
            {
                SourcePath = folderRow.SourcePath.Trim(),
                DefaultTargetPath = folderRow.DefaultTargetPath.Trim(),
                Targets = targets
            });
        }

        return new WatcherSettings
        {
            ExecutionIntervalMinutes = interval,
            Folders = folders
        };
    }

    private void OnAddFolderClick(object? sender, RoutedEventArgs e)
    {
        _state.ValidationErrorMessage = null;
        _state.Folders.Add(new FolderRow());
    }

    private void OnRemoveFolderClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: FolderRow row })
        {
            _state.Folders.Remove(row);
        }
    }

    private void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: FolderRow folder })
        {
            folder.Rules.Add(new RuleRow(folder));
        }
    }

    private void OnRemoveRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: RuleRow rule })
        {
            rule.Parent.Rules.Remove(rule);
        }
    }

    private async void OnBrowseSourceClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: FolderRow folder } &&
            await PickFolderAsync("Selecionar pasta de origem", folder.SourcePath) is { Length: > 0 } picked)
        {
            folder.SourcePath = picked;
        }
    }

    private async void OnBrowseDefaultTargetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: FolderRow folder } &&
            await PickFolderAsync("Selecionar destino padrão", folder.DefaultTargetPath) is { Length: > 0 } picked)
        {
            folder.DefaultTargetPath = picked;
        }
    }

    private async void OnBrowseRuleTargetClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: RuleRow rule } &&
            await PickFolderAsync("Selecionar pasta de destino da regra", rule.TargetPath) is { Length: > 0 } picked)
        {
            rule.TargetPath = picked;
        }
    }

    private async Task<string?> PickFolderAsync(string title, string? currentPath)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanPickFolder) return null;

        try
        {
            IStorageFolder? startLocation = null;
            if (ConfigStore.TryResolvePath(currentPath, out var resolved, out _) && Directory.Exists(resolved))
            {
                startLocation = await storage.TryGetFolderFromPathAsync(resolved);
            }

            var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                SuggestedStartLocation = startLocation
            });

            return picked.FirstOrDefault()?.TryGetLocalPath();
        }
        catch (Exception ex)
        {
            _state.ValidationErrorMessage = $"Não foi possível abrir o seletor de pastas: {ex.Message}";
            return null;
        }
    }

    private void OnOpenConfigFileClick(object? sender, RoutedEventArgs e)
    {
        if (!File.Exists(_configStore.ConfigPath))
        {
            _state.ValidationErrorMessage = "O arquivo ainda não existe no disco. Clique em Salvar primeiro para criá-lo.";
            return;
        }

        _onOpenConfigFile();
    }

    internal static string FormatLoadError(Exception ex)
    {
        if (ex is JsonException { LineNumber: >= 0 } jsonEx)
        {
            long line = jsonEx.LineNumber.Value + 1;
            long col = (jsonEx.BytePositionInLine ?? 0) + 1;
            return $"JSON inválido na linha {line}, coluna {col}.";
        }

        return ex.Message;
    }

    private void OnReloadFromDiskClick(object? sender, RoutedEventArgs e)
    {
        LoadIntoState();
        if (!_state.HasLoadError)
        {
            _onSavedOrReloaded(false);
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        var settings = BuildSettingsFromState();
        var errors = ConfigStore.Validate(settings);
        if (errors.Count > 0)
        {
            _state.ValidationErrorMessage = string.Join(Environment.NewLine, errors);
            return;
        }

        try
        {
            _configStore.Save(settings);
            _state.ValidationErrorMessage = null;
            _state.LoadErrorMessage = null;
            _onSavedOrReloaded(true);
            Close();
        }
        catch (Exception ex)
        {
            _state.ValidationErrorMessage = $"Erro ao salvar: {ex.Message}";
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        return true;
    }

    protected void RaisePropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class SettingsViewState : ObservableObject
{
    private decimal? _intervalMinutes = WatcherSettings.DefaultIntervalMinutes;
    private bool _isFirstRunPaused;
    private string? _loadErrorMessage;
    private string? _validationErrorMessage;

    public string ConfigPath { get; }
    public string SaveButtonText => _isFirstRunPaused ? "Salvar e ativar" : "Salvar";
    public ObservableCollection<FolderRow> Folders { get; } = [];

    public bool IsFirstRunPaused
    {
        get => _isFirstRunPaused;
        set
        {
            if (SetField(ref _isFirstRunPaused, value))
                RaisePropertyChanged(nameof(SaveButtonText));
        }
    }

    public decimal? IntervalMinutes
    {
        get => _intervalMinutes;
        set => SetField(ref _intervalMinutes, value);
    }

    public string? LoadErrorMessage
    {
        get => _loadErrorMessage;
        set
        {
            if (SetField(ref _loadErrorMessage, value))
                RaisePropertyChanged(nameof(HasLoadError));
        }
    }

    public bool HasLoadError => !string.IsNullOrWhiteSpace(_loadErrorMessage);

    public string? ValidationErrorMessage
    {
        get => _validationErrorMessage;
        set
        {
            if (SetField(ref _validationErrorMessage, value))
                RaisePropertyChanged(nameof(HasValidationError));
        }
    }

    public bool HasValidationError => !string.IsNullOrWhiteSpace(_validationErrorMessage);

    public SettingsViewState(string configPath, bool isFirstRunPaused)
    {
        ConfigPath = configPath;
        _isFirstRunPaused = isFirstRunPaused;
    }
}

public sealed class FolderRow : ObservableObject
{
    private string _sourcePath = string.Empty;
    private string _defaultTargetPath = string.Empty;

    public string SourcePath
    {
        get => _sourcePath;
        set => SetField(ref _sourcePath, value);
    }

    public string DefaultTargetPath
    {
        get => _defaultTargetPath;
        set => SetField(ref _defaultTargetPath, value);
    }

    public ObservableCollection<RuleRow> Rules { get; } = [];
}

public sealed class RuleRow(FolderRow parent) : ObservableObject
{
    private static readonly char[] Separators = [',', ';', ' ', '\t', '\r', '\n'];

    private string _targetPath = string.Empty;
    private string _extensionsText = string.Empty;

    public FolderRow Parent { get; } = parent;

    public string TargetPath
    {
        get => _targetPath;
        set => SetField(ref _targetPath, value);
    }

    public string ExtensionsText
    {
        get => _extensionsText;
        set => SetField(ref _extensionsText, value);
    }

    /// <summary>
    /// Normaliza extensões digitadas pelo usuário: aceita vírgula/espaço/ponto-e-vírgula,
    /// garante ponto inicial, converte para minúsculas e remove duplicatas preservando a ordem.
    /// </summary>
    public static List<string> ParseExtensions(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var token in text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = token.TrimStart('.');
            if (normalized.Length == 0) continue;

            var ext = "." + normalized.ToLowerInvariant();
            if (seen.Add(ext))
            {
                result.Add(ext);
            }
        }

        return result;
    }
}
