using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;

namespace MatBiz.Controls;

/// <summary>
/// The middle of the title bar: the company MatBiz works in, with the state of the connection as a dot (green: the server answered, grey: not yet, red: not signed in any more). With several
/// companies a click lists them; with one it leads to the connection. Without a connection it says "Server verbinden".
/// </summary>
public sealed class CompanySwitch : UserControl
{
    private readonly Ellipse _dot = new() { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly MatIcon _plug = new() { Icon = "plug", Size = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _name = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly MatIcon _arrow = new() { Icon = "chevron-down", Size = 14, VerticalAlignment = VerticalAlignment.Center };

    public CompanySwitch()
    {
        _name.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _arrow.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        _plug.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        Button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _plug, _dot, _name, _arrow } },
        }.Themed("MatButton.Ghost");
        Button.Click += (_, _) => OnClick();
        Content = Button;
        Ui.WhileShown(this, Subscribe, Unsubscribe, Load);
    }

    internal Button Button { get; }

    /// <summary>The company or "Server verbinden", as it stands there.</summary>
    internal string Text => _name.Text ?? "";

    internal bool HasArrow => _arrow.IsVisible;

    /// <summary>The key of the colour of the dot; null while there is none.</summary>
    internal string? DotColour { get; private set; }

    /// <summary>The companies to choose from, while they are listed.</summary>
    internal MenuFlyout? Menu { get; private set; }

    private void Subscribe()
    {
        ConnectionService.Changed += OnChanged;
        Session.Changed += OnChanged;
    }

    private void Unsubscribe()
    {
        ConnectionService.Changed -= OnChanged;
        Session.Changed -= OnChanged;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Load);

    private void Load()
    {
        var connection = ConnectionService.Current;
        var me = Session.Me;
        DotColour = connection switch
        {
            null => null,
            { State: not ConnectionState.Connected } => "Mat.Danger",
            _ => me is null ? "Mat.TextFaint" : "Mat.Success",
        };
        if (DotColour is { } colour)
        {
            _dot.Use(Shape.FillProperty, colour);
        }

        _dot.IsVisible = connection is not null;
        _plug.IsVisible = connection is null;
        _arrow.IsVisible = me is { Companies.Count: > 1 };
        _name.Text = connection is null
            ? T("Server verbinden", "Connect a server")
            : me?.Company?.Name ?? (connection.CompanyName.Length > 0 ? connection.CompanyName : connection.Host);

        // never the colour alone: the state in words
        var state = connection is null
            ? null
            : connection.State == ConnectionState.Connected && me is null
                ? F("{0} hat noch nicht geantwortet.", "{0} has not answered yet.", connection.Host)
                : ConnectionViews.Sentence(connection);
        ToolTip.SetTip(Button, state);
        AutomationProperties.SetName(Button, _name.Text);
        AutomationProperties.SetHelpText(Button, state);
    }

    private void OnClick()
    {
        if (ConnectionService.Current is not { } connection)
        {
            Ui.MainOf(this)?.ShowConnection(null);
        }
        else if (Session.Me is { Companies.Count: > 1 } me)
        {
            ShowCompanies(me.Companies, me.Company?.Id);
        }
        else
        {
            Ui.MainOf(this)?.ShowConnection(connection.Id);
        }
    }

    private void ShowCompanies(IEnumerable<Contracts.Client.MeCompanyChoiceDto> companies, Guid? current)
    {
        Menu = new MenuFlyout { Placement = PlacementMode.Bottom };
        foreach (var company in companies.OrderBy(company => company.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            // the icon only marks the one of now, the others keep its room
            var item = new MenuItem { Header = company.Name, Icon = new MatIcon { Icon = "check", Size = 16, Opacity = company.Id == current ? 1 : 0 } };
            if (company.Id == current)
            {
                AutomationProperties.SetHelpText(item, T("Gewählt", "Chosen"));
            }

            item.Click += (_, _) => ChooseAsync(company.Id);
            Menu.Items.Add(item);
        }

        Menu.Closed += (_, _) => Menu = null;
        Menu.ShowAt(Button);
    }

    private async void ChooseAsync(Guid company)
    {
        try
        {
            await ConnectionService.ChooseCompanyAsync(company);
        }
        catch (BusinessException exception)
        {
            await ConfirmDialog.ShowMessageAsync(Ui.WindowOf(this), T("Die Firma wurde nicht gewechselt", "The company was not changed"), exception.Message);
        }
    }
}
