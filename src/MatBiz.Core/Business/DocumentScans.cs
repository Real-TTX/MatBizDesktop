using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Items;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Core.Business;

/// <summary>What a scan did to a document.</summary>
/// <param name="Document">The document as the server has it now.</param>
/// <param name="Line">The line of the item.</param>
/// <param name="Quantity">How many it has now.</param>
/// <param name="HasPrice">False: nobody has a price for it, and somebody has to enter one.</param>
public sealed record DocumentScan(DocumentDto Document, Guid Line, decimal Quantity, bool HasPrice);

/// <summary>
/// An item scanned into a document: a new line, or one more in the line it has already. It is what a person does on the page of a line, with the same rules and the same service
/// (<see cref="DocumentService.SaveDraftAsync"/>): the price follows the list as long as it is the one of the list, a price somebody typed or agreed stays, and without an answer about the price
/// nothing is saved.
/// </summary>
public static class DocumentScans
{
    /// <summary>Adds one of the item.</summary>
    /// <param name="document">The document as the page shows it, with nothing typed in it.</param>
    /// <param name="item">The item.</param>
    /// <param name="attempt">One for each scan: sent again after a lost answer it still is one piece.</param>
    /// <param name="ct">Ends the waiting.</param>
    /// <exception cref="ConflictException">Somebody changed the document meanwhile; nothing was added.</exception>
    /// <exception cref="BusinessException">It was not added.</exception>
    public static async Task<DocumentScan> AddAsync(DocumentDto document, ItemDto item, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(item);
        var type = DocumentKinds.Of(document.TypeId);
        WriteAccess.Demand(type.WriteRight, attempt);
        if (document.Phase != DocumentPhase.Draft)
        {
            throw new BusinessException(T("Der Beleg ist festgeschrieben.", "The document is final."));
        }

        if (document.Kind != DocumentKind.Regular)
        {
            throw new BusinessException(T("In diesen Beleg kommt nichts Neues.", "Nothing new goes into this document."));
        }

        if (item.Status == ItemStatus.Inactive)
        {
            throw new BusinessException(F("„{0}“ ist nicht aktiv.", "“{0}” is not active.", item.Name));
        }

        var input = DocumentService.InputOf(document);
        var before = input.Lines.FirstOrDefault(line => line.Kind == DocumentLineKind.Item && line.ItemId == item.Id && line.Quantity > 0);
        var line = type.IsPurchase ? await BoughtAsync(type.Type, input, before, item, ct).ConfigureAwait(false) : await SoldAsync(input, before, item, ct).ConfigureAwait(false);
        DocumentDto saved;
        try
        {
            saved = await DocumentService.SaveDraftAsync(type.Type, document.Id,
                input with { Lines = before is null ? [.. input.Lines, line] : [.. input.Lines.Select(known => known.Id == line.Id ? line : known)] }, document.Revision, attempt, ct).ConfigureAwait(false);
        }
        catch (BusinessException exception) when (exception is not ConflictException && attempt.State != AttemptState.Settled)
        {
            throw new BusinessException(T("Vielleicht ist er schon drin, sieh nach, bevor du noch einmal scannst.", "It may be in already, check before you scan again."));
        }

        return new DocumentScan(saved, line.Id!.Value, line.Quantity, before is not null || line.UnitPrice != 0);
    }

    private static async Task<DocumentLineInput> SoldAsync(DocumentInput input, DocumentLineInput? before, ItemDto item, CancellationToken ct)
    {
        if (before is not null && DocumentAnswers.IsAgreed(before, item.Id))
        {
            return before with { Quantity = before.Quantity + 1 };
        }

        var tiers = await ItemService.PricesAsync(item.Id, ct).ConfigureAwait(false);
        if (tiers.State is AnswerState.NotReached or AnswerState.Outdated)
        {
            throw new BusinessException(T("Der Server hat den Preis nicht genannt, scann noch einmal.", "The server did not say the price, scan again."));
        }

        decimal? Price(decimal quantity) => DocumentService.PriceFor(input, item, tiers.Value ?? [], quantity);
        return before is not null ? Raised(before, Price(before.Quantity), Price(before.Quantity + 1)) : new DocumentLineInput
        {
            Id = Guid.CreateVersion7(), Kind = DocumentLineKind.Item, ItemId = item.Id, ItemNumber = item.Number, Name = item.Name, Description = item.ShortDescription, Unit = ItemService.UnitWordOf(item),
            RateClass = item.RateClass, Quantity = 1, UnitPrice = Price(1) ?? 0,
        };
    }

    /// <summary>What the supplier takes, how many at least and its number for the item say the terms at the server.</summary>
    private static async Task<DocumentLineInput> BoughtAsync(string type, DocumentInput input, DocumentLineInput? before, ItemDto item, CancellationToken ct)
    {
        if (before is null)
        {
            var offer = await DocumentService.LineAsync(type, input, item.Id, 1, ct).ConfigureAwait(false);
            return offer with { Id = Guid.CreateVersion7() };
        }

        if (DocumentAnswers.IsAgreed(before, item.Id))
        {
            return before with { Quantity = before.Quantity + 1 };
        }

        var then = await DocumentService.LineAsync(type, input, item.Id, before.Quantity, ct).ConfigureAwait(false);
        var now = await DocumentService.LineAsync(type, input, item.Id, before.Quantity + 1, ct).ConfigureAwait(false);
        return Raised(before, then.UnitPrice, now.UnitPrice);
    }

    /// <summary>One more; its price goes on following the list when it was the one of the list for the quantity before.</summary>
    private static DocumentLineInput Raised(DocumentLineInput before, decimal? listThen, decimal? listNow) =>
        before with { Quantity = before.Quantity + 1, UnitPrice = listNow is { } price && price != 0 && before.UnitPrice == listThen ? price : before.UnitPrice };
}
