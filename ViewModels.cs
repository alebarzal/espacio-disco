using Avalonia.Media;
using Material.Icons;

namespace EspacioDisco;

public sealed class ItemVM
{
    public required Node Node { get; init; }
    public required string Name { get; init; }
    public MaterialIconKind Icon { get; init; }
    public string SizeText { get; init; } = "";
    public string PctText { get; init; } = "";
    public string Detail { get; init; } = "";
    public IBrush Color { get; init; } = Brushes.Gray;
    public double Fraction { get; init; }
    public bool ShowCheck { get; set; }
    public bool IsChecked { get; set; }

    public static ItemVM From(Node n, long reference, Color color, string? detail = null)
    {
        double pct = reference > 0 ? 100.0 * n.Size / reference : 0;
        pct = Math.Clamp(pct, 0, 100);
        return new ItemVM
        {
            Node = n,
            Name = n.Name,
            Icon = n.Kind switch
            {
                NodeKind.Directory => MaterialIconKind.Folder,
                NodeKind.File => Categories.Icons[n.Category],
                NodeKind.Synthetic => MaterialIconKind.Cog,
                _ => MaterialIconKind.DotsHorizontal,
            },
            SizeText = Fmt.Size(n.Size),
            PctText = Fmt.Pct(pct),
            Detail = detail ?? n.Kind switch
            {
                NodeKind.Directory => $"{Fmt.Count(n.Files)} archivos" + (n.Day > 0 ? $" · cambiado {Fmt.Ago(n.Day)}" : "") + (n.Denied ? " · sin acceso a parte" : ""),
                NodeKind.File => Categories.Names[n.Category] + (n.Day > 0 ? $" · cambiado {Fmt.Ago(n.Day)}" : ""),
                NodeKind.Synthetic => "Memoria virtual, instantáneas, carpetas protegidas…",
                _ => "",
            },
            Color = Palette.Brush(color),
            Fraction = pct / 100,
        };
    }
}

public sealed class DriveVM
{
    public required DriveInfo Drive { get; init; }
    public string Path => Drive.RootDirectory.FullName;
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public double UsedFraction { get; init; }
    public IBrush BarBrush { get; init; } = Brushes.DodgerBlue;

    public static DriveVM From(DriveInfo d)
    {
        long total = d.TotalSize, free = d.TotalFreeSpace, used = total - free;
        double usedFraction = total > 0 ? (double)used / total : 0;
        string title;
        if (Native.IsMac)
            title = d.RootDirectory.FullName == "/" ? "Disco del Mac" : System.IO.Path.GetFileName(d.RootDirectory.FullName.TrimEnd('/'));
        else
        {
            string label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                ? (d.DriveType == DriveType.Removable ? "Extraíble" : "Disco local")
                : d.VolumeLabel;
            title = $"{label} ({d.Name.TrimEnd('\\')})";
        }
        return new DriveVM
        {
            Drive = d,
            Title = title,
            Text = $"{Fmt.Size(free)} libres de {Fmt.Size(total)}",
            UsedFraction = usedFraction,
            BarBrush = Palette.Brush(usedFraction > 0.9 ? Avalonia.Media.Color.FromRgb(0xE8, 0x5D, 0x55)
                                    : usedFraction > 0.75 ? Avalonia.Media.Color.FromRgb(0xF0, 0xA8, 0x3C)
                                    : Avalonia.Media.Color.FromRgb(0x4F, 0x9D, 0xF7)),
        };
    }

    /// <summary>Unidades que tiene sentido analizar.</summary>
    public static List<DriveVM> List()
    {
        var all = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.TotalSize < (1L << 30)) continue;
                if (d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                if (Native.IsMac)
                {
                    var p = d.RootDirectory.FullName;
                    if (p != "/" && !p.StartsWith("/Volumes/", StringComparison.Ordinal)) continue;
                }
                all.Add(d);
            }
            catch { }
        }
        return all.Select(From).ToList();
    }
}

public sealed class GroupVM
{
    private const int MaxItems = 60;
    private static readonly HashSet<string> ExpandedTitles = new();

    public required SuggestionGroup Group { get; init; }
    public string Title => Group.Title;
    public string Description => Group.Description;
    public string Badge => Advisor.Label(Group.Verdict);
    public MaterialIconKind Icon => Advisor.Icon(Group.Verdict);
    public IBrush BadgeBrush => Palette.Brush(Advisor.ColorOf(Group.Verdict));
    public string TotalText => Fmt.Size(Group.Total);
    public string CountText => Group.Items.Count == 1 ? "1 elemento" : $"{Fmt.Count(Group.Items.Count)} elementos";
    public List<ItemVM> Items { get; init; } = new();
    public string MoreText => $"… y {Fmt.Count(Group.Items.Count - MaxItems)} más (los más pequeños)";
    public bool HasMore => Group.Items.Count > MaxItems;

    public bool IsExpanded
    {
        get => ExpandedTitles.Contains(Title);
        set { if (value) ExpandedTitles.Add(Title); else ExpandedTitles.Remove(Title); }
    }

    public string ActionText => Group.Action switch
    {
        GroupAction.Recycle => $"Mover todo a la papelera ({Fmt.Size(Group.Total)})",
        GroupAction.Cleanmgr => "Abrir el Liberador de espacio",
        GroupAction.Apps => Native.IsMac ? "Abrir la carpeta Aplicaciones" : "Abrir Configuración → Aplicaciones",
        GroupAction.MarkReviewed => "Marcar todo como revisado",
        _ => "",
    };
    public bool HasAction => Group.Action != GroupAction.None;

    public static GroupVM From(SuggestionGroup g, bool withChecks)
    {
        var color = Advisor.ColorOf(g.Verdict);
        long top = g.Items.Count > 0 ? Math.Max(1, g.Items[0].node.Size) : 1;
        return new GroupVM
        {
            Group = g,
            Items = g.Items.Take(MaxItems).Select(i =>
            {
                var vm = ItemVM.From(i.node, top, color, i.detail);
                if (withChecks)
                {
                    vm.ShowCheck = true;
                    vm.IsChecked = ReviewStore.Contains(i.node.FullPath);
                }
                return vm;
            }).ToList(),
        };
    }
}

public sealed record CrumbVM(string Name, Node Node, bool ShowSeparator);
