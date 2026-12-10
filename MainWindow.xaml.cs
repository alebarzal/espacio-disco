using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EspacioDisco;

public sealed record CrumbVM(string Name, Node Node, Visibility SepVisibility);

public partial class MainWindow : Window
{
    private Node? _root, _focus, _selected;
    private CancellationTokenSource? _cts;
    private Scanner? _scanner;
    private long _expectedBytes;
    private readonly Stopwatch _scanWatch = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly ObservableCollection<CleanItem> _clean = new(CleanItem.Defaults());
    private bool _cleanMeasured;
    private byte? _typeCategory;
    private bool _suppressSelection;

    public MainWindow()
    {
        InitializeComponent();
        CleanList.ItemsSource = _clean;
        LoadDrives();

        bool admin = Native.IsAdmin;
        AdminBadge.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
        BtnAdmin.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;

        Chart.ItemClicked += OnChartClick;
        Tree.ItemClicked += OnChartClick;
        Chart.ItemMenu += n => { Select(n); ShowMenu(n); };
        Tree.ItemMenu += n => { Select(n); ShowMenu(n); };
        Chart.BackgroundClicked += GoUp;
        TypeChart.ItemClicked += n => ShowType(n.Category);

        _timer.Tick += (_, _) => UpdateProgress();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Back && !(Keyboard.FocusedElement is TextBox)) { GoUp(); e.Handled = true; }
        };
        Closing += (_, _) => _cts?.Cancel();

        // Autoprueba: EspacioDisco.exe --snapshot <ruta> <salida.png> [bloques|tipos|limpieza]
        var args = Environment.GetCommandLineArgs();
        if (args.Length >= 4 && args[1] == "--snapshot")
            Loaded += async (_, _) => await Snapshot(args[2], args[3], args.Length > 4 ? args[4] : "");
    }

    private async Task Snapshot(string path, string output, string mode)
    {
        StartScan(path, null);
        while (_root == null) await Task.Delay(200);
        if (mode == "bloques") View_Click(TglBlocks, new RoutedEventArgs());
        if (mode == "tipos") { Tabs.SelectedItem = TypesTab; await Task.Delay(1500); ShowType(0); }
        if (mode is "consejos" or "revisado")
        {
            Tabs.SelectedItem = AdviceTab;
            await Task.Delay(4000);
            if (mode == "revisado")
            {
                // Solo en memoria (no se guarda): marca 3 elementos naranjas y abre los dos primeros grupos
                var review = _adviceView.Where(g => g.Verdict == Verdict.Review).SelectMany(g => g.Items).Take(3).ToList();
                foreach (var it in review) ReviewStore.Set(it.node.FullPath, true);
                RenderAdvice(resetScroll: true);
                if (AdviceGroups.ItemsSource is List<GroupVM> vms)
                {
                    vms[0].IsExpanded = true;
                    var firstReview = vms.FirstOrDefault(v => v.Group.Verdict == Verdict.Review);
                    if (firstReview != null) firstReview.IsExpanded = true;
                    RenderAdvice(resetScroll: true);
                }
                await Task.Delay(800);
                if (review.Count > 0) Select(review[0].node);
            }
            else if (AdviceGroups.ItemsSource is List<GroupVM> gs && gs.Count > 0)
                Select(gs.SelectMany(g => g.Items).OrderByDescending(i => i.Node.Size).First(i => Advisor.Assess(i.Node).Verdict == Verdict.Review).Node);
        }
        if (mode == "limpieza") { Tabs.SelectedItem = CleanTab; await Task.Delay(6000); }
        if (mode == "grandes") Tabs.SelectedItem = BigTab;
        await Task.Delay(1500);
        var dpi = VisualTreeHelper.GetDpi(this);
        var content = (FrameworkElement)Content;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }
        bmp.Render(dv);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using (var fs = File.Create(output)) enc.Save(fs);
        Application.Current.Shutdown();
    }

    private IntPtr Hwnd => new WindowInteropHelper(this).Handle;

    // ───────────────────────── Unidades y análisis ─────────────────────────

    private void LoadDrives()
    {
        DrivesList.ItemsSource = DriveInfo.GetDrives()
            .Where(d => { try { return d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Network; } catch { return false; } })
            .Select(DriveVM.From).ToList();
    }

    private void Drive_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is DriveVM d) StartScan(d.Drive.RootDirectory.FullName, d.Title);
    }

    private void BtnFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Elige la carpeta que quieres analizar" };
        if (dlg.ShowDialog(this) == true) StartScan(dlg.FolderName, null);
    }

    private async void StartScan(string path, string? title)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var scanner = _scanner = new Scanner(cts.Token);

        bool isDrive = Path.GetPathRoot(path) == path;
        _expectedBytes = 0;
        if (isDrive)
        {
            try { var di = new DriveInfo(path); _expectedBytes = di.TotalSize - di.TotalFreeSpace; } catch { }
        }

        ScanTitle.Text = "Analizando " + (title ?? path) + "…";
        ScanBar.IsIndeterminate = _expectedBytes <= 0;
        ScanBar.Value = 0;
        ScanOverlay.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        _scanWatch.Restart();
        _timer.Start();
        UpdateProgress();

        Node root;
        try
        {
            root = await Task.Factory.StartNew(() => scanner.Scan(path, title), cts.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) { root = null!; }
        finally
        {
            if (_cts == cts) { _timer.Stop(); ScanOverlay.Visibility = Visibility.Collapsed; }
        }

        if (_cts != cts) return;                 // se lanzó otro análisis entretanto
        if (cts.IsCancellationRequested || root == null)
        {
            if (_root == null) EmptyState.Visibility = Visibility.Visible;
            return;
        }
        _scanWatch.Stop();

        // Lo que Windows dice que está usado pero no hemos podido ver
        if (isDrive && _expectedBytes > 0)
        {
            long missing = _expectedBytes - root.Size;
            if (missing > Math.Max(256L << 20, _expectedBytes / 200))
            {
                root.Children ??= new();
                root.Children.Add(new Node
                {
                    Name = "Sistema y sin acceso", Kind = NodeKind.Synthetic, Size = missing, Parent = root,
                });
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

        string denied = scanner.DeniedDirs > 0
            ? $"  ·  {Fmt.Count(scanner.DeniedDirs)} carpetas sin permiso" + (Native.IsAdmin ? "" : " (ejecuta como administrador para verlas)")
            : "";
        _summaryBase = $"{Fmt.Count(scanner.FilesScanned)} archivos y {Fmt.Count(scanner.DirsScanned)} carpetas analizados en {_scanWatch.Elapsed.TotalSeconds:0.0} s{denied}";
        UpdateSummary();
    }

    private string _summaryBase = "";

    private void UpdateSummary()
    {
        if (_focus == null) { Summary.Text = ""; return; }
        Summary.Text = _summaryBase;
    }

    private void UpdateProgress()
    {
        var s = _scanner;
        if (s == null) return;
        long bytes = Interlocked.Read(ref s.BytesScanned);
        if (_expectedBytes > 0) ScanBar.Value = Math.Min(1, (double)bytes / _expectedBytes);
        ScanStats.Text = $"{Fmt.Size(bytes)}  ·  {Fmt.Count(Interlocked.Read(ref s.FilesScanned))} archivos  ·  {Fmt.Count(Interlocked.Read(ref s.DirsScanned))} carpetas  ·  {_scanWatch.Elapsed:m\\:ss}";
        ScanPath.Text = s.Current;
    }

    private void CancelScan_Click(object sender, RoutedEventArgs e) => _cts?.Cancel();

    // ───────────────────────── Navegación ─────────────────────────

    private void Navigate(Node n)
    {
        if (!n.IsDir) return;
        _focus = n;
        Chart.SetFocus(n);
        Tree.SetFocus(n);
        BtnUp.IsEnabled = n.Parent != null;

        var crumbs = new List<CrumbVM>();
        for (var a = n; a != null; a = a.Parent) crumbs.Insert(0, new CrumbVM(a.Name, a, Visibility.Visible));
        if (crumbs.Count > 0) crumbs[0] = crumbs[0] with { SepVisibility = Visibility.Collapsed };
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
        if (_focus?.Parent != null)
        {
            var from = _focus;
            Navigate(_focus.Parent);
            Select(from);
        }
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => GoUp();

    private void Crumb_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is Node n) Navigate(n);
    }

    private void OnChartClick(Node n)
    {
        if (n.IsDir && n.Children?.Count > 0) { Navigate(n); Select(n); }
        else Select(n);
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        bool rings = sender == TglRings;
        TglRings.IsChecked = rings;
        TglBlocks.IsChecked = !rings;
        Chart.Visibility = rings ? Visibility.Visible : Visibility.Collapsed;
        Tree.Visibility = rings ? Visibility.Collapsed : Visibility.Visible;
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
            AdviceBox.Visibility = Visibility.Collapsed;
            return;
        }
        SelName.Text = n.Name;
        SelSize.Text = Fmt.Size(n.Size);
        SelPath.Text = n.IsReal ? n.FullPath : n.Kind == NodeKind.Synthetic
            ? "Espacio que Windows marca como usado pero no se puede leer: memoria virtual, puntos de restauración, carpetas protegidas…"
            : "";
        SelActions.IsEnabled = n.IsReal;
        var adv = Advisor.Assess(n);
        var col = Advisor.ColorOf(adv.Verdict);
        AdviceBox.Visibility = Visibility.Visible;
        AdviceBox.Background = Palette.Brush(Color.FromArgb(0x26, col.R, col.G, col.B));
        AdviceIcon.Text = Advisor.Icon(adv.Verdict);
        AdviceIcon.Foreground = AdviceLabel.Foreground = Palette.Brush(col);
        AdviceLabel.Text = Advisor.Label(adv.Verdict);
        AdviceText.Text = adv.Text;

        _suppressSelection = true;
        foreach (var lb in new[] { ItemsList, BigList, TypeFiles })
        {
            var match = (lb.ItemsSource as IEnumerable<ItemVM>)?.FirstOrDefault(v => v.Node == n);
            lb.SelectedItem = match;
            if (match != null && lb.IsVisible) lb.ScrollIntoView(match);
        }
        _suppressSelection = false;
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        if (((ListBox)sender).SelectedItem is ItemVM vm) Select(vm.Node);
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (((ListBox)sender).SelectedItem is not ItemVM vm) return;
        Activate(vm.Node, sender == ItemsList);
    }

    /// <summary>Entra en una carpeta, o muestra dónde está un archivo.</summary>
    private void Activate(Node n, bool fromContents)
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

    private void List_RightClick(object sender, MouseButtonEventArgs e)
    {
        var lb = (ListBox)sender;
        if (ItemsControl.ContainerFromElement(lb, (DependencyObject)e.OriginalSource) is ListBoxItem item && item.DataContext is ItemVM vm)
        {
            lb.SelectedItem = vm;
            Select(vm.Node);
            ShowMenu(vm.Node);
            e.Handled = true;
        }
    }

    private void List_KeyDown(object sender, KeyEventArgs e)
    {
        if (((ListBox)sender).SelectedItem is not ItemVM vm) return;
        if (e.Key == Key.Delete) { DeleteNode(vm.Node, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; }
        else if (e.Key == Key.Enter) { Activate(vm.Node, sender == ItemsList); e.Handled = true; }
    }

    private void ShowMenu(Node n)
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = PlacementMode.MousePoint };
        MenuItem Item(string text, string icon, Action act, bool enabled = true)
        {
            var mi = new MenuItem
            {
                Header = text,
                IsEnabled = enabled,
                Icon = new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
            };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }

        if (n.IsDir && n.Children?.Count > 0) Item("Entrar en la carpeta", "\uE8B7", () => { Navigate(n); Select(n); });
        if (n.Kind == NodeKind.File && n.Parent != null && n.Parent != _focus) Item("Ir a su carpeta", "\uE8B7", () => Activate(n, false));
        if (n.IsReal)
        {
            Item("Mostrar en el Explorador", "\uE838", () => Native.ShowInExplorer(n.FullPath));
            if (n.Kind == NodeKind.File) Item("Abrir", "\uE8A7", () => Native.Open(n.FullPath));
            Item("Copiar ruta", "\uE8C8", () => Clipboard.SetText(n.FullPath));
            if (n.IsDir) Item("Volver a analizar esta carpeta", "\uE72C", () => RescanNode(n));
            menu.Items.Add(new Separator());
            Item("Mover a la papelera", "\uE74D", () => DeleteNode(n, false));
            Item("Eliminar definitivamente", "\uE711", () => DeleteNode(n, true));
        }
        if (menu.Items.Count > 0) menu.IsOpen = true;
    }

    private void RefreshDerivedLists()
    {
        if (_root == null) return;
        var root = _root;
        Task.Run(() =>
        {
            var big = root.TopFiles(300);
            var cat = new long[Categories.Count];
            foreach (var f in root.AllFiles()) cat[f.Category] += f.Size;
            var advice = Advisor.Analyze(root);
            return (big, cat, advice);
        }).ContinueWith(t =>
        {
            if (_root != root || t.IsFaulted) return;
            var (big, cat, advice) = t.Result;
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
        }, TaskScheduler.FromCurrentSynchronizationContext());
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
        double offset = AdviceScroll.VerticalOffset;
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
        AdviceButtons.Visibility = _adviceView.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnDeleteSafeText.Text = $"Borrar lo que se puede borrar ({Fmt.Size(safe)})";
        BtnDeleteSafe.IsEnabled = safeNodes.Count > 0;
        BtnDeleteReviewText.Text = $"Borrar también lo de revisar ({Fmt.Size(review)})";
        BtnDeleteReview.IsEnabled = reviewNodes.Count > 0;

        AdviceGroups.ItemsSource = view.Select(v => GroupVM.From(v.g, v.checks)).ToList();
        if (resetScroll) AdviceScroll.ScrollToTop();
        else Dispatcher.BeginInvoke(() => AdviceScroll.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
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

    private void Nested_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Las listas dentro de cada grupo no tienen scroll propio: la rueda mueve la pestaña entera.
        e.Handled = true;
        AdviceScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender });
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.DataContext is not ItemVM vm) return;
        ReviewStore.Set(vm.Node.FullPath, cb.IsChecked == true);
        ReviewStore.Save();
        var node = vm.Node;
        Dispatcher.BeginInvoke(() =>
        {
            RenderAdvice(resetScroll: false);
            Select(node);
        });
    }

    private void GroupAction_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not GroupVM vm) return;
        var g = vm.Group;
        switch (g.Action)
        {
            case GroupAction.Cleanmgr: Native.Open("cleanmgr.exe"); return;
            case GroupAction.Apps: Native.Open("ms-settings:appsfeatures"); return;
            case GroupAction.MarkReviewed:
                foreach (var it in g.Items) ReviewStore.Set(it.node.FullPath, true);
                ReviewStore.Save();
                RenderAdvice(resetScroll: false);
                Toast($"{g.Items.Count} elementos de «{g.Title}» pasados a «Revisado por ti».");
                return;
            case GroupAction.Recycle:
                RecycleNodes(Deletable(new[] { g }), $"de «{g.Title}»", null);
                return;
        }
    }

    private void DeleteSafe_Click(object sender, RoutedEventArgs e) =>
        RecycleNodes(Deletable(SafeGroups()), "que se pueden borrar", null);

    private void DeleteReview_Click(object sender, RoutedEventArgs e)
    {
        var nodes = Deletable(SafeGroups().Concat(_adviceView.Where(g => g.Verdict == Verdict.Review)));
        int unreviewed = Deletable(_adviceView.Where(g => g.Verdict == Verdict.Review)).Count;
        RecycleNodes(nodes, "verdes y naranjas",
            $"⚠ Incluye {unreviewed} elementos de «Revisa antes» que no has marcado como revisados: pueden ser fotos, vídeos o documentos que quieras conservar.");
    }

    private void RecycleNodes(List<Node> nodes, string what, string? warning)
    {
        if (nodes.Count == 0) return;
        long total = nodes.Sum(n => n.Size);
        var preview = string.Join("\n", nodes.OrderByDescending(n => n.Size).Take(8).Select(n => $"  • {n.Name}  ({Fmt.Size(n.Size)})"));
        if (nodes.Count > 8) preview += $"\n  … y {nodes.Count - 8} más";
        string msg = $"¿Mover a la papelera {nodes.Count} elementos {what} ({Fmt.Size(total)})?\n\n{preview}\n\nPodrás recuperarlos desde la papelera hasta que la vacíes.";
        if (warning != null) msg += "\n\n" + warning;
        if (MessageBox.Show(this, msg, "Mover a la papelera", MessageBoxButton.YesNo,
                warning != null ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var paths = nodes.Select(n => n.FullPath).ToList();
        Native.DeleteMany(Hwnd, paths, true);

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

    private void TypeLegend_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is Node n) ShowType(n.Category);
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

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        if (Tabs.SelectedItem == AdviceTab) Dispatcher.BeginInvoke(() => AdviceScroll.ScrollToTop(), DispatcherPriority.Loaded);
        if (Tabs.SelectedItem == CleanTab && !_cleanMeasured)
        {
            _cleanMeasured = true;
            MeasureClean();
        }
    }

    // ───────────────────────── Borrar ─────────────────────────

    private void SelExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_selected?.IsReal == true) Native.ShowInExplorer(_selected.FullPath);
    }

    private void SelRecycle_Click(object sender, RoutedEventArgs e) { if (_selected != null) DeleteNode(_selected, false); }
    private void SelDelete_Click(object sender, RoutedEventArgs e) { if (_selected != null) DeleteNode(_selected, true); }

    private void DeleteNode(Node n, bool permanent)
    {
        if (!n.IsReal || n.Parent == null) return;
        string path = n.FullPath;
        var level = Guard.Check(path, out var reason);
        if (level == Guard.Level.Block)
        {
            MessageBox.Show(this, $"No se puede borrar «{n.Name}».\n\n{reason}", "Protegido", MessageBoxButton.OK, MessageBoxImage.Stop);
            return;
        }

        string what = n.IsDir ? $"la carpeta «{n.Name}» ({Fmt.Size(n.Size)}, {Fmt.Count(n.Files)} archivos)" : $"el archivo «{n.Name}» ({Fmt.Size(n.Size)})";
        string msg = permanent
            ? $"¿Eliminar definitivamente {what}?\n\n{path}\n\nNo pasará por la papelera y no se podrá recuperar."
            : $"¿Mover a la papelera {what}?\n\n{path}";
        if (level == Guard.Level.Warn) msg += "\n\n⚠ " + reason;
        if (MessageBox.Show(this, msg, permanent ? "Eliminar definitivamente" : "Mover a la papelera",
                MessageBoxButton.YesNo, level == Guard.Level.Warn || permanent ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        long before = n.Size;
        Native.Delete(Hwnd, path, !permanent);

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
            // Borrado parcial (archivos en uso, cancelado…): se vuelve a medir la carpeta
            RescanNode(n);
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
        foreach (var c in _clean) c.Size = -1;
        await Task.WhenAll(_clean.Select(async c =>
        {
            c.Size = await Task.Run(c.Measure);
        }));
        UpdateHibernation();
    }

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is not CleanItem item) return;

        if (item.Kind == CleanKind.Review)
        {
            var dir = item.Paths().FirstOrDefault();
            if (dir == null) return;
            var node = _root?.Find(dir);
            if (node != null) { Navigate(node); Tabs.SelectedIndex = 0; }
            else StartScan(dir, null);
            return;
        }

        if (MessageBox.Show(this, $"¿Limpiar «{item.Title}»?\n\nSe liberarán unos {Fmt.Size(item.Size)}. Esto no se puede deshacer.",
                "Limpieza", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        item.Busy = true;
        var hwnd = Hwnd;
        var (freed, skipped) = item.Kind == CleanKind.RecycleBin
            ? item.Clean(hwnd)
            : await Task.Run(() => item.Clean(hwnd));
        item.Status = $"Liberados {Fmt.Size(Math.Max(0, freed))}" + (skipped > 0 ? $" · {Fmt.Count(skipped)} archivos en uso se han saltado" : "");
        item.Size = await Task.Run(item.Measure);
        item.Busy = false;

        // Actualiza el árbol si esas carpetas estaban analizadas
        if (_root != null)
            foreach (var p in item.Paths())
                if (_root.Find(p) is { IsDir: true } node) RescanNode(node);
        LoadDrives();
    }

    private void UpdateHibernation()
    {
        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var hib = new DirectoryInfo(sysRoot).EnumerateFiles("hiberfil.sys").FirstOrDefault();
            if (hib != null && hib.Length > 0)
            {
                BtnHiber.Visibility = Visibility.Visible;
                HiberNote.Text = $"El archivo de hibernación ocupa {Fmt.Size(hib.Length)}. Si no usas «Hibernar», desactivarlo lo libera (pedirá permiso de administrador; el inicio rápido también se desactiva).";
            }
        }
        catch { }
    }

    private void Cleanmgr_Click(object sender, RoutedEventArgs e) => Native.Open("cleanmgr.exe");
    private void StorageSense_Click(object sender, RoutedEventArgs e) => Native.Open("ms-settings:storagesense");
    private void Apps_Click(object sender, RoutedEventArgs e) => Native.Open("ms-settings:appsfeatures");

    private void Hiber_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "¿Desactivar la hibernación?\n\nSe borrará hiberfil.sys. Puedes volver a activarla con «powercfg /h on».",
                "Hibernación", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            var p = Process.Start(new ProcessStartInfo("powercfg.exe", "/hibernate off")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(15000);
            BtnHiber.Visibility = Visibility.Collapsed;
            HiberNote.Text = "Hibernación desactivada.";
            LoadDrives();
        }
        catch (Win32Exception) { /* cancelado en el aviso de Windows */ }
    }

    // ───────────────────────── Administrador ─────────────────────────

    private void BtnAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Win32Exception) { }
    }
}
