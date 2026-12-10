using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Material.Icons;
using Material.Icons.Avalonia;

namespace EspacioDisco;

public partial class MainWindow : Window
{
    private Node? _root, _focus, _selected;
    private CancellationTokenSource? _cts;
    private Scanner? _scanner;
    private long _expectedBytes;
    private readonly Stopwatch _scanWatch = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly List<CleanItem> _clean = CleanItem.Defaults();
    private bool _cleanMeasured;
    private byte? _typeCategory;
    private bool _suppressSelection;
    private string _summaryBase = "";
    private List<DriveVM> _drives = new();

    public MainWindow() : this(Array.Empty<string>()) { }

    public MainWindow(string[] args)
    {
        InitializeComponent();
        CleanList.ItemsSource = _clean;
        LoadDrives();
        SetupPlatform();

        Chart.ItemClicked += OnChartClick;
        Tree.ItemClicked += OnChartClick;
        Chart.ItemMenu += n => { Select(n); ShowMenu(n, Chart); };
        Tree.ItemMenu += n => { Select(n); ShowMenu(n, Tree); };
        Chart.BackgroundClicked += GoUp;
        TypeChart.ItemClicked += n => ShowType(n.Category);

        _timer.Tick += (_, _) => UpdateProgress();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Closing += (_, _) => _cts?.Cancel();
        Select(null);

        // Autoprueba: EspacioDisco --snapshot <ruta> <salida.png> [bloques|tipos|limpieza|grandes|consejos|revisado]
        if (args.Length >= 3 && args[0] == "--snapshot")
            Opened += async (_, _) => await Snapshot(args[1], args[2], args.Length > 3 ? args[3] : "");
    }

    private IntPtr Hwnd => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    private void SetupPlatform()
    {
        SelExplorerText.Text = Native.FileManagerName;
        bool admin = Native.IsAdmin;
        AdminBadge.IsVisible = admin;

        if (Native.IsMac)
        {
            BtnAdminText.Text = "Dar acceso total al disco";
            BtnAdmin.IsVisible = !Native.MacHasFullDiskAccess;
            ToolsTitle.Text = "Herramientas de macOS";
            AddTool("Almacenamiento del Mac", () => Native.Open("x-apple.systempreferences:com.apple.settings.Storage"));
            AddTool("Acceso total al disco", Native.OpenFullDiskAccessSettings);
            AddTool("Abrir Aplicaciones", () => Native.Open("/Applications"));
        }
        else
        {
            BtnAdmin.IsVisible = !admin;
            ToolsTitle.Text = "Herramientas de Windows";
            AddTool("Liberador de espacio", () => Native.Open("cleanmgr.exe"),
                "Incluye «Limpiar archivos del sistema» (instalaciones antiguas de Windows, etc.)");
            AddTool("Sensor de almacenamiento", () => Native.Open("ms-settings:storagesense"));
            AddTool("Desinstalar aplicaciones", () => Native.Open("ms-settings:appsfeatures"));
        }
    }

    private Button AddTool(string text, Action act, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 5) };
        if (tip != null) ToolTip.SetTip(b, tip);
        b.Click += (_, _) => act();
        ToolButtons.Children.Add(b);
        return b;
    }

    private async Task Snapshot(string path, string output, string mode)
    {
        StartScan(path, null);
        while (_root == null) await Task.Delay(200);
        await Task.Delay(1500);
        if (mode == "bloques") ShowBlocks(true);
        if (mode == "tipos") { Tabs.SelectedItem = TypesTab; await Task.Delay(1000); ShowType(0); }
        if (mode == "limpieza") { Tabs.SelectedItem = CleanTab; await Task.Delay(6000); }
        if (mode == "grandes") Tabs.SelectedItem = BigTab;
        if (mode is "consejos" or "revisado")
        {
            Tabs.SelectedItem = AdviceTab;
            await Task.Delay(3000);
            if (mode == "revisado")
            {
                // Solo en memoria (no se guarda): marca 3 elementos naranjas y abre dos grupos
                var review = _adviceView.Where(g => g.Verdict == Verdict.Review).SelectMany(g => g.Items).Take(3).ToList();
                foreach (var it in review) ReviewStore.Set(it.node.FullPath, true);
                RenderAdvice(resetScroll: true);
                if (AdviceGroups.ItemsSource is List<GroupVM> vms && vms.Count > 0)
                {
                    vms[0].IsExpanded = true;
                    var firstReview = vms.FirstOrDefault(v => v.Group.Verdict == Verdict.Review);
                    if (firstReview != null) firstReview.IsExpanded = true;
                    RenderAdvice(resetScroll: true);
                }
                if (review.Count > 0) Select(review[0].node);
            }
            else if (_adviceView.SelectMany(g => g.Items).Select(i => i.node)
                         .Where(n => Advisor.Assess(n).Verdict == Verdict.Review).OrderByDescending(n => n.Size).FirstOrDefault() is { } n)
                Select(n);
        }
        await Task.Delay(1500);
        double scale = RenderScaling;
        var size = new PixelSize((int)(Bounds.Width * scale), (int)(Bounds.Height * scale));
        using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bmp.Render(this);
        #pragma warning disable CS0618
        bmp.Save(output);
#pragma warning restore CS0618
        Close();
    }

    // ───────────────────────── Unidades y análisis ─────────────────────────

    private void LoadDrives()
    {
        _drives = DriveVM.List();
        DrivesList.ItemsSource = _drives;
    }

    private void Drive_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is DriveVM d) StartScan(d.Path, d.Title);
    }

    private async void BtnFolder_Click(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Elige la carpeta que quieres analizar",
            AllowMultiple = false,
        });
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path != null) StartScan(path, null);
    }

    private async void StartScan(string path, string? title)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var scanner = _scanner = new Scanner(cts.Token);

        var drive = _drives.FirstOrDefault(d => string.Equals(Path.TrimEndingDirectorySeparator(d.Path), Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase)
                                                || d.Path == path);
        _expectedBytes = 0;
        if (drive != null)
        {
            try { _expectedBytes = drive.Drive.TotalSize - drive.Drive.TotalFreeSpace; } catch { }
        }

        ScanTitle.Text = "Analizando " + (title ?? path) + "…";
        ScanBar.IsIndeterminate = _expectedBytes <= 0;
        ScanBar.Value = 0;
        ScanOverlay.IsVisible = true;
        EmptyState.IsVisible = false;
        _scanWatch.Restart();
        _timer.Start();
        UpdateProgress();

        Node? root = null;
        try
        {
            root = await Task.Factory.StartNew(() => scanner.Scan(path, title), cts.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_cts == cts) { _timer.Stop(); ScanOverlay.IsVisible = false; }
        }

        if (_cts != cts) return;
        if (cts.IsCancellationRequested || root == null)
        {
            if (_root == null) EmptyState.IsVisible = true;
            return;
        }
        _scanWatch.Stop();

        // Lo que el sistema dice que está usado pero no hemos podido ver
        if (drive != null && _expectedBytes > 0)
        {
            long missing = _expectedBytes - root.Size;
            if (missing > Math.Max(256L << 20, _expectedBytes / 200))
            {
                root.Children ??= new();
                root.Children.Add(new Node { Name = "Sistema y sin acceso", Kind = NodeKind.Synthetic, Size = missing, Parent = root });
                root.Size += missing;
                root.Children.Sort(Node.BySizeDesc);
            }
        }

        _root = root;
        _selected = null;
        NavBar.IsEnabled = true;
        Navigate(root);
        Select(null);
        RefreshDerivedLists();

        string fix = Native.IsMac ? " (da «Acceso total al disco» a la app para verlas)" : Native.IsAdmin ? "" : " (ejecuta como administrador para verlas)";
        string denied = scanner.DeniedDirs > 0 ? $"  ·  {Fmt.Count(scanner.DeniedDirs)} carpetas sin permiso{fix}" : "";
        _summaryBase = $"{Fmt.Count(scanner.FilesScanned)} archivos y {Fmt.Count(scanner.DirsScanned)} carpetas analizados en {_scanWatch.Elapsed.TotalSeconds:0.0} s{denied}";
        UpdateSummary();
    }

    private void UpdateSummary() => Summary.Text = _focus == null ? "" : _summaryBase;

    private void UpdateProgress()
    {
        var s = _scanner;
        if (s == null) return;
        long bytes = Interlocked.Read(ref s.BytesScanned);
        if (_expectedBytes > 0) ScanBar.Value = Math.Min(1, (double)bytes / _expectedBytes);
        ScanStats.Text = $"{Fmt.Size(bytes)}  ·  {Fmt.Count(Interlocked.Read(ref s.FilesScanned))} archivos  ·  {Fmt.Count(Interlocked.Read(ref s.DirsScanned))} carpetas  ·  {_scanWatch.Elapsed:m\\:ss}";
        ScanPath.Text = s.Current;
    }

    private void CancelScan_Click(object? sender, RoutedEventArgs e) => _cts?.Cancel();

    // ───────────────────────── Navegación ─────────────────────────

    private void Navigate(Node n)
    {
        if (!n.IsDir) return;
        _focus = n;
        Chart.SetFocus(n);
        Tree.SetFocus(n);
        BtnUp.IsEnabled = n.Parent != null;

        var crumbs = new List<CrumbVM>();
        for (var a = n; a != null; a = a.Parent) crumbs.Insert(0, new CrumbVM(a.Name, a, a.Parent != null));
        Crumbs.ItemsSource = crumbs;

        var items = new List<ItemVM>();
        if (n.Children != null)
        {
            int i = 0;
            foreach (var c in n.Children)
            {
                if (i >= 3000) break;
                items.Add(ItemVM.From(c, n.Size, Palette.Top(c, i)));
                i++;
            }
        }
        _suppressSelection = true;
        ItemsList.ItemsSource = items;
        _suppressSelection = false;
        UpdateSummary();
    }

    private void GoUp()
    {
        if (_focus?.Parent == null) return;
        var from = _focus;
        Navigate(_focus.Parent);
        Select(from);
    }

    private void BtnUp_Click(object? sender, RoutedEventArgs e) => GoUp();

    private void Crumb_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is Node n) Navigate(n);
    }

    private void OnChartClick(Node n)
    {
        if (n.IsDir && n.Children?.Count > 0) { Navigate(n); Select(n); }
        else Select(n);
    }

    private void View_Click(object? sender, RoutedEventArgs e) => ShowBlocks(sender == TglBlocks);

    private void ShowBlocks(bool blocks)
    {
        TglRings.IsChecked = !blocks;
        TglBlocks.IsChecked = blocks;
        Chart.IsVisible = !blocks;
        Tree.IsVisible = blocks;
        (blocks ? (ChartBase)Tree : Chart).Refresh();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        bool cmd = e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (e.Key == Key.Back && !cmd && !(e.Source is ListBox or ListBoxItem && Native.IsMac)) { GoUp(); e.Handled = true; }
    }

    // ───────────────────────── Selección y listas ─────────────────────────

    private void Select(Node? n)
    {
        _selected = n;
        if (n == null)
        {
            SelName.Text = "Nada seleccionado";
            SelSize.Text = "";
            SelPath.Text = "Haz clic en un trozo de la gráfica o en un elemento de la lista.";
            SelActions.IsEnabled = false;
            AdviceBox.IsVisible = false;
            return;
        }
        SelName.Text = n.Name;
        SelSize.Text = Fmt.Size(n.Size);
        SelPath.Text = n.IsReal ? n.FullPath : n.Kind == NodeKind.Synthetic
            ? "Espacio que el sistema marca como usado pero no se puede leer: memoria virtual, instantáneas, carpetas protegidas…"
            : "";
        SelActions.IsEnabled = n.IsReal;

        var adv = Advisor.Assess(n);
        var col = Advisor.ColorOf(adv.Verdict);
        AdviceBox.IsVisible = true;
        AdviceBox.Background = Palette.Brush(Color.FromArgb(0x26, col.R, col.G, col.B));
        AdviceIcon.Kind = Advisor.Icon(adv.Verdict);
        AdviceIcon.Foreground = Palette.Brush(col);
        AdviceLabel.Foreground = Palette.Brush(col);
        AdviceLabel.Text = Advisor.Label(adv.Verdict);
        AdviceText.Text = adv.Text;

        _suppressSelection = true;
        foreach (var lb in new[] { ItemsList, BigList, TypeFiles })
        {
            var match = (lb.ItemsSource as IEnumerable<ItemVM>)?.FirstOrDefault(v => v.Node == n);
            lb.SelectedItem = match;
            if (match != null && lb.IsEffectivelyVisible) lb.ScrollIntoView(match);
        }
        _suppressSelection = false;
    }

    private void List_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection || sender is not ListBox lb || !ReferenceEquals(e.Source, lb)) return;
        if (lb.SelectedItem is ItemVM vm) Select(vm.Node);
    }

    private void List_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: ItemVM vm }) Activate(vm.Node);
    }

    /// <summary>Entra en una carpeta, o muestra dónde está un archivo.</summary>
    private void Activate(Node n)
    {
        if (n.IsDir && n.Children?.Count > 0)
        {
            Navigate(n);
            Select(n);
        }
        else if (n.Parent != null && n.IsReal)
        {
            Navigate(n.Parent);
            Tabs.SelectedIndex = 0;
            Select(n);
        }
    }

    private void List_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox lb) return;
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true);
        if (item?.DataContext is not ItemVM vm) return;
        lb.SelectedItem = vm;
        Select(vm.Node);
        ShowMenu(vm.Node, item);
        e.Handled = true;
    }

    private void List_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: ItemVM vm }) return;
        bool cmd = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Delete || (Native.IsMac && cmd && e.Key == Key.Back))
        {
            DeleteNode(vm.Node, e.KeyModifiers.HasFlag(KeyModifiers.Shift) || (cmd && e.KeyModifiers.HasFlag(KeyModifiers.Alt)));
            e.Handled = true;
        }
        else if (e.Key == Key.Enter) { Activate(vm.Node); e.Handled = true; }
    }

    private void ShowMenu(Node n, Control target)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        void Item(string text, MaterialIconKind icon, Action act)
        {
            var mi = new MenuItem { Header = text, Icon = new MaterialIcon { Kind = icon, Width = 16, Height = 16 } };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
        }

        if (n.IsDir && n.Children?.Count > 0) Item("Entrar en la carpeta", MaterialIconKind.Folder, () => { Navigate(n); Select(n); });
        if (n.Kind == NodeKind.File && n.Parent != null && n.Parent != _focus) Item("Ir a su carpeta", MaterialIconKind.Folder, () => Activate(n));
        if (n.IsReal)
        {
            Item($"Mostrar en el {Native.FileManagerName}", MaterialIconKind.FolderOpen, () => Native.ShowInFileManager(n.FullPath));
            if (n.Kind == NodeKind.File) Item("Abrir", MaterialIconKind.OpenInNew, () => Native.Open(n.FullPath));
            Item("Copiar ruta", MaterialIconKind.ContentCopy, () => _ = CopyText(n.FullPath));
            if (n.IsDir) Item("Volver a analizar esta carpeta", MaterialIconKind.Refresh, () => RescanNode(n));
            menu.Items.Add(new Separator());
            Item("Mover a la papelera", MaterialIconKind.Delete, () => DeleteNode(n, false));
            Item("Eliminar definitivamente", MaterialIconKind.DeleteForever, () => DeleteNode(n, true));
        }
        if (menu.Items.Count > 0) menu.Open(target);
    }

    private async Task CopyText(string text)
    {
        if (Clipboard is { } cb) await cb.SetTextAsync(text);
    }

    private async void RefreshDerivedLists()
    {
        if (_root == null) return;
        var root = _root;
        var (big, cat, advice) = await Task.Run(() =>
        {
            var big = root.TopFiles(300);
            var cat = new long[Categories.Count];
            foreach (var f in root.AllFiles()) cat[f.Category] += f.Size;
            return (big, cat, Advisor.Analyze(root));
        });
        if (_root != root) return;

        ShowAdvice(advice);
        long top = big.Count > 0 ? big[0].Size : 1;
        BigList.ItemsSource = big.Select(f => ItemVM.From(f, top, Categories.Colors[f.Category], f.Parent?.FullPath)).ToList();

        var typeRoot = new Node { Name = "Archivos", Kind = NodeKind.Directory, Children = new() };
        for (byte i = 0; i < Categories.Count; i++)
        {
            if (cat[i] <= 0) continue;
            typeRoot.Children.Add(new Node { Name = Categories.Names[i], Kind = NodeKind.File, Category = i, Size = cat[i], Parent = typeRoot });
            typeRoot.Size += cat[i];
        }
        typeRoot.Children.Sort(Node.BySizeDesc);
        TypeChart.SetFocus(typeRoot);
        TypeLegend.ItemsSource = typeRoot.Children.Select(c => ItemVM.From(c, typeRoot.Size, Categories.Colors[c.Category])).ToList();
        if (_typeCategory is byte tc) ShowType(tc);
    }

    private void TypeLegend_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is Node n) ShowType(n.Category);
    }

    private void ShowType(byte category)
    {
        if (_root == null) return;
        _typeCategory = category;
        var files = _root.TopFiles(200, f => f.Category == category);
        TypeTitle.Text = $"{Categories.Names[category]}: los archivos más grandes";
        long top = files.Count > 0 ? files[0].Size : 1;
        TypeFiles.ItemsSource = files.Select(f => ItemVM.From(f, top, Categories.Colors[category], f.Parent?.FullPath)).ToList();
    }

    private void Tabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Tabs)) return;
        if (Tabs.SelectedItem == CleanTab && !_cleanMeasured)
        {
            _cleanMeasured = true;
            MeasureClean();
        }
        if (Tabs.SelectedItem == AdviceTab) Dispatcher.UIThread.Post(() => AdviceScroll.ScrollToHome(), DispatcherPriority.Loaded);
    }

    // ───────────────────────── Consejos ─────────────────────────

    private List<SuggestionGroup> _advice = new();
    private List<SuggestionGroup> _adviceView = new();

    private void ShowAdvice(List<SuggestionGroup> groups)
    {
        _advice = groups;
        RenderAdvice(resetScroll: true);
    }

    /// <summary>Monta la vista: lo marcado como revisado sale de «Revisa antes» y pasa al grupo verde «Revisado por ti».</summary>
    private void RenderAdvice(bool resetScroll)
    {
        var offset = AdviceScroll.Offset;
        var reviewed = new SuggestionGroup
        {
            Title = "Revisado por ti", Verdict = Verdict.Safe, Action = GroupAction.Recycle,
            Description = "Lo que has marcado como revisado en «Revisa antes». Desmarca la casilla para devolverlo.",
        };
        var view = new List<(SuggestionGroup g, bool checks)>();
        var seen = new HashSet<Node>();
        foreach (var g in _advice)
        {
            if (g.Verdict != Verdict.Review) { view.Add((g, false)); continue; }
            var pending = new SuggestionGroup { Title = g.Title, Description = g.Description, Verdict = Verdict.Review, Action = GroupAction.MarkReviewed };
            foreach (var it in g.Items)
            {
                if (ReviewStore.Contains(it.node.FullPath)) { if (seen.Add(it.node)) reviewed.Items.Add(it); }
                else pending.Items.Add(it);
            }
            if (pending.Items.Count > 0) view.Add((pending, true));
        }
        if (reviewed.Items.Count > 0)
        {
            reviewed.Items.Sort((a, b) => b.node.Size.CompareTo(a.node.Size));
            view.Insert(0, (reviewed, true));
        }
        view = view.OrderBy(v => v.g.Verdict).ToList();   // estable: verde, naranja, rojo
        _adviceView = view.Select(v => v.g).ToList();

        var safeNodes = Deletable(SafeGroups());
        var reviewNodes = Deletable(_adviceView.Where(g => g.Verdict == Verdict.Review));
        long safe = safeNodes.Sum(n => n.Size), review = reviewNodes.Sum(n => n.Size);

        AdviceSummary.Text = _adviceView.Count == 0
            ? "No hay nada destacable que borrar aquí."
            : $"Puedes liberar unos {Fmt.Size(safe)} sin riesgo (en verde) y revisar otros {Fmt.Size(review)} (en naranja). " +
              "Marca la casilla de lo naranja que ya hayas revisado y pasará a verde. Lo rojo no se borra a mano: el consejo dice cómo quitarlo bien.";
        AdviceButtons.IsVisible = _adviceView.Count > 0;
        BtnDeleteSafeText.Text = $"Borrar lo que se puede borrar ({Fmt.Size(safe)})";
        BtnDeleteSafe.IsEnabled = safeNodes.Count > 0;
        BtnDeleteReviewText.Text = $"Borrar también lo de revisar ({Fmt.Size(review)})";
        BtnDeleteReview.IsEnabled = reviewNodes.Count > 0;

        AdviceGroups.ItemsSource = view.Select(v => GroupVM.From(v.g, v.checks)).ToList();
        if (resetScroll) AdviceScroll.ScrollToHome();
        else Dispatcher.UIThread.Post(() => AdviceScroll.Offset = offset, DispatcherPriority.Loaded);
    }

    private IEnumerable<SuggestionGroup> SafeGroups() =>
        _adviceView.Where(g => g.Verdict == Verdict.Safe && g.Action == GroupAction.Recycle);

    /// <summary>Elementos que se pueden mandar a la papelera, sin repetir los que ya van dentro de otro de la lista.</summary>
    private static List<Node> Deletable(IEnumerable<SuggestionGroup> groups)
    {
        var all = groups.SelectMany(g => g.Items.Select(i => i.node))
            .Where(n => n.IsReal && n.Parent != null)
            .Distinct().ToList();
        var set = new HashSet<Node>(all);
        return all.Where(n =>
        {
            for (var a = n.Parent; a != null; a = a.Parent) if (set.Contains(a)) return false;
            return Guard.Check(n.FullPath, out _) != Guard.Level.Block;
        }).ToList();
    }

    private void Review_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not ItemVM vm) return;
        ReviewStore.Set(vm.Node.FullPath, cb.IsChecked == true);
        ReviewStore.Save();
        var node = vm.Node;
        Dispatcher.UIThread.Post(() =>
        {
            RenderAdvice(resetScroll: false);
            Select(node);
        });
    }

    private async void GroupAction_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not GroupVM vm) return;
        var g = vm.Group;
        switch (g.Action)
        {
            case GroupAction.Cleanmgr: Native.Open("cleanmgr.exe"); return;
            case GroupAction.Apps: Native.Open(Native.IsMac ? "/Applications" : "ms-settings:appsfeatures"); return;
            case GroupAction.MarkReviewed:
                foreach (var it in g.Items) ReviewStore.Set(it.node.FullPath, true);
                ReviewStore.Save();
                RenderAdvice(resetScroll: false);
                Toast($"{g.Items.Count} elementos de «{g.Title}» pasados a «Revisado por ti».");
                return;
            case GroupAction.Recycle:
                await RecycleNodes(Deletable(new[] { g }), $"de «{g.Title}»", null);
                return;
        }
    }

    private async void DeleteSafe_Click(object? sender, RoutedEventArgs e) =>
        await RecycleNodes(Deletable(SafeGroups()), "que se pueden borrar", null);

    private async void DeleteReview_Click(object? sender, RoutedEventArgs e)
    {
        var nodes = Deletable(SafeGroups().Concat(_adviceView.Where(g => g.Verdict == Verdict.Review)));
        int unreviewed = Deletable(_adviceView.Where(g => g.Verdict == Verdict.Review)).Count;
        await RecycleNodes(nodes, "verdes y naranjas",
            $"⚠ Incluye {unreviewed} elementos de «Revisa antes» que no has marcado como revisados: pueden ser fotos, vídeos o documentos que quieras conservar.");
    }

    private async Task RecycleNodes(List<Node> nodes, string what, string? warning)
    {
        if (nodes.Count == 0) return;
        long total = nodes.Sum(n => n.Size);
        var preview = string.Join("\n", nodes.OrderByDescending(n => n.Size).Take(8).Select(n => $"  • {n.Name}  ({Fmt.Size(n.Size)})"));
        if (nodes.Count > 8) preview += $"\n  … y {nodes.Count - 8} más";
        string msg = $"Se moverán a la papelera {nodes.Count} elementos {what} ({Fmt.Size(total)}):\n\n{preview}\n\nPodrás recuperarlos desde la papelera hasta que la vacíes.";
        if (warning != null) msg += "\n\n" + warning;
        if (!await Dialogs.Confirm(this, "¿Mover a la papelera?", msg, "Mover a la papelera", "Cancelar",
                warning != null ? Dialogs.Tone.Warning : Dialogs.Tone.Question))
            return;

        var paths = nodes.Select(n => n.FullPath).ToList();
        var hwnd = Hwnd;
        Toast($"Moviendo {nodes.Count} elementos a la papelera…");
        if (Native.IsWindows) Native.Delete(hwnd, paths, true);           // muestra el progreso del propio Explorador
        else await Task.Run(() => Native.Delete(hwnd, paths, true));

        long freed = 0; int done = 0;
        bool focusGone = false;
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            bool gone = n.IsDir ? !Directory.Exists(paths[i]) : !File.Exists(paths[i]);
            if (!gone || n.Parent == null) continue;
            if (_focus != null && n.IsAncestorOf(_focus)) focusGone = true;
            freed += n.Size; done++;
            ReviewStore.Set(paths[i], false);
            n.Detach();
        }
        ReviewStore.Save();
        AfterTreeChanged(focusGone ? _root : _focus);
        Toast($"Enviados a la papelera {done} de {nodes.Count} elementos ({Fmt.Size(freed)}). Vacía la papelera para liberar el espacio.");
    }

    // ───────────────────────── Borrar ─────────────────────────

    private void SelExplorer_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected?.IsReal == true) Native.ShowInFileManager(_selected.FullPath);
    }

    private void SelRecycle_Click(object? sender, RoutedEventArgs e) { if (_selected != null) DeleteNode(_selected, false); }
    private void SelDelete_Click(object? sender, RoutedEventArgs e) { if (_selected != null) DeleteNode(_selected, true); }

    private async void DeleteNode(Node n, bool permanent)
    {
        if (!n.IsReal || n.Parent == null) return;
        string path = n.FullPath;
        var level = Guard.Check(path, out var reason);
        if (level == Guard.Level.Block)
        {
            await Dialogs.Info(this, "Protegido", $"No se puede borrar «{n.Name}».\n\n{reason}");
            return;
        }

        string what = n.IsDir ? $"la carpeta «{n.Name}» ({Fmt.Size(n.Size)}, {Fmt.Count(n.Files)} archivos)" : $"el archivo «{n.Name}» ({Fmt.Size(n.Size)})";
        string msg = permanent
            ? $"Se eliminará definitivamente {what}:\n\n{path}\n\nNo pasará por la papelera y no se podrá recuperar."
            : $"Se moverá a la papelera {what}:\n\n{path}";
        if (level == Guard.Level.Warn) msg += "\n\n⚠ " + reason;
        if (!await Dialogs.Confirm(this, permanent ? "¿Eliminar definitivamente?" : "¿Mover a la papelera?", msg,
                permanent ? "Eliminar" : "Mover a la papelera", "Cancelar",
                permanent ? Dialogs.Tone.Danger : level == Guard.Level.Warn ? Dialogs.Tone.Warning : Dialogs.Tone.Question))
            return;

        long before = n.Size;
        var hwnd = Hwnd;
        if (Native.IsWindows) Native.Delete(hwnd, new[] { path }, !permanent);
        else await Task.Run(() => Native.Delete(hwnd, new[] { path }, !permanent));

        bool gone = n.IsDir ? !Directory.Exists(path) : !File.Exists(path);
        var parent = n.Parent!;
        if (gone)
        {
            bool focusInside = _focus != null && n.IsAncestorOf(_focus);
            n.Detach();
            AfterTreeChanged(focusInside ? parent : _focus);
            Toast($"{(permanent ? "Eliminado" : "Enviado a la papelera")}: {n.Name} ({Fmt.Size(before)})" +
                  (permanent ? "" : ". Recuerda vaciar la papelera para liberar el espacio."));
        }
        else if (n.IsDir)
        {
            RescanNode(n);   // borrado parcial (archivos en uso, cancelado…)
        }
        else
        {
            Toast($"No se ha podido borrar {n.Name}.");
        }
    }

    private async void RescanNode(Node n)
    {
        if (!n.IsDir) return;
        string path = n.FullPath;
        Toast($"Volviendo a analizar {n.Name}…");
        var fresh = await Task.Run(() => new Scanner(CancellationToken.None).Scan(path));
        n.ReplaceContent(fresh);
        AfterTreeChanged(_focus);
        Toast($"{n.Name}: {Fmt.Size(n.Size)}");
    }

    private void AfterTreeChanged(Node? focus)
    {
        var sel = _selected;
        Navigate(focus ?? _root!);
        Select(sel != null && sel.Root == _root ? sel : null);
        RefreshDerivedLists();
        LoadDrives();
    }

    private void Toast(string text)
    {
        Summary.Text = text;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        t.Tick += (_, _) => { t.Stop(); if (Summary.Text == text) UpdateSummary(); };
        t.Start();
    }

    // ───────────────────────── Limpieza ─────────────────────────

    private async void MeasureClean()
    {
        foreach (var c in _clean) c.Size = -2;
        await Task.WhenAll(_clean.Select(async c => c.Size = await Task.Run(c.Measure)));
        UpdateHibernation();
    }

    private async void Clean_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not CleanItem item) return;

        if (item.Kind == CleanKind.Review)
        {
            var dir = item.Paths().FirstOrDefault();
            if (dir == null) return;
            var node = _root?.Find(dir);
            if (node != null) { Navigate(node); Tabs.SelectedIndex = 0; }
            else if (Directory.Exists(dir)) StartScan(dir, null);
            return;
        }

        if (!await Dialogs.Confirm(this, $"¿Limpiar «{item.Title}»?",
                $"Se liberarán unos {Fmt.Size(item.Size)}. Esto no se puede deshacer.", "Limpiar", "Cancelar", Dialogs.Tone.Warning))
            return;

        item.Busy = true;
        var hwnd = Hwnd;
        var (freed, skipped) = item.Kind == CleanKind.RecycleBin && Native.IsWindows
            ? item.Clean(hwnd)
            : await Task.Run(() => item.Clean(hwnd));
        item.Status = $"Liberados {Fmt.Size(Math.Max(0, freed))}" + (skipped > 0 ? $" · {Fmt.Count(skipped)} archivos en uso se han saltado" : "");
        item.Size = await Task.Run(item.Measure);
        item.Busy = false;

        if (_root != null)
            foreach (var p in item.Paths())
                if (_root.Find(p) is { IsDir: true } node) RescanNode(node);
        LoadDrives();
    }

    private void UpdateHibernation()
    {
        if (!Native.IsWindows) return;
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var hib = new DirectoryInfo(sysRoot).EnumerateFiles("hiberfil.sys").FirstOrDefault();
            if (hib == null || hib.Length <= 0) return;
            AddTool("Desactivar hibernación", () => Hiber_Click());
            HiberNote.Text = $"El archivo de hibernación ocupa {Fmt.Size(hib.Length)}. Si no usas «Hibernar», desactivarlo lo libera (pedirá permiso de administrador; el inicio rápido también se desactiva).";
        }
        catch { }
    }

    private async void Hiber_Click()
    {
        if (!await Dialogs.Confirm(this, "¿Desactivar la hibernación?",
                "Se borrará hiberfil.sys. Puedes volver a activarla con «powercfg /h on».", "Desactivar", "Cancelar", Dialogs.Tone.Warning))
            return;
        try
        {
            var p = Process.Start(new ProcessStartInfo("powercfg.exe", "/hibernate off")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
            HiberNote.Text = "Hibernación desactivada.";
            LoadDrives();
        }
        catch (Win32Exception) { /* cancelado en el aviso de Windows */ }
    }

    // ───────────────────────── Permisos ─────────────────────────

    private async void BtnAdmin_Click(object? sender, RoutedEventArgs e)
    {
        if (Native.IsMac)
        {
            Native.OpenFullDiskAccessSettings();
            await Dialogs.Info(this, "Acceso total al disco",
                "Se han abierto los Ajustes del Sistema. En «Acceso total al disco», pulsa «+», añade «Espacio en disco» desde Aplicaciones y actívalo.\n\n" +
                "Después cierra y vuelve a abrir la app: así podrá ver la papelera, Mail, Safari y el resto de carpetas protegidas.",
                Dialogs.Tone.Question);
            return;
        }
        if (Native.RestartAsAdmin()) Close();
    }
}
