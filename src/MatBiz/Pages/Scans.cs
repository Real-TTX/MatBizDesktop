using Avalonia.Controls;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>A page that does something of its own with a scan. Every other list opens the item, every other form says that there is nothing to scan.</summary>
internal interface IScanTarget
{
    void TakeScan(string code);
}

/// <summary>What a scan means where a page has no meaning of its own for it, and the sentences all of them share.</summary>
internal static class Scans
{
    public static string NothingHere => T("Hier gibt es nichts zu scannen.", "There is nothing to scan here.");

    public static string Unknown(string code) => F("Kein Artikel mit dem Code {0}.", "No item with the code {0}.", code);

    /// <summary>
    /// Digits alone nobody types that fast, and letters an item has are a code. Any others are a word where a page has no use for scans; where goods are scanned they are a code nobody knows, and the page
    /// has to say so. Only over a remote connection, where everything typed during a stall arrives at once, they may be either.
    /// </summary>
    public static ScanMeaning MeaningOf(object page, string code) => !code.Any(char.IsLetter) || IsKnown(code) ? ScanMeaning.Code
        : page is not IScanTarget ? ScanMeaning.Word
        : RemoteSession.IsOne() ? ScanMeaning.Both : ScanMeaning.Code;

    /// <summary>An item has this code, or several do.</summary>
    public static bool IsKnown(string code)
    {
        try
        {
            return ItemService.FindByCode(code) is not null;
        }
        catch (BusinessException)
        {
            return true;
        }
    }

    /// <summary>The page of the item; what stands on the open page stays, "Zurück" leads to it.</summary>
    public static void Open(MainWindow window, object page, string code)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (page is FormPage and not ItemForm || window.Model.Find(ItemPages.Key) is null)
        {
            Tell(page, NothingHere, MatInfoSeverity.Info);
            return;
        }

        try
        {
            if (ItemService.FindByCode(code) is { } item)
            {
                Tell(page, null, MatInfoSeverity.Info);
                window.Show(ItemPages.Key, new ItemForm(item.Id));
            }
            else
            {
                Tell(page, Unknown(code), MatInfoSeverity.Warning);
            }
        }
        catch (BusinessException exception)
        {
            Tell(page, exception.Message, MatInfoSeverity.Warning);
        }
    }

    private static void Tell(object page, string? text, MatInfoSeverity severity)
    {
        var message = page switch
        {
            FormPage form => form.Page.Message,
            SearchPage search => search.Page.Message,
            DocumentListPage documents => documents.Page.Message,
            ContentControl { Content: MatPage frame } => frame.Message,
            _ => null,
        };
        if (text is null)
        {
            message?.Hide();
        }
        else if (message is not null)
        {
            message.Show(text, severity);
        }
        else if (page is TodayPage today)
        {
            today.Tell(text);
        }
    }
}

/// <summary>
/// The scans of one form, one after the other: a scanner is faster than the server. Each is one piece of its own, made for the company it was scanned in. The first one that fails ends the rest, so
/// nobody scans on and believes it is all there.
/// </summary>
/// <param name="take">Does it; false: it was not done, and the page says why.</param>
/// <param name="page">The page, for the codes nobody knows and for what was given up.</param>
internal sealed class ScanQueue(Func<ItemDto, WriteAttempt, Task<bool>> take, MatPage page)
{
    private readonly Queue<(string Code, WriteAttempt Attempt)> _waiting = [];

    public bool IsRunning { get; private set; }

    public async void Add(string code)
    {
        _waiting.Enqueue((code, new WriteAttempt()));
        if (IsRunning)
        {
            return;
        }

        IsRunning = true;
        List<string> unknown = [];
        var (left, hasFailed) = (0, false);
        try
        {
            while (_waiting.TryDequeue(out var scan))
            {
                ItemDto? item = null;
                try
                {
                    item = ItemService.FindByCode(scan.Code);
                }
                catch (BusinessException exception)
                {
                    unknown.Add(exception.Message);
                    continue;
                }

                if (item is null)
                {
                    unknown.Add(Scans.Unknown(scan.Code));
                }
                else if (!await take(item, scan.Attempt))
                {
                    (left, hasFailed) = (_waiting.Count, true);
                    _waiting.Clear();
                }
            }
        }
        finally
        {
            IsRunning = false;
        }

        if (left == 0 && unknown.Count == 0)
        {
            return; // the page has said all of it
        }

        // last, so the ones that worked don't cover it; why one of them failed stands on the page already and stays the first
        List<string> all = hasFailed && page.Message is { HasMessage: true, Text: { } why } ? [why] : [];
        all.AddRange(unknown.Distinct());
        if (left > 0)
        {
            all.Add(left == 1 ? T("1 weiterer Scan ist nicht drin.", "1 more scan is not in.") : F("{0} weitere Scans sind nicht drin.", "{0} more scans are not in.", left));
        }

        page.Message.Show(string.Join(' ', all), hasFailed ? MatInfoSeverity.Error : MatInfoSeverity.Warning);
    }
}
