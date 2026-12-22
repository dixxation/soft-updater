using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace soft_updater_api;

public record Package(string Id, int ProjectId, string Name, string? Asset, bool Enabled, bool Managed, string[] Markers)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public AppTarget Target => new(ProjectId, Asset);
}

public record PackageEdit(int ProjectId, string Name, string? Asset, bool Enabled, string[] Markers);

/// <summary>Один экземпляр API. Публикуем новую версию каталога только после записи на диск.</summary>
public class PackageCatalog
{
    private readonly ApiKeySettings _settings;
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<string, Package> _defaults;
    private Dictionary<string, Package> _entries;
    private Dictionary<string, Package> _byMarker;
    private long _revision;

    public long Revision => Interlocked.Read(ref _revision);

    public PackageCatalog(ApiKeySettings settings, IConfiguration config, IWebHostEnvironment env)
    {
        _path = Path.Combine(env.ContentRootPath, config["Catalog:Directory"] ?? "data", "packages.json");
        _settings = settings;
        if (settings.Keys.ContainsKey(settings.MasterKey))
            throw new InvalidDataException("Master key cannot be used as an application marker");
        _defaults = settings.Keys.GroupBy(pair => ConfigId(pair.Value)).ToDictionary(group => group.Key, group =>
        {
            var target = group.First().Value;
            return new Package(group.Key, target.ProjectId, target.Asset ?? "Основная сборка", target.Asset,
                true, false, group.Select(pair => pair.Key).ToArray());
        });
        _entries = File.Exists(_path)
            ? JsonSerializer.Deserialize<Dictionary<string, Package>>(File.ReadAllText(_path))
              ?? throw new InvalidDataException("Invalid package catalog")
            : [];
        if (_entries.Values.Any(p => p.Markers is not { Length: > 0 }))
            throw new InvalidDataException("Missing package markers in packages.json");
        _byMarker = Index(_entries);
    }

    private Dictionary<string, Package> Index(Dictionary<string, Package> entries)
    {
        var index = new Dictionary<string, Package>(StringComparer.Ordinal);
        foreach (var package in Packages(entries))
        foreach (var marker in package.Markers)
        {
            if (Reserved(marker, package.Id) || !index.TryAdd(marker, package))
                throw new InvalidDataException("Conflicting package markers in configuration and catalog");
        }
        return index;
    }

    // Стабильный ID исходной группы из Compose, независимо от правок в панели.
    private static string ConfigId(AppTarget t) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{t.ProjectId}:{t.Asset?.ToLowerInvariant()}")));

    private bool Reserved(string marker, string? id) =>
        marker == _settings.MasterKey ||
        (_settings.Keys.TryGetValue(marker, out var configured) && ConfigId(configured) != id);

    private IEnumerable<Package> Packages(Dictionary<string, Package> entries) =>
        _defaults.Values.Select(p => entries.GetValueOrDefault(p.Id) ?? p)
            .Concat(entries.Values.Where(p => p.Managed));

    public Package[] List()
    {
        lock (_gate)
            return Packages(_entries).OrderBy(p => p.ProjectId).ThenBy(p => p.Name).ToArray();
    }

    public AppTarget? Resolve(string marker)
    {
        lock (_gate)
            return _byMarker.TryGetValue(marker, out var p) && p.Enabled ? p.Target : null;
    }

    public (Package? Package, bool Conflict) Save(string? id, PackageEdit edit)
    {
        lock (_gate)
        {
            var old = id is null ? null : Packages(_entries).FirstOrDefault(p => p.Id == id);
            if (id is not null && old?.ProjectId != edit.ProjectId) return (null, false);

            // Исходные маркеры остаются за своим пакетом, чтобы сброс всегда был возможен.
            foreach (var marker in edit.Markers)
            {
                if (Reserved(marker, id) || (_byMarker.TryGetValue(marker, out var owner) && owner.Id != id))
                    return (null, true);
            }

            var package = new Package(id ?? Guid.NewGuid().ToString("N"), edit.ProjectId, edit.Name.Trim(),
                string.IsNullOrWhiteSpace(edit.Asset) ? null : edit.Asset.Trim(), edit.Enabled,
                old?.Managed ?? true, edit.Markers);
            Commit(new Dictionary<string, Package>(_entries) { [package.Id] = package });
            return (package, false);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var next = new Dictionary<string, Package>(_entries);
            if (!next.Remove(id)) return _defaults.ContainsKey(id);
            Commit(next);
            return true;
        }
    }

    private void Commit(Dictionary<string, Package> next)
    {
        var index = Index(next);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(next));
        File.Move(temp, _path, overwrite: true);
        _entries = next;
        _byMarker = index;
        Interlocked.Increment(ref _revision);
    }
}
