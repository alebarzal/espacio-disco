using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace EspacioDisco;

public static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint flags);

    private const uint FO_DELETE = 3;
    private const ushort FOF_ALLOWUNDO = 0x40, FOF_NOCONFIRMATION = 0x10, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>Borra con el propio Explorador (muestra su barra de progreso). Devuelve false si se canceló o falló.</summary>
    public static bool Delete(IntPtr hwnd, string path, bool toRecycleBin)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = hwnd,
            wFunc = FO_DELETE,
            pFrom = path + "\0",
            fFlags = (ushort)(FOF_NOCONFIRMATION | (toRecycleBin ? FOF_ALLOWUNDO | FOF_WANTNUKEWARNING : 0)),
        };
        int r = SHFileOperation(ref op);
        return r == 0 && !op.fAnyOperationsAborted;
    }

    /// <summary>Varias rutas en una sola operación (un único diálogo de progreso).</summary>
    public static bool DeleteMany(IntPtr hwnd, IEnumerable<string> paths, bool toRecycleBin)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = hwnd,
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", paths) + "\0",
            fFlags = (ushort)(FOF_NOCONFIRMATION | (toRecycleBin ? FOF_ALLOWUNDO | FOF_WANTNUKEWARNING : 0)),
        };
        int r = SHFileOperation(ref op);
        return r == 0 && !op.fAnyOperationsAborted;
    }

    public static (long size, long items) RecycleBinInfo()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? (info.i64Size, info.i64NumItems) : (0, 0);
    }

    public static void EmptyRecycleBin(IntPtr hwnd) => SHEmptyRecycleBin(hwnd, null, 0x1 | 0x4);

    public static bool IsAdmin
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static void ShowInExplorer(string path)
    {
        if (Directory.Exists(path) && Path.GetPathRoot(path) == path)
            Process.Start("explorer.exe", $"\"{path}\"");
        else
            Process.Start("explorer.exe", $"/select,\"{path}\"");
    }

    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }
}

/// <summary>Evita borrar cosas que rompen Windows o programas.</summary>
public static class Guard
{
    public enum Level { Ok, Warn, Block }

    public static Level Check(string path, out string reason)
    {
        reason = "";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string users = Path.GetDirectoryName(profile) ?? @"C:\Users";
        string name = Path.GetFileName(full);

        bool Eq(string a) => string.Equals(full, Path.TrimEndingDirectorySeparator(a), StringComparison.OrdinalIgnoreCase);
        bool Under(string a) => full.StartsWith(Path.TrimEndingDirectorySeparator(a) + "\\", StringComparison.OrdinalIgnoreCase);

        if (Path.GetPathRoot(full) is { } root && (Eq(root) || full.Length <= 3))
        { reason = "No se puede borrar una unidad entera."; return Level.Block; }

        if (Eq(win) || Under(win))
        { reason = "Está dentro de la carpeta de Windows. Borrarlo puede dejar el PC sin arrancar.\nUsa la pestaña «Limpieza» o el Liberador de espacio de Windows."; return Level.Block; }

        foreach (var sys in new[] { "pagefile.sys", "hiberfil.sys", "swapfile.sys" })
            if (string.Equals(name, sys, StringComparison.OrdinalIgnoreCase))
            {
                reason = sys.StartsWith("hiber", StringComparison.OrdinalIgnoreCase)
                    ? "Es el archivo de hibernación. Puedes eliminarlo desactivando la hibernación desde la pestaña «Limpieza»."
                    : "Es memoria virtual de Windows. Se gestiona desde Configuración > Sistema > Información > Configuración avanzada.";
                return Level.Block;
            }

        foreach (var special in new[] { "System Volume Information", "$Recycle.Bin", "Recovery", "Boot", "$WinREAgent", "Config.Msi" })
            if (string.Equals(name, special, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(full)?.Length <= 3)
            { reason = "Es una carpeta protegida del sistema."; return Level.Block; }

        if (Eq(pf) || Eq(pf86) || Eq(pd) || Eq(users) || Eq(profile) || Eq(Path.Combine(profile, "AppData")))
        { reason = "Es una carpeta esencial del sistema."; return Level.Block; }

        if (Under(pf) || Under(pf86))
        { reason = "Está dentro de Archivos de programa. Lo correcto es desinstalar el programa desde Configuración > Aplicaciones; si lo borras a mano puede quedar roto."; return Level.Warn; }

        if (Under(pd) || Under(Path.Combine(profile, "AppData")))
        { reason = "Son datos internos de programas (configuración, cachés, partidas guardadas…). Asegúrate de saber qué es antes de borrarlo."; return Level.Warn; }

        return Level.Ok;
    }
}

public enum CleanKind { Folders, Pattern, RecycleBin, Review }

public sealed class CleanItem : INotifyPropertyChanged
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string Icon { get; init; } = "\uE74D";
    public CleanKind Kind { get; init; }
    public bool NeedsAdmin { get; init; }
    public Func<IEnumerable<string>> Paths { get; init; } = () => Array.Empty<string>();
    public string[] Patterns { get; init; } = Array.Empty<string>();

    private long _size = -1;
    private bool _busy;
    private string _status = "";

    public long Size { get => _size; set { _size = value; Changed(nameof(SizeText)); Changed(nameof(CanRun)); } }
    public bool Busy { get => _busy; set { _busy = value; Changed(nameof(CanRun)); Changed(nameof(SizeText)); } }
    public string Status { get => _status; set { _status = value; Changed(nameof(Status)); } }

    public string SizeText => _busy ? "trabajando…" : AdminBlocked && _size <= 0 ? "sin acceso" : _size < 0 ? "calculando…" : _size == 0 ? "vacío" : Fmt.Size(_size);
    public string ButtonText => Kind == CleanKind.Review ? "Revisar" : "Limpiar";
    public bool AdminBlocked => NeedsAdmin && !Native.IsAdmin;
    public string AdminNote => AdminBlocked ? "Requiere ejecutar como administrador" : "";
    public bool CanRun => !_busy && !AdminBlocked && (_size > 0 || Kind == CleanKind.Review);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));

    private IEnumerable<string> Files()
    {
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var dir in Paths())
        {
            if (!Directory.Exists(dir)) continue;
            if (Kind == CleanKind.Pattern)
            {
                foreach (var pat in Patterns)
                    foreach (var f in SafeEnum(() => Directory.EnumerateFiles(dir, pat, new EnumerationOptions { IgnoreInaccessible = true })))
                        yield return f;
            }
            else
            {
                foreach (var f in SafeEnum(() => Directory.EnumerateFiles(dir, "*", opts))) yield return f;
            }
        }
    }

    private static IEnumerable<string> SafeEnum(Func<IEnumerable<string>> src)
    {
        IEnumerator<string> e;
        try { e = src().GetEnumerator(); } catch { yield break; }
        using (e)
        {
            while (true)
            {
                try { if (!e.MoveNext()) yield break; } catch { yield break; }
                yield return e.Current;
            }
        }
    }

    public long Measure()
    {
        if (Kind == CleanKind.RecycleBin) return Native.RecycleBinInfo().size;
        long total = 0;
        foreach (var f in Files())
        {
            try { total += new FileInfo(f).Length; } catch { }
        }
        return total;
    }

    /// <summary>Borra todo lo posible y devuelve (bytes liberados, archivos que no se pudieron borrar).</summary>
    public (long freed, int skipped) Clean(IntPtr hwnd)
    {
        if (Kind == CleanKind.RecycleBin)
        {
            long before = Native.RecycleBinInfo().size;
            Native.EmptyRecycleBin(hwnd);
            return (before - Native.RecycleBinInfo().size, 0);
        }
        long freed = 0; int skipped = 0;
        foreach (var f in Files().ToList())
        {
            try
            {
                var fi = new FileInfo(f);
                long len = fi.Length;
                if (fi.IsReadOnly) fi.IsReadOnly = false;
                fi.Delete();
                freed += len;
            }
            catch { skipped++; }
        }
        if (Kind == CleanKind.Folders)
        {
            foreach (var dir in Paths())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var sub in SafeEnum(() => Directory.EnumerateDirectories(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                             .OrderByDescending(s => s.Length).ToList())
                {
                    try { Directory.Delete(sub, false); } catch { }
                }
            }
        }
        return (freed, skipped);
    }

    public static List<CleanItem> Defaults()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        IEnumerable<string> BrowserCaches()
        {
            foreach (var ud in new[]
                     {
                         Path.Combine(local, @"Google\Chrome\User Data"), Path.Combine(local, @"Microsoft\Edge\User Data"),
                         Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), Path.Combine(local, @"Vivaldi\User Data"),
                         Path.Combine(roaming, @"Opera Software\Opera Stable"),
                     })
            {
                if (!Directory.Exists(ud)) continue;
                var profiles = new List<string> { ud };
                try { profiles.AddRange(Directory.EnumerateDirectories(ud)); } catch { }
                foreach (var p in profiles)
                    foreach (var c in new[] { "Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
                    {
                        var d = Path.Combine(p, c);
                        if (Directory.Exists(d)) yield return d;
                    }
            }
            var ff = Path.Combine(local, @"Mozilla\Firefox\Profiles");
            if (Directory.Exists(ff))
                foreach (var p in Directory.EnumerateDirectories(ff))
                    yield return Path.Combine(p, "cache2");
        }

        return new List<CleanItem>
        {
            new() { Title = "Papelera de reciclaje", Description = "Lo que ya has borrado sigue ocupando sitio hasta que vacías la papelera.",
                    Icon = "\uE74D", Kind = CleanKind.RecycleBin },
            new() { Title = "Archivos temporales", Description = "Restos que dejan los programas al instalar o trabajar. Los que estén en uso se saltan.",
                    Icon = "\uE81C", Paths = () => new[] { Path.GetTempPath() } },
            new() { Title = "Temporales de Windows", Description = "Carpeta Temp del sistema.",
                    Icon = "\uE81C", NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, "Temp") } },
            new() { Title = "Caché de Windows Update", Description = "Actualizaciones ya descargadas e instaladas. Windows las vuelve a bajar si le hacen falta.",
                    Icon = "\uE895", NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, @"SoftwareDistribution\Download") } },
            new() { Title = "Optimización de distribución", Description = "Copias de actualizaciones que Windows comparte con otros equipos.",
                    Icon = "\uE895", NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") } },
            new() { Title = "Informes de errores y volcados", Description = "Registros de fallos de programas y de Windows.",
                    Icon = "\uE7BA", Paths = () => new[]
                    {
                        Path.Combine(local, "CrashDumps"), Path.Combine(local, @"Microsoft\Windows\WER"),
                        Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"),
                        Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports"),
                    } },
            new() { Title = "Caché de miniaturas", Description = "Vistas previas de fotos y vídeos. Se regeneran solas.",
                    Icon = "\uEB9F", Kind = CleanKind.Pattern, Patterns = new[] { "thumbcache_*.db", "iconcache_*.db" },
                    Paths = () => new[] { Path.Combine(local, @"Microsoft\Windows\Explorer") } },
            new() { Title = "Caché de navegadores", Description = "Chrome, Edge, Brave, Opera y Firefox. No borra contraseñas, historial ni sesiones. Mejor con el navegador cerrado.",
                    Icon = "\uE774", Paths = BrowserCaches },
            new() { Title = "Cachés de desarrollo", Description = "Gradle, npm, NuGet, pip, Yarn. Se vuelven a descargar al compilar (la siguiente compilación tardará más).",
                    Icon = "\uE943", Paths = () => new[]
                    {
                        Path.Combine(profile, @".gradle\caches"), Path.Combine(local, "npm-cache"), Path.Combine(roaming, "npm-cache"),
                        Path.Combine(profile, @".nuget\packages"), Path.Combine(local, @"pip\Cache"), Path.Combine(local, @"Yarn\Cache"),
                    } },
            new() { Title = "Descargas", Description = "No se borra nada automáticamente: abre la carpeta en la gráfica para que elijas qué sobra.",
                    Icon = "\uE896", Kind = CleanKind.Review, Paths = () => new[] { Path.Combine(profile, "Downloads") } },
        };
    }
}
