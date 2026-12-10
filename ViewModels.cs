using System.Windows;
using System.Windows.Media;

namespace EspacioDisco;

public sealed class ItemVM
{
    public required Node Node { get; init; }
    public required string Name { get; init; }
    public string Icon { get; init; } = "";
    public string SizeText { get; init; } = "";
    public string PctText { get; init; } = "";
    public string Detail { get; init; } = "";
    public Brush Color { get; init; } = Brushes.Gray;
    public GridLength BarFill { get; init; }
    public GridLength BarRest { get; init; }
    public Visibility CheckVisibility { get; set; } = Visibility.Collapsed;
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
                NodeKind.Directory => "",
                NodeKind.File => Categories.Icons[n.Category],
                NodeKind.Synthetic => "",
                _ => "",
            },
            SizeText = Fmt.Size(n.Size),
            PctText = Fmt.Pct(pct),
            Detail = detail ?? n.Kind switch
            {
                NodeKind.Directory => $"{Fmt.Count(n.Files)} archivos" + (n.Day > 0 ? $" · cambiado {Fmt.Ago(n.Day)}" : "") + (n.Denied ? " · sin acceso a parte" : ""),
                NodeKind.File => Categories.Names[n.Category] + (n.Day > 0 ? $" · cambiado {Fmt.Ago(n.Day)}" : ""),
                NodeKind.Synthetic => "Paginación, instantáneas, carpetas protegidas…",
                _ => "",
            },
            Color = Palette.Brush(color),
            BarFill = new GridLength(Math.Max(pct, 0.0001), GridUnitType.Star),
            BarRest = new GridLength(Math.Max(100 - pct, 0.0001), GridUnitType.Star),
        };
    }
}

public sealed class DriveVM
{
    public required DriveInfo Drive { get; init; }
    public string Title { get; init; } = "";
    public string Text { get; init; } = "";
    public GridLength UsedStar { get; init; }
    public GridLength FreeStar { get; init; }
    public Brush BarBrush { get; init; } = Brushes.DodgerBlue;

    public static DriveVM From(DriveInfo d)
    {
        long total = d.TotalSize, free = d.TotalFreeSpace, used = total - free;
        double usedPct = total > 0 ? 100.0 * used / total : 0;
        string label = string.IsNullOrWhiteSpace(d.VolumeLabel)
            ? (d.DriveType == DriveType.Removable ? "Extraíble" : "Disco local")
            : d.VolumeLabel;
        return new DriveVM
        {
            Drive = d,
            Title = $"{label} ({d.Name.TrimEnd('\\')})",
            Text = $"{Fmt.Size(free)} libres de {Fmt.Size(total)}",
            UsedStar = new GridLength(Math.Max(usedPct, 0.0001), GridUnitType.Star),
            FreeStar = new GridLength(Math.Max(100 - usedPct, 0.0001), GridUnitType.Star),
            BarBrush = Palette.Brush(usedPct > 90 ? System.Windows.Media.Color.FromRgb(0xE8, 0x5D, 0x55)
                                    : usedPct > 75 ? System.Windows.Media.Color.FromRgb(0xF0, 0xA8, 0x3C)
                                    : System.Windows.Media.Color.FromRgb(0x4F, 0x9D, 0xF7)),
        };
    }
}

public sealed class GroupVM
{
    private const int MaxItems = 60;

    public required SuggestionGroup Group { get; init; }
    public string Title => Group.Title;
    public string Description => Group.Description;
    public string Badge => Advisor.Label(Group.Verdict);
    public string Icon => Advisor.Icon(Group.Verdict);
    public Brush BadgeBrush => Palette.Brush(Advisor.ColorOf(Group.Verdict));
    public string TotalText => Fmt.Size(Group.Total);
    public string CountText => Group.Items.Count == 1 ? "1 elemento" : $"{Fmt.Count(Group.Items.Count)} elementos";
    private static readonly HashSet<string> ExpandedTitles = new();
    public bool IsExpanded
    {
        get => ExpandedTitles.Contains(Title);
        set { if (value) ExpandedTitles.Add(Title); else ExpandedTitles.Remove(Title); }
    }
    public List<ItemVM> Items { get; init; } = new();
    public string MoreText => $"… y {Fmt.Count(Group.Items.Count - MaxItems)} más (los más pequeños)";
    public Visibility MoreVisibility => Group.Items.Count > MaxItems ? Visibility.Visible : Visibility.Collapsed;

    public string ActionText => Group.Action switch
    {
        GroupAction.Recycle => $"Mover todo a la papelera ({Fmt.Size(Group.Total)})",
        GroupAction.Cleanmgr => "Abrir el Liberador de espacio",
        GroupAction.Apps => "Abrir Configuración → Aplicaciones",
        GroupAction.MarkReviewed => "Marcar todo como revisado",
        _ => "",
    };
    public Visibility ActionVisibility => Group.Action == GroupAction.None ? Visibility.Collapsed : Visibility.Visible;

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
                    vm.CheckVisibility = Visibility.Visible;
                    vm.IsChecked = ReviewStore.Contains(i.node.FullPath);
                }
                return vm;
            }).ToList(),
        };
    }
}