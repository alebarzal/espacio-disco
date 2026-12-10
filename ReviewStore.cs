using System.Text.Json;

namespace EspacioDisco;

/// <summary>Rutas que el usuario ha marcado como revisadas en «Revisa antes». Se guardan entre sesiones.</summary>
public static class ReviewStore
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EspacioDisco", "revisados.json");

    private static readonly HashSet<string> Paths = Load();

    private static HashSet<string> Load()
    {
        try
        {
            if (File.Exists(StorePath))
                return new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StorePath)) ?? new(),
                    StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static bool Contains(string path) => Paths.Contains(path);

    public static void Set(string path, bool reviewed)
    {
        if (reviewed) Paths.Add(path); else Paths.Remove(path);
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(Paths.Order(StringComparer.OrdinalIgnoreCase).ToList()));
        }
        catch { }
    }
}
