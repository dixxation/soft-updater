using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace soft_updater_api;

public record Package(string Id, int ProjectId, string Name, string? Asset, bool Enabled, bool Managed)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public AppTarget Target => new(ProjectId, Asset);
}

public record PackageEdit(int ProjectId, string Name, string? Asset, bool Enabled);

/// <summary>Один экземпляр API. Публикуем новую версию каталога только после записи на диск.</summary>
public class PackageCatalog
{
    private record Entry(Package Package, string? KeyHash);
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<string, Entry> _defaults;
    private Dictionary<string, Entry> _entries;
    private long _revision;

    public long Revision => Interlocked.Read(ref _revision);

    public PackageCatalog(ApiKeySettings settings, IConfiguration config, IWebHostEnvironment env)
    {
        _path = Path.Combine(env.ContentRootPath, config["Catalog:Directory"] ?? "data", "packages.json");
        _defaults = settings.Keys.Values.DistinctBy(ConfigId).ToDictionary(ConfigId, t =>
            new Entry(new Package(ConfigId(t), t.ProjectId, t.Asset ?? "Основная сборка", t.Asset, true, false), null));
        _entries = File.Exists(_path)
            ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_path))
              ?? throw new InvalidDataException("Invalid package catalog")
            : [];
    }

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // Ключи из конфига с одинаковым назначением управляются вместе.
    private static string ConfigId(AppTarget t) => Hash($"{t.ProjectId}:{t.Asset?.ToLowerInvariant()}");

    private Entry? Find(string id) =>
        _defaults.ContainsKey(id) || _entries.GetValueOrDefault(id)?.Package.Managed == true
            ? _entries.GetValueOrDefault(id) ?? _defaults.GetValueOrDefault(id)
            : null;

    public Package[] List()
    {
        lock (_gate)
            return _defaults.Keys.Union(_entries.Keys).Select(Find).OfType<Entry>()
                .Select(e => e.Package).OrderBy(p => p.ProjectId).ThenBy(p => p.Name).ToArray();
    }

    public AppTarget? Resolve(string key, AppTarget? configured)
    {
        lock (_gate)
        {
            var hash = configured is null ? Hash(key) : null;
            var entry = configured is null
                ? _entries.Values.FirstOrDefault(e => e.KeyHash == hash)
                : Find(ConfigId(configured));
            return entry?.Package.Enabled == true ? entry.Package.Target : null;
        }
    }

    public (Package Package, string? Key)? Save(string? id, PackageEdit edit)
    {
        lock (_gate)
        {
            var old = id is null ? null : Find(id);
            if (id is not null && old?.Package.ProjectId != edit.ProjectId) return null;

            var key = old is null ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) : null;
            var package = new Package(id ?? Guid.NewGuid().ToString("N"), edit.ProjectId, edit.Name.Trim(),
                string.IsNullOrWhiteSpace(edit.Asset) ? null : edit.Asset.Trim(), edit.Enabled,
                old?.Package.Managed ?? true);
            var next = new Dictionary<string, Entry>(_entries)
            {
                [package.Id] = new(package, key is null ? old?.KeyHash : Hash(key))
            };
            Commit(next);
            return (package, key);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var next = new Dictionary<string, Entry>(_entries);
            if (!next.Remove(id)) return _defaults.ContainsKey(id);
            Commit(next);
            return true;
        }
    }

    private void Commit(Dictionary<string, Entry> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(next));
        File.Move(temp, _path, overwrite: true);
        _entries = next;
        Interlocked.Increment(ref _revision);
    }
}
