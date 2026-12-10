using Avalonia.Media;
using Material.Icons;

namespace EspacioDisco;

public enum Verdict { Safe, Review, Keep, Info }
public enum GroupAction { None, Recycle, Cleanmgr, Apps, MarkReviewed }

public sealed record Advice(Verdict Verdict, string Text);

public sealed class SuggestionGroup
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public Verdict Verdict { get; init; }
    public GroupAction Action { get; init; }
    public List<(Node node, string detail)> Items { get; } = new();
    public long Total => Items.Sum(i => i.node.Size);
}

/// <summary>Decide qué se puede borrar, qué conviene revisar y qué no hay que tocar a mano.</summary>
public static class Advisor
{
    private const long MB = 1L << 20, GB = 1L << 30;

    [Flags]
    private enum Zone { None = 0, System = 1, Programs = 2, AppData = 4, Downloads = 8, Games = 16, OldWindows = 32 }

    private static readonly StringComparer Ic = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> Archives = new(Ic) { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".cab" };
    private static readonly HashSet<string> DiskImages = new(Ic) { ".iso", ".img", ".bin", ".cue", ".nrg", ".dmg", ".wbfs", ".nsp", ".xci", ".cso", ".chd" };
    private static readonly HashSet<string> VirtualDisks = new(Ic) { ".vhd", ".vhdx", ".avhdx", ".vmdk", ".vdi", ".qcow2", ".hdd", ".sparsebundle" };
    private static readonly HashSet<string> Installers = new(Ic) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle", ".dmg", ".pkg" };
    // Carpetas de datos de herramientas en el perfil del usuario: se tratan como datos de programas.
    private static readonly HashSet<string> ToolDataDirs = new(Ic) { ".android", ".nuget", ".m2", ".cargo", ".rustup", ".vscode", ".docker", ".minikube", ".ollama", ".cache" };
    private static readonly HashSet<string> AlwaysRegenerable = new(Ic) { "node_modules", "__pycache__", ".pytest_cache", ".mypy_cache", ".next", ".nuxt", ".parcel-cache", ".turbo", ".angular" };

    // ───────────── Zonas ─────────────

    private static Zone Child(Zone z, string name, bool parentIsDriveRoot)
    {
        if (Native.IsMac)
        {
            if (parentIsDriveRoot)
            {
                if (name is "System" or "usr" or "bin" or "sbin" or "private" or "dev" or "Volumes" or "cores" or "etc" or "var") return z | Zone.System;
                if (name is "Applications" or "opt") return z | Zone.Programs;
                if (name is "Library") return z | Zone.AppData;
            }
            if (Ic.Equals(name, "Library") || ToolDataDirs.Contains(name)) return z | Zone.AppData;
            if (Ic.Equals(name, ".Trash")) return z | Zone.System;
            if (Ic.Equals(name, "Downloads") || Ic.Equals(name, "Descargas")) return z | Zone.Downloads;
            if (Ic.Equals(name, "Applications") && (z & Zone.AppData) == 0) return z | Zone.Programs;
            if (Ic.Equals(name, "steamapps")) return z | Zone.Games;
            return z;
        }
        if (parentIsDriveRoot)
        {
            if (Ic.Equals(name, "Windows") || Ic.Equals(name, "$Recycle.Bin") || Ic.Equals(name, "System Volume Information")
                || Ic.Equals(name, "Recovery") || Ic.Equals(name, "$WinREAgent") || Ic.Equals(name, "Boot"))
                return z | Zone.System;
            if (Ic.Equals(name, "Program Files") || Ic.Equals(name, "Program Files (x86)")) return z | Zone.Programs;
            if (Ic.Equals(name, "ProgramData")) return z | Zone.AppData;
            if (Ic.Equals(name, "Windows.old") || Ic.Equals(name, "$Windows.~BT") || Ic.Equals(name, "$Windows.~WS")) return z | Zone.OldWindows;
        }
        if (Ic.Equals(name, "AppData") || ToolDataDirs.Contains(name)) return z | Zone.AppData;
        if (Ic.Equals(name, "Downloads") || Ic.Equals(name, "Descargas")) return z | Zone.Downloads;
        if (Ic.Equals(name, "steamapps") || Ic.Equals(name, "Epic Games") || Ic.Equals(name, "XboxGames")) return z | Zone.Games;
        return z;
    }

    private static Zone ZoneOfPath(string fullPath, out bool isDriveRoot)
    {
        var root = Path.GetPathRoot(fullPath) ?? "";
        var rest = fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        isDriveRoot = rest.Length == 0;
        var z = Zone.None;
        for (int i = 0; i < rest.Length; i++) z = Child(z, rest[i], i == 0);
        return z;
    }

    // ───────────── Reglas ─────────────

    private static bool SiblingFile(Node dir, Func<string, bool> pred) =>
        dir.Parent?.Children?.Any(c => c.Kind == NodeKind.File && pred(c.Name)) == true;

    private static string? Regenerable(Node dir)
    {
        string n = dir.Name;
        if (AlwaysRegenerable.Contains(n))
            return Ic.Equals(n, "node_modules") ? "Dependencias de npm: se recuperan con «npm install»." : "Caché de compilación: se regenera sola.";
        if ((Ic.Equals(n, "bin") || Ic.Equals(n, "obj")) &&
            SiblingFile(dir, f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                                  || f.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase)))
            return "Salida de compilación de .NET: se regenera al compilar.";
        if ((Ic.Equals(n, "build") || Ic.Equals(n, ".cxx")) &&
            SiblingFile(dir, f => f.StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase) || Ic.Equals(f, "CMakeLists.txt")))
            return "Salida de compilación (Gradle/CMake): se regenera al compilar.";
        if (Ic.Equals(n, ".gradle") && dir.Parent?.Parent != null &&
            SiblingFile(dir, f => f.StartsWith("settings.gradle", StringComparison.OrdinalIgnoreCase) || f.StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase)))
            return "Caché de Gradle del proyecto: se regenera al compilar.";
        if (Ic.Equals(n, "target") && SiblingFile(dir, f => Ic.Equals(f, "Cargo.toml") || Ic.Equals(f, "pom.xml")))
            return "Salida de compilación (Rust/Maven): se regenera al compilar.";
        return null;
    }

    private static string ArchiveBase(string name)
    {
        var b = Path.GetFileNameWithoutExtension(name);
        if (b.EndsWith(".tar", StringComparison.OrdinalIgnoreCase)) b = b[..^4];
        // "pelicula.part1.rar" → "pelicula"
        int part = b.LastIndexOf(".part", StringComparison.OrdinalIgnoreCase);
        if (part > 0) b = b[..part];
        return b;
    }

    private static Node? ExtractedSibling(Node file)
    {
        if (!Archives.Contains(Path.GetExtension(file.Name))) return null;
        var b = ArchiveBase(file.Name);
        return file.Parent?.Children?.FirstOrDefault(c => c.IsDir && Ic.Equals(c.Name, b) && c.Size > 0);
    }

    private static bool IsVirtualDisk(string ext, Zone z) =>
        VirtualDisks.Contains(ext) || (Ic.Equals(ext, ".img") && (z & (Zone.AppData | Zone.Programs)) != 0);

    private static int Age(Node n) => n.Day > 0 ? Fmt.Today - n.Day : 0;

    private static string Since(Node n) => n.Day > 0 ? "Sin cambios desde " + Fmt.Ago(n.Day) : "";

    // ───────────── Análisis completo ─────────────

    public static List<SuggestionGroup> Analyze(Node root)
    {
        var g = new Groups();
        var z0 = ZoneOfPath(root.RootPath ?? root.Name, out bool isDrive);
        Walk(root, z0, isDrive, false, g);

        // Duplicados: mismo nombre + tamaño. Se sugiere borrar todas las copias salvo la más reciente.
        foreach (var list in g.Dups.Values.Where(l => l.Count > 1))
        {
            var keep = list.MaxBy(n => n.Day)!;
            foreach (var n in list.Where(n => n != keep))
                g.Duplicates.Items.Add((n, $"Otra copia en {keep.Parent?.FullPath}"));
        }

        var all = new[]
        {
            g.Build, g.Installers, g.Extracted, g.OldWindows,
            g.OldArchives, g.OldDownloads, g.Unused, g.Forgotten, g.Duplicates,
            g.VDisks, g.Games, g.Programs, g.System,
        };
        foreach (var grp in all) grp.Items.Sort((a, b) => b.node.Size.CompareTo(a.node.Size));
        return all.Where(x => x.Items.Count > 0).ToList();
    }

    private sealed class Groups
    {
        public readonly SuggestionGroup Build = new()
        {
            Title = "Carpetas de compilación", Verdict = Verdict.Safe, Action = GroupAction.Recycle,
            Description = "node_modules, build, bin/obj, cachés de Gradle… Se vuelven a crear solas la próxima vez que compiles el proyecto.",
        };
        public readonly SuggestionGroup Installers = new()
        {
            Title = "Instaladores descargados", Verdict = Verdict.Safe, Action = GroupAction.Recycle,
            Description = "Programas en Descargas que ya instalaste hace tiempo. Si los vuelves a necesitar, se descargan de nuevo.",
        };
        public readonly SuggestionGroup Extracted = new()
        {
            Title = "Comprimidos ya extraídos", Verdict = Verdict.Safe, Action = GroupAction.Recycle,
            Description = "RAR, ZIP o 7z que tienen al lado una carpeta con el mismo nombre: ya los descomprimiste.",
        };
        public readonly SuggestionGroup OldWindows = new()
        {
            Title = "Instalaciones antiguas de Windows", Verdict = Verdict.Safe, Action = GroupAction.Cleanmgr,
            Description = "Copia de la versión anterior de Windows. Se borra con el Liberador de espacio → «Limpiar archivos del sistema» (no a mano).",
        };
        public readonly SuggestionGroup OldArchives = new()
        {
            Title = "Comprimidos e ISO antiguos", Verdict = Verdict.Review,
            Description = "RAR, ZIP, 7z, ISO y similares de más de 100 MB sin tocar en más de 2 meses. Si ya tienes lo que contienen, sobran.",
        };
        public readonly SuggestionGroup OldDownloads = new()
        {
            Title = "Descargas antiguas", Verdict = Verdict.Review,
            Description = "Archivos de más de 50 MB en Descargas que llevan más de 6 meses ahí. Casi siempre son cosas que ya usaste.",
        };
        public readonly SuggestionGroup Unused = new()
        {
            Title = "Archivos grandes sin tocar", Verdict = Verdict.Review,
            Description = "Más de 200 MB y sin cambios desde hace más de 6 meses.",
        };
        public readonly SuggestionGroup Forgotten = new()
        {
            Title = "Carpetas olvidadas", Verdict = Verdict.Review,
            Description = "Más de 1 GB y nada de lo que hay dentro ha cambiado en más de un año.",
        };
        public readonly SuggestionGroup Duplicates = new()
        {
            Title = "Posibles duplicados", Verdict = Verdict.Review,
            Description = "Mismo nombre y mismo tamaño en sitios distintos. Se lista la copia más antigua de cada pareja; compruébalo antes de borrar.",
        };
        public readonly SuggestionGroup VDisks = new()
        {
            Title = "Discos virtuales y emuladores", Verdict = Verdict.Keep,
            Description = "Discos de emuladores o máquinas virtuales (Play Games, MuMu, BlueStacks, Android, WSL, Docker, Parallels…). Si lo borras a mano el programa se rompe: libera espacio desde el propio programa o desinstalándolo.",
        };
        public readonly SuggestionGroup Games = new()
        {
            Title = "Juegos instalados", Verdict = Verdict.Keep,
            Description = "No borres la carpeta: desinstala desde Steam, Epic o Xbox los que ya no juegues. Así se libera todo sin dejar restos.",
        };
        public readonly SuggestionGroup Programs = new()
        {
            Title = "Programas grandes", Verdict = Verdict.Keep, Action = GroupAction.Apps,
            Description = Native.IsMac
                ? "Para quitar una app, muévela a la papelera (clic derecho). Algunas, como Adobe, Office o antivirus, traen su propio desinstalador que limpia mejor."
                : "Para quitarlos, desinstálalos desde Configuración → Aplicaciones; borrar la carpeta deja el programa roto.",
        };
        public readonly SuggestionGroup System = new()
        {
            Title = "Archivos de Windows", Verdict = Verdict.Keep,
            Description = Native.IsMac
                ? "Memoria virtual e imagen de reposo de macOS. Las gestiona el sistema: no se borran a mano."
                : "Memoria virtual e hibernación. No se borran a mano; la hibernación se puede desactivar desde la pestaña Limpieza.",
        };
        public readonly Dictionary<(string, long), List<Node>> Dups = new();
    }

    private static void Walk(Node d, Zone z, bool isDriveRoot, bool claimed, Groups g)
    {
        if (d.Children == null) return;
        bool programsRoot = (z & Zone.Programs) != 0 && d.Parent != null && (Native.IsMac
            ? Ic.Equals(d.Name, "Applications")
            : d.Parent.Parent == null && (Ic.Equals(d.Name, "Program Files") || Ic.Equals(d.Name, "Program Files (x86)")));
        bool gamesRoot = (z & Zone.Games) != 0 && (Ic.Equals(d.Name, "common") || Ic.Equals(d.Name, "Epic Games") || Ic.Equals(d.Name, "XboxGames"));

        foreach (var c in d.Children)
        {
            if (c.Kind == NodeKind.Directory)
            {
                var cz = Child(z, c.Name, isDriveRoot);
                if ((cz & Zone.OldWindows) != 0)
                {
                    if (c.Size > 0) g.OldWindows.Items.Add((c, c.FullPath));
                    continue;
                }
                if ((cz & (Zone.AppData | Zone.System | Zone.Programs)) == 0 && c.Size >= 10 * MB && Regenerable(c) is { } why)
                {
                    g.Build.Items.Add((c, $"{why} {Since(c)} · {d.FullPath}"));
                    continue;
                }
                if (gamesRoot && c.Size >= 500 * MB)
                    g.Games.Items.Add((c, $"Actualizado {Fmt.Ago(c.Day)} · {c.FullPath}"));
                if (programsRoot && c.Size >= GB)
                    g.Programs.Items.Add((c, c.FullPath));

                bool cClaimed = claimed;
                if (!claimed && (cz & (Zone.System | Zone.Programs | Zone.Games | Zone.AppData)) == 0
                    && c.Size >= GB && c.Day > 0 && Age(c) > 365)
                {
                    g.Forgotten.Items.Add((c, $"{Since(c)} · {c.FullPath}"));
                    cClaimed = true;
                }
                Walk(c, cz, false, cClaimed, g);
            }
            else if (c.Kind == NodeKind.File)
            {
                FileRules(c, d, z, isDriveRoot, claimed, g);
            }
        }
    }

    private static void FileRules(Node f, Node dir, Zone z, bool isDriveRoot, bool claimed, Groups g)
    {
        if (isDriveRoot && (Ic.Equals(f.Name, "pagefile.sys") || Ic.Equals(f.Name, "hiberfil.sys") || Ic.Equals(f.Name, "swapfile.sys")))
        {
            g.System.Items.Add((f, Ic.Equals(f.Name, "hiberfil.sys") ? "Hibernación: se puede desactivar en Limpieza" : "Memoria virtual de Windows"));
            return;
        }
        if (Native.IsMac && Ic.Equals(dir.Name, "vm") && (f.Name.StartsWith("swapfile", StringComparison.OrdinalIgnoreCase) || Ic.Equals(f.Name, "sleepimage")))
        {
            g.System.Items.Add((f, Ic.Equals(f.Name, "sleepimage") ? "Imagen de reposo de macOS" : "Memoria virtual de macOS"));
            return;
        }
        if (f.Size < MB) return;
        string ext = Path.GetExtension(f.Name);
        int age = Age(f);

        if (f.Size >= GB && IsVirtualDisk(ext, z))
        {
            g.VDisks.Items.Add((f, dir.FullPath));
            return;
        }
        if ((z & (Zone.System | Zone.Programs | Zone.Games)) != 0) return;

        if ((z & Zone.Downloads) != 0 && Installers.Contains(ext) && age > 7)
        {
            g.Installers.Items.Add((f, $"Descargado {Fmt.Ago(f.Day)} · {dir.FullPath}"));
            return;
        }
        if (ExtractedSibling(f) is { } ex)
        {
            g.Extracted.Items.Add((f, $"Ya descomprimido en «{ex.Name}» · {dir.FullPath}"));
            return;
        }
        if ((z & Zone.AppData) != 0) return;

        if (f.Size >= 50 * MB)
        {
            var key = (f.Name.ToLowerInvariant(), f.Size);
            if (!g.Dups.TryGetValue(key, out var l)) g.Dups[key] = l = new List<Node>(1);
            l.Add(f);
        }
        if (claimed) return;

        bool archive = Archives.Contains(ext) || DiskImages.Contains(ext);
        if (archive && f.Size >= 100 * MB && age > 60)
            g.OldArchives.Items.Add((f, $"{Since(f)} · {dir.FullPath}"));
        else if ((z & Zone.Downloads) != 0 && f.Size >= 50 * MB && age > 180)
            g.OldDownloads.Items.Add((f, $"{Since(f)} · {dir.FullPath}"));
        else if (f.Size >= 200 * MB && age > 180)
            g.Unused.Items.Add((f, $"{Since(f)} · {dir.FullPath}"));
    }

    // ───────────── Consejo para un elemento concreto ─────────────

    public static Advice Assess(Node n)
    {
        if (n.Kind == NodeKind.Synthetic) return new(Verdict.Keep, "Espacio reservado por Windows (memoria virtual, puntos de restauración…). No se puede borrar desde aquí.");
        if (!n.IsReal) return new(Verdict.Info, "Grupo de elementos pequeños.");

        string path = n.FullPath;
        if (Guard.Check(path, out var reason) == Guard.Level.Block) return new(Verdict.Keep, reason);
        if (ReviewStore.Contains(path)) return new(Verdict.Safe, "Lo marcaste como revisado en Consejos: entra en «Borrar lo que se puede borrar».");

        var z = ZoneOfPath(path, out _);
        string ext = n.Kind == NodeKind.File ? Path.GetExtension(n.Name) : "";
        string since = n.Day > 0 ? $" Último cambio: {Fmt.Ago(n.Day)}." : "";

        if ((z & Zone.OldWindows) != 0)
            return new(Verdict.Safe, "Windows anterior: se puede borrar, pero con el Liberador de espacio → «Limpiar archivos del sistema».");
        if (n.IsDir && (z & (Zone.AppData | Zone.System | Zone.Programs)) == 0 && Regenerable(n) is { } why)
            return new(Verdict.Safe, why + " Puedes borrarla sin miedo." + since);
        if ((z & Zone.Games) != 0)
            return new(Verdict.Keep, "Es parte de un juego instalado. Para liberar el espacio, desinstálalo desde Steam, Epic o Xbox.");
        if (n.Kind == NodeKind.File && n.Size >= 500 * MB && IsVirtualDisk(ext, z))
            return new(Verdict.Keep, "Es el disco de un emulador o máquina virtual. Bórralo desde su programa o desinstalándolo.");
        if ((z & Zone.Programs) != 0)
            return Native.IsMac
                ? new(Verdict.Review, "Es una app instalada. Si ya no la usas, muévela a la papelera; si trae desinstalador propio, mejor usarlo.")
                : new(Verdict.Keep, "Es parte de un programa instalado. Desinstálalo desde Configuración → Aplicaciones.");
        if (n.Kind == NodeKind.File && (z & Zone.Downloads) != 0 && Installers.Contains(ext))
            return new(Verdict.Safe, "Instalador descargado. Si el programa ya está instalado, sobra." + since);
        if (n.Kind == NodeKind.File && ExtractedSibling(n) is { } ex)
            return new(Verdict.Safe, $"Ya está descomprimido en la carpeta «{ex.Name}». Puedes borrar el comprimido." + since);
        if ((z & Zone.AppData) != 0)
        {
            if (n.Name.Contains("cache", StringComparison.OrdinalIgnoreCase) || Ic.Equals(n.Name, "Temp") || Ic.Equals(n.Name, "tmp"))
                return new(Verdict.Safe, "Es una caché o carpeta temporal de un programa: se vuelve a generar." + since);
            return new(Verdict.Review, "Datos internos de un programa (configuración, partidas guardadas, cachés…). Bórralo solo si sabes de qué programa es o si ya lo desinstalaste." + since);
        }
        if (n.Kind == NodeKind.File && (Archives.Contains(ext) || DiskImages.Contains(ext)))
            return new(Verdict.Review, "Archivo comprimido o imagen de disco. Si ya extrajiste o instalaste lo que contiene, puedes borrarlo." + since);
        if ((z & Zone.Downloads) != 0)
            return new(Verdict.Review, "Está en Descargas: si ya lo usaste, normalmente sobra." + since);
        if (n.Size >= 100 * MB && n.Day > 0 && Age(n) > 365)
            return new(Verdict.Review, $"No ha cambiado desde {Fmt.Ago(n.Day)}. Si no lo necesitas, es buen candidato para borrar o pasar a un disco externo.");
        if (n.Kind == NodeKind.File && n.Category is 0 or 1 or 2 or 3)
            return new(Verdict.Review, "Son tus datos personales (fotos, vídeos, documentos…). Bórralos solo si tienes copia o ya no los quieres." + since);
        return new(Verdict.Info, "Sin recomendación especial." + since);
    }

    // ───────────── Presentación ─────────────

    public static string Label(Verdict v) => v switch
    {
        Verdict.Safe => "SE PUEDE BORRAR",
        Verdict.Review => "REVISA ANTES",
        Verdict.Keep => "NO LO BORRES A MANO",
        _ => "INFORMACIÓN",
    };

    public static MaterialIconKind Icon(Verdict v) => v switch
    {
        Verdict.Safe => MaterialIconKind.CheckCircle,
        Verdict.Review => MaterialIconKind.Alert,
        Verdict.Keep => MaterialIconKind.Cancel,
        _ => MaterialIconKind.Information,
    };

    public static Color ColorOf(Verdict v) => v switch
    {
        Verdict.Safe => Color.FromRgb(0x6C, 0xCB, 0x5F),
        Verdict.Review => Color.FromRgb(0xF0, 0xA8, 0x3C),
        Verdict.Keep => Color.FromRgb(0xE8, 0x5D, 0x55),
        _ => Color.FromRgb(0x7F, 0xB4, 0xFF),
    };
}
