using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;
using MatBiz.Controls;

namespace MatBiz.Pages;

/// <summary>What MatBiz shows first: no server is connected yet (D-02 brings the connection, D-04 the page „Heute“).</summary>
public sealed class StartPage : UserControl
{
    public StartPage()
    {
        var tile = Ui.IconTile("server", size: 56, iconSize: 28);
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        var sentence = Ui.Text(T("Noch kein Server verbunden.", "No server connected yet."), size: MatTokens.Type.FsLg);
        sentence.HorizontalAlignment = HorizontalAlignment.Center;
        Content = new PageFrame(T("Start", "Home"))
        {
            Body = new StackPanel
            {
                Spacing = 16,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { tile, sentence },
            },
        };
    }
}
