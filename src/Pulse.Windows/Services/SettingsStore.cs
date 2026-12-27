using System.IO;
using System.Text.Json;
using Pulse.Core.Models;

namespace Pulse.Windows.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly string _settingsPath;

    public string DataDirectory { get; }

    public SettingsStore()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PulseWindows");
        Directory.CreateDirectory(DataDirectory);
        _settingsPath = Path.Combine(DataDirectory, "settings.json");
    }

    public AppSettings Load()
    {
        lock (_gate)
        {
            AppSettings settings;
            if (File.Exists(_settingsPath))
            {
                try
                {
                    var text = File.ReadAllText(_settingsPath);
                    settings = JsonSerializer.Deserialize<AppSettings>(text, JsonOptions) ?? new AppSettings();
                }
                catch
                {
                    settings = new AppSettings();
                }
            }
            else
            {
                settings = new AppSettings();
            }

            if (string.IsNullOrWhiteSpace(settings.InstallationId))
            {
                settings.InstallationId = $"win-{Guid.NewGuid():N}";
                SaveUnsafe(settings);
            }

            return settings;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            SaveUnsafe(settings);
        }
    }

    private void SaveUnsafe(AppSettings settings)
    {
        var tmp = _settingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, _settingsPath, overwrite: true);
    }
}
