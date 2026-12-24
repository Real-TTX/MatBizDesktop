using Avalonia.Controls;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Models;

namespace MatBiz.Pages;

/// <summary>
/// Runs what a person started on a page and says there how it ended: a <see cref="BusinessException"/> at its field or in the message line of the page, never in a crash or a notification. The
/// button that started it waits meanwhile and has the keyboard again afterwards. A <see cref="ConflictException"/> goes to the bar with "Neu laden" where the page has one.
/// </summary>
internal static class PageActions
{
    /// <param name="page">The page: its message line says what belongs to no field.</param>
    /// <param name="action">The work.</param>
    /// <param name="success">What the page says when it is done; null: nothing.</param>
    /// <param name="fields">The fields of a form: an error goes to the one it names, whose tab comes forward.</param>
    /// <param name="button">The button that was pressed.</param>
    /// <param name="conflict">The bar for a record that somebody else changed meanwhile.</param>
    /// <param name="reload">What its "Neu laden" does; the exception has the record of now.</param>
    public static async Task<bool> RunAsync(MatPage page, Func<Task> action, string? success = null, MatFormFields? fields = null, Button? button = null, ConflictBar? conflict = null,
        Func<ConflictException, Task>? reload = null)
    {
        fields?.Clear();
        page.Message.Hide();
        conflict?.Hide();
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
        catch (ConflictException exception) when (conflict is not null && reload is not null)
        {
            conflict.Show(exception.Message, () => reload(exception));
            return false;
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
