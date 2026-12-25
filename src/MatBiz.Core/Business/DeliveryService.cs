using System.Text.Json;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Sales;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Core.Business;

/// <summary>
/// The delivery notes. They stand in the lists of the documents (<see cref="DocumentKinds.Delivery"/>), and what one holds is a record of its own at the server: goods and an address, no price, no tax
/// and no customer that could be another one. Each comes from an order and never from nothing; when it is issued, the goods leave the stock.
/// </summary>
public static class DeliveryService
{
    public const string WriteRight = "sales.deliveries.write";

    private static string FullType => DocumentKinds.Of(DocumentKinds.Delivery).FullType;

    /// <summary>The kinds, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds() => DocumentKinds.Register(new DocumentTypeInfo
    {
        Type = DocumentKinds.Delivery, Path = "sales/deliveries", MenuKey = DocumentKinds.DeliveriesKey, Icon = "route", Rights = "sales.deliveries", HasPrices = false,
        Name = () => T("Lieferschein", "Delivery note"), Plural = () => T("Lieferscheine", "Delivery notes"), SearchPrompt = () => T("Lieferscheine suchen", "Search delivery notes"),
        States = () =>
        [
            new(DeliveryStates.Draft, T("Entwurf", "Draft"), DocumentTone.Neutral, "edit"),
            new(DeliveryStates.Issued, T("Ausgestellt", "Issued"), DocumentTone.Success, "lock"),
            new(DeliveryStates.Cancelled, T("Storniert", "Cancelled"), DocumentTone.Danger, "x-circle"),
        ],
        IssueAction = DeliveryActions.Issue, CanBeSent = true,
    }, DocumentJson.Default.DeliveryDto, delivery => delivery.Number ?? "", RowOf);

    /// <summary>The whole delivery note, as it was when somebody opened it here last; null: nobody did (<see cref="FreshAsync"/>).</summary>
    public static DeliveryDto? Find(Guid id) => Cache.Find<DeliveryDto>(id);

    /// <summary>The delivery note as the server has it now.</summary>
    public static async Task<ServerAnswer<DeliveryDto>> FreshAsync(Guid id, CancellationToken ct = default)
    {
        var run = SyncService.Open;
        var answer = await ShellService.AskAsync($"sales/deliveries/{id:D}", DocumentJson.Default.DeliveryDto, ct).ConfigureAwait(false);
        if (answer is { State: AnswerState.Here, Value: { } delivery } && !(Find(id) is { } here && here.Revision >= delivery.Revision && Cache.IsSame(here, delivery)))
        {
            run?.Take(CacheKinds.One<DeliveryDto>(FullType), id, JsonSerializer.SerializeToElement(delivery, DocumentJson.Default.DeliveryDto));
        }

        return answer;
    }

    /// <summary>What a person can change of a draft, as the server wants it back.</summary>
    public static DeliveryInput InputOf(DeliveryDto delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        return new DeliveryInput
        {
            DocumentDate = delivery.DocumentDate, DeliveryDate = delivery.DeliveryDate, ShippingAddress = delivery.ShippingAddress, ShippingMethod = delivery.ShippingMethod, TrackingNumber = delivery.TrackingNumber,
            Packages = delivery.Packages, Weight = delivery.Weight, Reference = delivery.Reference, Subject = delivery.Subject, IntroText = delivery.IntroText, ClosingText = delivery.ClosingText, Language = delivery.Language,
        };
    }

    /// <summary>Makes a delivery note of an order, of everything that is still to be delivered or of <paramref name="lines"/>. It is a draft.</summary>
    public static async Task<DeliveryDto> CreateAsync(Guid order, IReadOnlyList<SuccessorLineInput>? lines, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        return await Records.CreateAtAsync<DeliveryDto>($"sales/orders/{order:D}/deliveries", RecordInput.Of(new OrderToDeliveryInput(lines), DocumentJson.Default.OrderToDeliveryInput), attempt, FullType, ct).ConfigureAwait(false);
    }

    /// <summary>Saves a draft. Without <see cref="DeliveryInput.Lines"/> its lines stay as they are.</summary>
    public static async Task<DeliveryDto> SaveAsync(Guid id, DeliveryInput input, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        DemandDraft(id, attempt);
        if (input.Packages < 0)
        {
            throw new BusinessException(T("Weniger als 0 Pakete gibt es nicht.", "There can’t be less than 0 parcels."), "packages");
        }

        if (input.Weight < 0)
        {
            throw new BusinessException(T("Das Gewicht darf nicht negativ sein.", "The weight must not be negative."), "weight");
        }

        return await Records.SaveAsync<DeliveryDto>(id, RecordInput.Of(input, DocumentJson.Default.DeliveryInput), revision, attempt, FullType, ct).ConfigureAwait(false);
    }

    /// <summary>Deletes a draft. Null: it is gone.</summary>
    public static async Task<DeliveryDto?> DeleteAsync(Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        DemandDraft(id, attempt);
        return await Records.DeleteAsync<DeliveryDto>(id, revision, attempt, FullType, ct).ConfigureAwait(false);
    }

    /// <summary>Runs an action the server offers for it (<see cref="DeliveryDto.Actions"/>): issue it, or cancel it with a reason.</summary>
    public static async Task<DeliveryDto> RunAsync(Guid id, string action, string? reason, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(DocumentKinds.Of(DocumentKinds.Delivery).ReadRight, attempt); // the server only offers what the person may do
        if (action == DeliveryActions.Cancel && string.IsNullOrWhiteSpace(reason))
        {
            throw new BusinessException(T("Schreib dazu, warum.", "Say why."), "reason");
        }

        return await Records.ActionAsync<DeliveryDto>(id, action, attempt, RecordInput.Of(new DocumentActionInput(revision, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()), DocumentJson.Default.DocumentActionInput),
            FullType, ct).ConfigureAwait(false);
    }

    /// <summary>The row of a delivery note as the list of the server would have it.</summary>
    private static (InvoiceListItem Row, long Revision)? RowOf(DeliveryDto delivery, InvoiceListItem? before) => before is not null && before.Revision >= delivery.Revision ? null
        : (new InvoiceListItem
        {
            Id = delivery.Id, TypeId = DocumentKinds.Delivery, Phase = delivery.Phase, State = delivery.State, Number = delivery.Number, DocumentDate = delivery.DocumentDate, ContactId = delivery.ContactId,
            ContactName = delivery.ContactName, Subject = delivery.Subject, PartnerNumber = before?.PartnerNumber, Currency = before?.Currency ?? "EUR", LastSentDate = before?.LastSentDate, Revision = delivery.Revision,
            Updated = delivery.Updated,
        }, delivery.Revision);

    private static void DemandDraft(Guid id, WriteAttempt attempt)
    {
        WriteAccess.Demand(WriteRight, attempt);
        if (Find(id) is { Phase: not DocumentPhase.Draft })
        {
            throw new BusinessException(T("Dieser Beleg ist festgeschrieben und lässt sich nicht mehr ändern.", "This document is final and can’t be changed any more."));
        }
    }
}
