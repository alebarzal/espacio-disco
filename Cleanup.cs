using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Material.Icons;

namespace EspacioDisco;

/// <summary>Todo lo que depende del sistema operativo: papelera, abrir carpetas, permisos.</summary>
public static class Native
{
    public static bool IsMac => OperatingSystem.IsMacOS();
    public static bool IsWindows => OperatingSystem.IsWindows();

    public static string FileManagerName => IsMac ? "Finder" : "Explorador";
    public static string TrashName => IsMac ? "papelera" : "papelera de reciclaje";

    // ───────────── Windows ─────────────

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

    private static void WinDelete(IntPtr hwnd, IEnumerable<string> paths, bool toRecycleBin)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = hwnd,
            wFunc = FO_DELETE,
            pFrom = string.Join("\0", paths) + "\0",
            fFlags = (ushort)(FOF_NOCONFIRMATION | (toRecycleBin ? FOF_ALLOWUNDO | FOF_WANTNUKEWARNING : 0)),
        };
        SHFileOperation(ref op);
    }

    // ───────────── macOS (Foundation vía runtime de Objective‑C) ─────────────

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr recv, IntPtr sel);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr recv, IntPtr sel, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern byte SendBool(IntPtr recv, IntPtr sel, IntPtr a, IntPtr b, IntPtr c);

    private static bool _foundationLoaded;

    /// <summary>Mueve a la papelera con NSFileManager (igual que el Finder: se puede «Devolver»).</summary>
    private static bool MacTrash(string path)
    {
        if (!_foundationLoaded)
        {
            NativeLibrary.TryLoad("/System/Library/Frameworks/Foundation.framework/Foundation", out _);
            _foundationLoaded = true;
        }
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(path);
        try
        {
            var str = Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), utf8);
            var url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), str);
            var fm = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            return SendBool(fm, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, IntPtr.Zero) != 0;
        }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private static string MacTrashDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");

    private static void Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process.Start(psi)?.WaitForExit(60000);
        }
        catch { }
    }

    // ───────────── Comunes ─────────────

    /// <summary>Borra varias rutas: a la papelera o definitivamente.</summary>
    public static void Delete(IntPtr hwnd, IReadOnlyList<string> paths, bool toTrash)
    {
        if (paths.Count == 0) return;
        if (IsWindows) { WinDelete(hwnd, paths, toTrash); return; }
        foreach (var p in paths)
        {
            try
            {
                if (toTrash && IsMac) { MacTrash(p); continue; }
                if (Directory.Exists(p)) Directory.Delete(p, true);
                else if (File.Exists(p)) File.Delete(p);
            }
            catch { }
        }
    }

    /// <summary>Tamaño de la papelera; -1 si no se puede leer (en Mac hace falta «Acceso total al disco»).</summary>
    public static long TrashSize()
    {
        if (IsWindows)
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            return SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
        }
        try
        {
            long total = 0;
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var f in new DirectoryInfo(MacTrashDir).EnumerateFiles("*", opts)) total += f.Length;
            return total;
        }
        catch { return -1; }
    }

    public static void EmptyTrash(IntPtr hwnd)
    {
        if (IsWindows) { SHEmptyRecycleBin(hwnd, null, 0x1 | 0x4); return; }
        if (IsMac) Run("osascript", "-e", "tell application \"Finder\" to empty trash");
    }

    public static bool IsAdmin
    {
        get
        {
            if (!IsWindows) return Environment.IsPrivilegedProcess;
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>En Mac, sin «Acceso total al disco» no se pueden leer carpetas como ~/Library/Mail o la papelera.</summary>
    public static bool MacHasFullDiskAccess
    {
        get
        {
            if (!IsMac) return true;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var probe in new[] { "Library/Safari", "Library/Mail", ".Trash" })
            {
                var d = Path.Combine(home, probe);
                if (!Directory.Exists(d)) continue;
                try { using var e = Directory.EnumerateFileSystemEntries(d).GetEnumerator(); e.MoveNext(); return true; }
                catch (UnauthorizedAccessException) { return false; }
                catch { }
            }
            return true;
        }
    }

    public static void ShowInFileManager(string path)
    {
        try
        {
            if (IsMac) { Run("open", "-R", path); return; }
            if (Directory.Exists(path) && Path.GetPathRoot(path) == path)
                Process.Start("explorer.exe", $"\"{path}\"");
            else
                Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch { }
    }

    public static void Open(string target)
    {
        try
        {
            if (IsMac) { Process.Start(new ProcessStartInfo("open") { ArgumentList = { target }, UseShellExecute = false }); return; }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { }
    }

    public static void OpenFullDiskAccessSettings() =>
        Open("x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles");

    /// <summary>Reinicia la app como administrador (solo Windows).</summary>
    public static bool RestartAsAdmin()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception) { return false; }
    }
}

/// <summary>Evita borrar cosas que rompen el sistema o los programas.</summary>
public static class Guard
{
    public enum Level { Ok, Warn, Block }

    private static string Norm(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    public static Level Check(string path, out string reason)
    {
        reason = "";
        var full = Norm(path);
        string name = Path.GetFileName(full);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        char sep = Path.DirectorySeparatorChar;

        bool Eq(string a) => string.Equals(full, Norm(a), StringComparison.OrdinalIgnoreCase);
        bool Under(string a) => full.StartsWith(Norm(a) + sep, StringComparison.OrdinalIgnoreCase);

        var root = Path.GetPathRoot(full);
        if (root != null && (Eq(root) || full.Length <= 3))
        { reason = "No se puede borrar una unidad entera."; return Level.Block; }
        if (Eq(home))
        { reason = "Es tu carpeta de usuario."; return Level.Block; }

        if (Native.IsMac)
        {
            foreach (var sys in new[] { "/System", "/usr", "/bin", "/sbin", "/private", "/Library", "/Applications", "/opt", "/etc", "/var", "/Volumes" })
                if (Eq(sys)) { reason = "Es una carpeta esencial de macOS."; return Level.Block; }
            foreach (var sys in new[] { "/System", "/usr", "/bin", "/sbin", "/private", "/etc", "/var" })
                if (Under(sys) && !Under("/usr/local") && !Under("/opt"))
                { reason = "Es parte de macOS. Borrarlo puede impedir que el Mac arranque."; return Level.Block; }
            if (Eq(Path.Combine(home, "Library")))
            { reason = "Es la carpeta de datos de todas tus apps."; return Level.Block; }
            if (Under("/Applications") || Under(Path.Combine(home, "Applications")))
            { reason = "Es una app. En Mac se desinstala moviéndola a la papelera, pero algunas (Adobe, Office, antivirus…) tienen su propio desinstalador que limpia mejor."; return Level.Warn; }
            if (Under("/Library") || Under(Path.Combine(home, "Library")))
            { reason = "Son datos internos de apps (configuración, cachés, partidas guardadas…). Asegúrate de saber qué es antes de borrarlo."; return Level.Warn; }
            return Level.Ok;
        }

        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string users = Path.GetDirectoryName(home) ?? @"C:\Users";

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

        if (Eq(pf) || Eq(pf86) || Eq(pd) || Eq(users) || Eq(Path.Combine(home, "AppData")))
        { reason = "Es una carpeta esencial del sistema."; return Level.Block; }

        if (Under(pf) || Under(pf86))
        { reason = "Está dentro de Archivos de programa. Lo correcto es desinstalar el programa desde Configuración > Aplicaciones; si lo borras a mano puede quedar roto."; return Level.Warn; }

        if (Under(pd) || Under(Path.Combine(home, "AppData")))
        { reason = "Son datos internos de programas (configuración, cachés, partidas guardadas…). Asegúrate de saber qué es antes de borrarlo."; return Level.Warn; }

        return Level.Ok;
    }
}

public enum CleanKind { Folders, Pattern, RecycleBin, Review }

public sealed class CleanItem : INotifyPropertyChanged
{
    public required string Title { get; init; }
    public required string Description { get; init; }
    public MaterialIconKind Icon { get; init; } = MaterialIconKind.Broom;
    public CleanKind Kind { get; init; }
    public bool NeedsAdmin { get; init; }
    public Func<IEnumerable<string>> Paths { get; init; } = () => Array.Empty<string>();
    public string[] Patterns { get; init; } = Array.Empty<string>();

    private long _size = -2;
    private bool _busy;
    private string _status = "";

    public long Size { get => _size; set { _size = value; Changed(nameof(SizeText)); Changed(nameof(CanRun)); } }
    public bool Busy { get => _busy; set { _busy = value; Changed(nameof(CanRun)); Changed(nameof(SizeText)); } }
    public string Status { get => _status; set { _status = value; Changed(nameof(Status)); Changed(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;

    public string SizeText => _busy ? "trabajando…" : _size == -1 || (AdminBlocked && _size <= 0) ? "sin acceso"
        : _size < 0 ? "calculando…" : _size == 0 ? "vacío" : Fmt.Size(_size);
    public string ButtonText => Kind == CleanKind.Review ? "Revisar" : "Limpiar";
    public bool AdminBlocked => NeedsAdmin && !Native.IsAdmin;
    public string AdminNote => AdminBlocked ? "Requiere ejecutar como administrador" : "";
    public bool HasAdminNote => AdminBlocked;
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
        if (Kind == CleanKind.RecycleBin) return Native.TrashSize();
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
            long before = Math.Max(0, Native.TrashSize());
            Native.EmptyTrash(hwnd);
            return (before - Math.Max(0, Native.TrashSize()), 0);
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

    public static List<CleanItem> Defaults() => Native.IsMac ? MacDefaults() : WindowsDefaults();

    private static List<CleanItem> MacDefaults()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string lib = Path.Combine(home, "Library");
        return new List<CleanItem>
        {
            new() { Title = "Papelera", Description = "Lo que ya has borrado sigue ocupando sitio hasta que vacías la papelera. Si sale «sin acceso», da a la app «Acceso total al disco».",
                    Icon = MaterialIconKind.Delete, Kind = CleanKind.RecycleBin },
            new() { Title = "Cachés de apps", Description = "Datos temporales que las apps vuelven a crear (navegadores, Spotify, Homebrew…). Mejor con las apps cerradas.",
                    Icon = MaterialIconKind.Cached, Paths = () => new[] { Path.Combine(lib, "Caches") } },
            new() { Title = "Registros", Description = "Archivos de log de apps y del sistema.",
                    Icon = MaterialIconKind.TextBoxOutline, Paths = () => new[] { Path.Combine(lib, "Logs") } },
            new() { Title = "Xcode: DerivedData y simuladores", Description = "Compilaciones intermedias de Xcode y cachés de simuladores. Se regeneran al compilar.",
                    Icon = MaterialIconKind.Hammer, Paths = () => new[]
                    {
                        Path.Combine(lib, "Developer/Xcode/DerivedData"), Path.Combine(lib, "Developer/CoreSimulator/Caches"),
                        Path.Combine(lib, "Developer/Xcode/iOS DeviceSupport"),
                    } },
            new() { Title = "Cachés de desarrollo", Description = "Gradle, npm, NuGet, pip, Yarn. Se vuelven a descargar al compilar (la siguiente compilación tardará más).",
                    Icon = MaterialIconKind.CodeBraces, Paths = () => new[]
                    {
                        Path.Combine(home, ".gradle/caches"), Path.Combine(home, ".npm/_cacache"), Path.Combine(home, ".nuget/packages"),
                    } },
            new() { Title = "Copias de seguridad de iPhone/iPad", Description = "Copias locales que hace el Finder. No se borran solas: abre la carpeta y decide cuáles sobran.",
                    Icon = MaterialIconKind.Cellphone, Kind = CleanKind.Review, Paths = () => new[] { Path.Combine(lib, "Application Support/MobileSync/Backup") } },
            new() { Title = "Descargas", Description = "No se borra nada automáticamente: abre la carpeta en la gráfica para que elijas qué sobra.",
                    Icon = MaterialIconKind.Download, Kind = CleanKind.Review, Paths = () => new[] { Path.Combine(home, "Downloads") } },
        };
    }

    private static List<CleanItem> WindowsDefaults()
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
                    Icon = MaterialIconKind.Delete, Kind = CleanKind.RecycleBin },
            new() { Title = "Archivos temporales", Description = "Restos que dejan los programas al instalar o trabajar. Los que estén en uso se saltan.",
                    Icon = MaterialIconKind.History, Paths = () => new[] { Path.GetTempPath() } },
            new() { Title = "Temporales de Windows", Description = "Carpeta Temp del sistema.",
                    Icon = MaterialIconKind.History, NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, "Temp") } },
            new() { Title = "Caché de Windows Update", Description = "Actualizaciones ya descargadas e instaladas. Windows las vuelve a bajar si le hacen falta.",
                    Icon = MaterialIconKind.Update, NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, @"SoftwareDistribution\Download") } },
            new() { Title = "Optimización de distribución", Description = "Copias de actualizaciones que Windows comparte con otros equipos.",
                    Icon = MaterialIconKind.Update, NeedsAdmin = true, Paths = () => new[] { Path.Combine(win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache") } },
            new() { Title = "Informes de errores y volcados", Description = "Registros de fallos de programas y de Windows.",
                    Icon = MaterialIconKind.AlertCircleOutline, Paths = () => new[]
                    {
                        Path.Combine(local, "CrashDumps"), Path.Combine(local, @"Microsoft\Windows\WER"),
                        Path.Combine(pd, @"Microsoft\Windows\WER\ReportArchive"), Path.Combine(pd, @"Microsoft\Windows\WER\ReportQueue"),
                        Path.Combine(win, "Minidump"), Path.Combine(win, "LiveKernelReports"),
                    } },
            new() { Title = "Caché de miniaturas", Description = "Vistas previas de fotos y vídeos. Se regeneran solas.",
                    Icon = MaterialIconKind.ImageMultiple, Kind = CleanKind.Pattern, Patterns = new[] { "thumbcache_*.db", "iconcache_*.db" },
                    Paths = () => new[] { Path.Combine(local, @"Microsoft\Windows\Explorer") } },
            new() { Title = "Caché de navegadores", Description = "Chrome, Edge, Brave, Opera y Firefox. No borra contraseñas, historial ni sesiones. Mejor con el navegador cerrado.",
                    Icon = MaterialIconKind.Web, Paths = BrowserCaches },
            new() { Title = "Cachés de desarrollo", Description = "Gradle, npm, NuGet, pip, Yarn. Se vuelven a descargar al compilar (la siguiente compilación tardará más).",
                    Icon = MaterialIconKind.CodeBraces, Paths = () => new[]
                    {
                        Path.Combine(profile, @".gradle\caches"), Path.Combine(local, "npm-cache"), Path.Combine(roaming, "npm-cache"),
                        Path.Combine(profile, @".nuget\packages"), Path.Combine(local, @"pip\Cache"), Path.Combine(local, @"Yarn\Cache"),
                    } },
            new() { Title = "Descargas", Description = "No se borra nada automáticamente: abre la carpeta en la gráfica para que elijas qué sobra.",
                    Icon = MaterialIconKind.Download, Kind = CleanKind.Review, Paths = () => new[] { Path.Combine(profile, "Downloads") } },
        };
    }
}
