using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>A few choices beside each other in the head of a page, one of them chosen (the periods of "Heute" and of the reports).</summary>
internal static class ChoiceRow
{
    public static ListBox Of<T>(string name, IEnumerable<T> choices, Func<T, string> nameOf)
    {
        var row = new ListBox
        {
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 }),
            ItemsSource = choices.Select(choice => new ListBoxItem { Content = nameOf(choice), Tag = choice, Margin = default }.Themed("MatChoiceRow")).ToList(),
        }.Themed("MatList");
        AutomationProperties.SetName(row, name);
        return row;
    }
}
