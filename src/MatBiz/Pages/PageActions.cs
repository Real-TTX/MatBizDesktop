using Avalonia.Controls;
using MatDesktop;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// Runs what a person started on a page and says there how it ended: a <see cref="BusinessException"/> at its field or in the message line of the page, never in a crash or a notification. The
/// button that started it waits meanwhile and has the keyboard again afterwards.
/// </summary>
internal static class PageActions
{
    public static async Task<bool> RunAsync(MatPage page, Func<Task> action, string? success = null, MatFormFields? fields = null, Button? button = null)
    {
        fields?.Clear();
        page.Message.Hide();
        var focus = button?.FocusWithin();
        if (button is not null)
        {
            button.IsEnabled = false;
        }

        try
        {
            await action();
            if (success is not null)
            {
                page.Message.Show(success, MatInfoSeverity.Success);
            }

            return true;
        }
        catch (BusinessException exception)
        {
            if (fields?.ShowError(exception.Field, exception.Message) != true)
            {
                page.Message.Show(exception.Message, MatInfoSeverity.Error);
            }

            return false;
        }
        finally
        {
            if (button is not null)
            {
                button.IsEnabled = true;
                Ui.GiveFocusBack(button, focus);
            }
        }
    }
}
