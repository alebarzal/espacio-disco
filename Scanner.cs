using System.Globalization;
using System.IO.Enumeration;
using Avalonia.Media;
using Material.Icons;

namespace EspacioDisco;

public enum NodeKind : byte { Directory, File, Synthetic, Others }

/// <summary>Un elemento del árbol: carpeta, archivo o un bloque sintético.</summary>
public sealed class Node
{
    public string Name = "";
    public Node? Parent;
    public List<Node>? Children;
    public long Size;
    public long Files;
    public NodeKind Kind;
    public byte Category;
    public bool Denied;
    /// <summary>Día (ticks/TicksPerDay, UTC) del último cambio: el más reciente entre modificación y creación. En carpetas, el de su contenido más reciente.</summary>
    public int Day;
    /// <summary>Solo en la raíz: ruta absoluta analizada.</summary>
    public string? RootPath;

    public bool IsDir => Kind == NodeKind.Directory;
    public bool IsReal => Kind is NodeKind.Directory or NodeKind.File;

    public string FullPath
    {
        get
        {
            if (Parent == null) return RootPath ?? Name;
            if (!IsReal) return Parent.FullPath;
            return Path.Combine(Parent.FullPath, Name);
        }
    }

    public Node Root
    {
        get { var n = this; while (n.Parent != null) n = n.Parent; return n; }
    }

    public bool IsAncestorOf(Node other)
    {
        for (var n = other; n != null; n = n.Parent) if (n == this) return true;
        return false;
    }

    /// <summary>Quita el nodo del árbol y descuenta su tamaño de todos sus antecesores.</summary>
    public void Detach()
    {
        if (Parent == null) return;
        Parent.Children?.Remove(this);
        for (var a = Parent; a != null; a = a.Parent) { a.Size -= Size; a.Files -= Files; }
        Parent = null;
    }

    /// <summary>Sustituye el contenido de esta carpeta por el de un nuevo análisis.</summary>
    public void ReplaceContent(Node fresh)
    {
        long dSize = fresh.Size - Size, dFiles = fresh.Files - Files;
        Children = fresh.Children;
        if (Children != null) foreach (var c in Children) c.Parent = this;
        Size = fresh.Size; Files = fresh.Files; Denied = fresh.Denied; Day = Math.Max(Day, fresh.Day);
        for (var a = Parent; a != null; a = a.Parent) { a.Size += dSize; a.Files += dFiles; }
        for (var a = Parent; a != null; a = a.Parent) a.Children?.Sort(BySizeDesc);
    }

    public static readonly Comparison<Node> BySizeDesc = (a, b) => b.Size.CompareTo(a.Size);

    /// <summary>Busca un nodo por ruta absoluta dentro de este árbol.</summary>
    public Node? Find(string path)
    {
        var rootPath = Path.TrimEndingDirectorySeparator(RootPath ?? Name);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(rootPath, path, StringComparison.OrdinalIgnoreCase)) return this;
        if (!path.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && !(rootPath.EndsWith(Path.DirectorySeparatorChar) && path.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)))
            return null;
        var rel = path[rootPath.Length..].Trim(Path.DirectorySeparatorChar);
        var cur = this;
        foreach (var part in rel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = cur.Children?.FirstOrDefault(c => c.IsReal && string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (next == null) return null;
            cur = next;
        }
        return cur;
    }

    public IEnumerable<Node> AllFiles()
    {
        var stack = new Stack<Node>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            if (n.Kind == NodeKind.File) { yield return n; continue; }
            if (n.Children != null) foreach (var c in n.Children) stack.Push(c);
        }
    }

    public List<Node> TopFiles(int count, Func<Node, bool>? filter = null)
    {
        var pq = new PriorityQueue<Node, long>();
        foreach (var f in AllFiles())
        {
            if (filter != null && !filter(f)) continue;
            if (pq.Count < count) pq.Enqueue(f, f.Size);
            else if (f.Size > pq.Peek().Size) pq.EnqueueDequeue(f, f.Size);
        }
        var list = new List<Node>(pq.Count);
        while (pq.Count > 0) list.Add(pq.Dequeue());
        list.Reverse();
        return list;
    }
}

public sealed class Scanner
{
    public long FilesScanned, DirsScanned, BytesScanned, DeniedDirs;
    public volatile string Current = "";
    private readonly CancellationToken _ct;

    private static readonly EnumerationOptions Opts = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;

    private readonly record struct Entry(string Name, bool IsDir, long Length, FileAttributes Attr, int Day);

    public Scanner(CancellationToken ct) => _ct = ct;

    public Node Scan(string path, string? displayName = null)
    {
        path = Path.GetFullPath(path);
        var root = new Node
        {
            Name = displayName ?? (Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path),
            RootPath = path,
            Kind = NodeKind.Directory,
        };
        ScanDir(root, path, 0);
        return root;
    }

    private void ScanDir(Node node, string path, int depth)
    {
        if (_ct.IsCancellationRequested) return;
        Current = path;
        Interlocked.Increment(ref DirsScanned);

        var children = new List<Node>();
        List<(Node node, string path)>? subdirs = null;
        try
        {
            var en = new FileSystemEnumerable<Entry>(path,
                (ref FileSystemEntry e) => new Entry(e.FileName.ToString(), e.IsDirectory, e.Length, e.Attributes, DayOf(e.LastWriteTimeUtc, e.CreationTimeUtc)), Opts);
            foreach (var e in en)
            {
                var full = Path.Join(path, e.Name);
                if (e.IsDir)
                {
                    if (SkipDirs.Contains(full)) continue;
                    // Uniones y enlaces simbólicos: no se siguen para no contar dos veces lo mismo.
                    if ((e.Attr & FileAttributes.ReparsePoint) != 0 && IsLink(full)) continue;
                    var d = new Node { Name = e.Name, Parent = node, Kind = NodeKind.Directory, Day = e.Day };
                    children.Add(d);
                    (subdirs ??= new()).Add((d, full));
                }
                else
                {
                    long len = e.Length;
                    // Archivos solo en la nube (OneDrive): no ocupan espacio local.
                    if ((e.Attr & (FileAttributes.Offline | RecallOnDataAccess)) != 0) len = 0;
                    children.Add(new Node
                    {
                        Name = e.Name, Parent = node, Kind = NodeKind.File, Size = len, Files = 1, Day = e.Day,
                        Category = Categories.Of(e.Name),
                    });
                    node.Size += len;
                    node.Files++;
                    if (e.Day > node.Day) node.Day = e.Day;
                    Interlocked.Add(ref BytesScanned, len);
                    Interlocked.Increment(ref FilesScanned);
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            node.Denied = true;
            Interlocked.Increment(ref DeniedDirs);
        }

        if (subdirs != null)
        {
            if (depth < 4 && subdirs.Count > 1)
            {
                try
                {
                    Parallel.ForEach(subdirs, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = _ct },
                        s => ScanDir(s.node, s.path, depth + 1));
                }
                catch (OperationCanceledException) { }
            }
            else
            {
                foreach (var s in subdirs) ScanDir(s.node, s.path, depth + 1);
            }
            foreach (var (d, _) in subdirs) { node.Size += d.Size; node.Files += d.Files; if (d.Day > node.Day) node.Day = d.Day; }
        }

        children.Sort(Node.BySizeDesc);
        children.TrimExcess();
        node.Children = children;
    }

    private static int DayOf(DateTimeOffset write, DateTimeOffset created)
    {
        long t = Math.Max(write.UtcTicks, created.UtcTicks);
        return (int)(t / TimeSpan.TicksPerDay);
    }

    /// <summary>En macOS «/» contiene otros volúmenes montados: el volumen de datos (firmlinks) se vería dos veces.</summary>
    private static readonly HashSet<string> SkipDirs = OperatingSystem.IsMacOS()
        ? new(StringComparer.Ordinal) { "/System/Volumes", "/Volumes", "/dev", "/net", "/home", "/cores" }
        : new();

    private static bool IsLink(string dir)
    {
        try { return new DirectoryInfo(dir).LinkTarget != null; }
        catch { return true; }
    }
}

public static class Categories
{
    public const int Count = 8;
    public const byte Other = 7;

    public static readonly string[] Names =
    {
        "Vídeo", "Imágenes", "Audio", "Documentos", "Comprimidos e ISO", "Programas y sistema", "Código y desarrollo", "Otros",
    };

    public static readonly MaterialIconKind[] Icons =
    {
        MaterialIconKind.FileVideo, MaterialIconKind.FileImage, MaterialIconKind.FileMusic, MaterialIconKind.FileDocument,
        MaterialIconKind.ZipBox, MaterialIconKind.Application, MaterialIconKind.CodeBraces, MaterialIconKind.File,
    };

    public static readonly Color[] Colors =
    {
        Color.FromRgb(0xE8, 0x5D, 0x55), Color.FromRgb(0xF0, 0xA8, 0x3C), Color.FromRgb(0xD4, 0x6F, 0xD0), Color.FromRgb(0x4F, 0x9D, 0xF7),
        Color.FromRgb(0xA0, 0x7E, 0xF2), Color.FromRgb(0x3C, 0xB8, 0xA8), Color.FromRgb(0x8C, 0xC4, 0x4E), Color.FromRgb(0x7D, 0x83, 0x8F),
    };

    private static readonly Dictionary<string, byte> Map = Build();
    private static readonly Dictionary<string, byte>.AlternateLookup<ReadOnlySpan<char>> Lookup = Map.GetAlternateLookup<ReadOnlySpan<char>>();

    private static Dictionary<string, byte> Build()
    {
        var d = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        void Add(byte c, string exts) { foreach (var e in exts.Split(' ')) d[e] = c; }
        Add(0, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg ts m2ts 3gp vob mts");
        Add(1, "jpg jpeg png gif bmp tif tiff webp heic heif raw cr2 cr3 nef arw dng psd svg ico avif xcf");
        Add(2, "mp3 wav flac aac ogg m4a wma opus aiff mid midi");
        Add(3, "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf csv epub md one pst ost msg");
        Add(4, "zip rar 7z tar gz tgz bz2 xz zst iso img vhd vhdx vmdk cab wim esd dmg sparsebundle");
        Add(5, "exe dll sys msi msp msix appx appxbundle pkg dylib drv ocx mui cat manifest pak vpk bin dat db sqlite edb etl evtx log blf regtrans-ms");
        Add(6, "cs js ts tsx jsx py java kt kts c cpp h hpp go rs rb php html css scss json xml yml yaml gradle jar aar apk aab class o obj pdb lib a so dex map lock nupkg whl pyc");
        return d;
    }

    public static byte Of(string name)
    {
        int i = name.LastIndexOf('.');
        if (i < 0 || i == name.Length - 1) return Other;
        return Lookup.TryGetValue(name.AsSpan(i + 1), out var c) ? c : Other;
    }
}

public static class Fmt
{
    public static readonly CultureInfo Es = new("es-ES");
    private static readonly string[] Units = { "KB", "MB", "GB", "TB", "PB" };

    public static string Size(long b)
    {
        if (b < 1024) return b.ToString(Es) + " B";
        double v = b; int u = -1;
        while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; }
        return v.ToString(v < 10 ? "0.00" : v < 100 ? "0.0" : "0", Es) + " " + Units[u];
    }

    public static string Count(long n) => n.ToString("N0", Es);

    public static int Today => (int)(DateTime.UtcNow.Ticks / TimeSpan.TicksPerDay);

    /// <summary>"hoy", "hace 3 días", "hace 5 meses", "hace 2 años".</summary>
    public static string Ago(int day)
    {
        if (day <= 0) return "fecha desconocida";
        int d = Today - day;
        if (d <= 0) return "hoy";
        if (d == 1) return "ayer";
        if (d < 31) return $"hace {d} días";
        if (d < 365) { int m = Math.Max(1, d / 30); return m == 1 ? "hace 1 mes" : $"hace {m} meses"; }
        int y = d / 365;
        return y == 1 ? "hace 1 año" : $"hace {y} años";
    }

    public static string Pct(double p) => p <= 0 ? "0 %" : p < 0.1 ? "<0,1 %" : p.ToString(p < 10 ? "0.0" : "0", Es) + " %";
}
