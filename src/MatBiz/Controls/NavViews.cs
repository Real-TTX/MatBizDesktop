using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Shell;
using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The menu of the open company (<see cref="NavModel"/>) as the menu of MatDesktop.</summary>
internal static class NavViews
{
    public static string InBrowser => T("Öffnet sich im Browser", "Opens in the browser");

    /// <summary>The menu with its counts. Verbindungen and Einstellungen stand below the line, with any server and with none.</summary>
    public static MatNavModel Of(NavModel model) => new(
        [
            new MatNavSection(null, [.. model.Top.Select(EntryOf)]),
            .. model.Groups.Select(group => new MatNavSection(group.Title, [.. group.Items.Select(EntryOf)])),
        ])
    {
        Bottom =
        [
            new MatNavEntry(NavKeys.Connections, "plug", T("Verbindungen", "Connections")),
            new MatNavEntry(NavKeys.Settings, "settings", T("Einstellungen", "Settings"), Shortcuts.Name(",")),
        ],
    };

    /// <summary>An icon the sprite of this version has: the server may know a newer one.</summary>
    public static string IconOf(string? icon, string otherwise = "file") => icon is { Length: > 0 } && MatIcon.Find(icon) is not null ? icon : otherwise;

    public static MatTone ToneOf(MenuBadgeTone tone) => tone switch
    {
        MenuBadgeTone.Warn => MatTone.Warning,
        MenuBadgeTone.Error => MatTone.Danger,
        _ => MatTone.Muted,
    };

    public static MatTone ToneOf(TileTone tone) => tone switch
    {
        TileTone.Ok => MatTone.Success,
        TileTone.Warn => MatTone.Warning,
        TileTone.Error => MatTone.Danger,
        TileTone.Info => MatTone.Info,
        TileTone.Accent => MatTone.Accent,
        _ => MatTone.Muted,
    };

    /// <summary>
    /// The sign of a page that opens in the browser, between the label and the count, so that the counts stay below each other. The menu of MatDesktop has no place for it: it goes into the
    /// item's own layout once the item has one. On the rail there is no room, and in the narrow menu it gives way when it would cut the name; the words of the tooltip and for a screen reader stay.
    /// </summary>
    public static void MarkExternal(MatNavItem item)
    {
        AutomationProperties.SetHelpText(item, InBrowser);
        item.PropertyChanged += (_, _) => Explain(); // the item sets its tooltip anew with every change, on the rail its name
        Explain();
        item.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<Border>("Count") is not { Parent: Grid row } count || e.NameScope.Find<TextBlock>("Label") is not { } label || row.ColumnDefinitions.Count != 3)
            {
                return;
            }

            var sign = ExternalSign();
            sign.Margin = new Thickness(8, 0, 0, 0);
            Place();
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(count, 3);
            Grid.SetColumn(sign, 2);
            row.Children.Add(sign);
            item.PropertyChanged += (_, change) =>
            {
                if (change.Property == MatNavItem.IsFoldedProperty)
                {
                    Place();
                }
            };
            row.PropertyChanged += (_, change) =>
            {
                if (change.Property == Visual.BoundsProperty)
                {
                    Place();
                }
            };
            count.PropertyChanged += (_, change) =>
            {
                if (change.Property == Visual.IsVisibleProperty || change.Property == Visual.BoundsProperty)
                {
                    Place();
                }
            };

            // what is asked does not depend on whether the sign is there, so it never goes back and forth
            void Place()
            {
                var room = row.Bounds.Width - label.Bounds.X - (count.IsVisible ? count.DesiredSize.Width : 0);
                sign.IsVisible = !item.IsFolded && (row.Bounds.Width == 0 || WidthOf(label) <= room - sign.Size - sign.Margin.Left);
            }
        };

        void Explain()
        {
            if (!item.IsFolded && ToolTip.GetTip(item) is null)
            {
                ToolTip.SetTip(item, InBrowser);
            }
        }
    }

    /// <summary>The width of the whole text, also when there is less room.</summary>
    private static double WidthOf(TextBlock block)
    {
        using var layout = new TextLayout(block.Text, new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch), block.FontSize, null);
        return Math.Ceiling(layout.WidthIncludingTrailingWhitespace);
    }

    /// <summary>The small arrow out of a box; what it stands on says the words (<see cref="InBrowser"/>).</summary>
    public static MatIcon ExternalSign()
    {
        var sign = new MatIcon { Name = "External", Icon = "external", Size = 14, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        AutomationProperties.SetAccessibilityView(sign, AccessibilityView.Raw);
        return sign;
    }

    private static MatNavEntry EntryOf(NavEntry entry)
    {
        var count = entry.Badge?.Invoke();
        return new MatNavEntry(entry.Key, IconOf(entry.Icon, "apps"), entry.Label, entry.Key switch
        {
            NavKeys.Today => Shortcuts.Name("1"),
            NavKeys.Search => Shortcuts.Name("F"),
            _ => null,
        }, count, ToneOf(entry.BadgeTone))
        {
            BadgeName = count > 0 ? entry.BadgeName : null,
        };
    }
}
