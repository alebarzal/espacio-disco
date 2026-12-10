using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace EspacioDisco;

/// <summary>Cuadros de confirmación y aviso con el estilo de la app.</summary>
public static class Dialogs
{
    public enum Tone { Question, Warning, Danger, Stop }

    public static async Task<bool> Confirm(Window owner, string title, string message,
        string yes = "Sí", string? no = "Cancelar", Tone tone = Tone.Question)
    {
        var (icon, color) = tone switch
        {
            Tone.Warning => (MaterialIconKind.Alert, Color.FromRgb(0xF0, 0xA8, 0x3C)),
            Tone.Danger => (MaterialIconKind.DeleteForever, Color.FromRgb(0xE8, 0x5D, 0x55)),
            Tone.Stop => (MaterialIconKind.Cancel, Color.FromRgb(0xE8, 0x5D, 0x55)),
            _ => (MaterialIconKind.HelpCircle, Color.FromRgb(0x4F, 0x9D, 0xF7)),
        };

        bool result = false;
        var win = new Window
        {
            Title = title,
            Width = 540,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Palette.Brush(Color.FromRgb(0x1E, 0x20, 0x26)),
        };

        var yesBtn = new Button { Content = yes, Padding = new Thickness(18, 7), MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (tone is Tone.Question or Tone.Warning) yesBtn.Classes.Add("accent");
        yesBtn.Click += (_, _) => { result = true; win.Close(); };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
        if (no != null)
        {
            var noBtn = new Button { Content = no, Padding = new Thickness(18, 7), MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
            noBtn.Click += (_, _) => { result = false; win.Close(); };
            buttons.Children.Add(noBtn);
        }
        buttons.Children.Add(yesBtn);

        var body = new DockPanel();
        var iconCtl = new MaterialIcon { Kind = icon, Width = 30, Height = 30, Foreground = Palette.Brush(color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 16, 0) };
        DockPanel.SetDock(iconCtl, Dock.Left);
        body.Children.Add(iconCtl);
        body.Children.Add(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap },
                new ScrollViewer
                {
                    MaxHeight = 420,
                    Content = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                },
            },
        });

        win.Content = new StackPanel { Margin = new Thickness(22, 20), Children = { body, buttons } };
        win.Opened += (_, _) => yesBtn.Focus();
        await win.ShowDialog(owner);
        return result;
    }

    public static Task Info(Window owner, string title, string message, Tone tone = Tone.Stop) =>
        Confirm(owner, title, message, "Entendido", null, tone);
}
