using System.Text.Json;
using Netwerk.Core;

namespace Netwerk.Storage;

public sealed class DashboardStore
{
    private readonly string _filePath;
    private readonly Lock _lock = new();
    private List<DashboardLayout> _cache = [];
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public DashboardStore(string filePath)
    {
        _filePath = filePath;
        LoadOrSeed();
    }

    private void LoadOrSeed()
    {
        lock (_lock)
        {
            if (File.Exists(_filePath))
            {
                try
                {
                    var json = File.ReadAllText(_filePath);
                    var loaded = JsonSerializer.Deserialize<List<DashboardLayout>>(json, JsonOptions);
                    if (loaded is { Count: > 0 })
                    {
                        _cache = loaded;
                        return;
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("DashboardStore", $"Failed to parse {_filePath}, recreating defaults: {ex.Message}");
                }
            }

            _cache =
            [
                new DashboardLayout
                {
                    Id = "default",
                    Name = "Network Operations",
                    Widgets =
                    [
                        new DashboardWidget { Id = "w-devices", Type = "fleet-status", Title = "Device Health", X = 0, Y = 0, W = 4, H = 2 },
                        new DashboardWidget { Id = "w-alarms", Type = "active-alarms", Title = "Active Alarms", X = 4, Y = 0, W = 4, H = 2 },
                        new DashboardWidget { Id = "w-tests", Type = "test-pass-rate", Title = "Synthetic Tests", X = 8, Y = 0, W = 4, H = 2 },
                        new DashboardWidget { Id = "w-latency", Type = "latency-chart", Title = "Latency Trends", X = 0, Y = 2, W = 6, H = 3 },
                        new DashboardWidget { Id = "w-vlans", Type = "vlan-summary", Title = "VLAN Overview", X = 6, Y = 2, W = 6, H = 3 }
                    ]
                }
            ];
            PersistLocked();
        }
    }

    public IReadOnlyList<DashboardLayout> GetAll()
    {
        lock (_lock)
        {
            return _cache.ToList();
        }
    }

    public DashboardLayout Upsert(DashboardLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (string.IsNullOrWhiteSpace(layout.Id))
        {
            layout.Id = Guid.NewGuid().ToString("N")[..8];
        }

        layout.UpdatedAt = DateTimeOffset.UtcNow;

        lock (_lock)
        {
            var idx = _cache.FindIndex(d => string.Equals(d.Id, layout.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _cache[idx] = layout;
            }
            else
            {
                _cache.Add(layout);
            }

            PersistLocked();
        }

        return layout;
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            var removed = _cache.RemoveAll(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed)
            {
                PersistLocked();
            }

            return removed;
        }
    }

    private void PersistLocked()
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = _filePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_cache, JsonOptions));
        File.Move(tmp, _filePath, overwrite: true);
    }
}
