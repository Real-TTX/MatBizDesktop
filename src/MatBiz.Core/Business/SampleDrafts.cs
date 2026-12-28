using System.Text.Json;
using MatBiz.Contracts.Documents;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Domain.Documents;

namespace MatBiz.Core.Business;

/// <summary>The drafts that wait in the sample company, one in every state (the pictures and the tests of the pages).</summary>
internal static partial class SampleCompany
{
    /// <summary>The order in conflict: somebody else changed it at the server.</summary>
    public const int ConflictOrder = 296;

    /// <summary>The quote that was written without the server.</summary>
    public const int WaitingQuote = 1901;

    /// <summary>The entry of <see cref="ConflictOrder"/>.</summary>
    public static Guid ConflictEntry { get; } = IdOf(1911);

    public static IReadOnlyList<OutboxEntry> WaitingDrafts()
    {
        static OutboxEntry Entry(int id, string type, Guid record, DocumentInput input, OutboxState state, int minutesAgo, long revision = 0) => new()
        {
            Id = IdOf(id), Module = DocumentKinds.Of(type).Module, Kind = type, RecordId = record, Operation = revision == 0 ? OutboxOperation.Create : OutboxOperation.Update, BaseRevision = revision,
            Json = RecordInput.Body(RecordInput.Of(input, DocumentJson.Default.DocumentInput), record, revision == 0 ? null : revision), CreatedAt = AppClock.UtcNow.AddMinutes(-minutesAgo),
            ChangedAt = AppClock.UtcNow.AddMinutes(-minutesAgo), State = state, Attempts = state == OutboxState.Pending ? 0 : 1,
        };
        static DocumentLineInput Line(string name, decimal quantity, string unit, decimal price) => new() { Id = Guid.CreateVersion7(), Name = name, Quantity = quantity, Unit = unit, UnitPrice = price, RateClass = Domain.Tax.TaxRateClasses.Standard };

        var piece = T("Stück", "piece");
        var theirs = Documents().Single(known => known.Document.Id == IdOf(ConflictOrder)).Document;
        var mine = DocumentService.InputOf(theirs) with { Subject = T("Absorber für Kabine und Flur", "Absorbers for the booth and the hall"), Reference = "NL-2026-77" };
        mine = mine with { Lines = [.. mine.Lines.Select(line => line with { Quantity = 18 }), Line(T("Montageset", "Mounting set"), 18, piece, 4.90m)] };
        return
        [
            Entry(1911, DocumentKinds.Order, theirs.Id, mine, OutboxState.Conflict, 68, theirs.Revision) with { ServerJson = JsonSerializer.Serialize(theirs, DocumentJson.Default.DocumentDto) },
            Entry(1912, DocumentKinds.Invoice, IdOf(1902), For(12, "Café Elbblick") with { Subject = T("Wartung der Anlage", "Service of the system"), Lines = [Line(T("Wartung", "Service"), 3, T("Stunde", "hour"), 95)] }, OutboxState.Refused, 55)
                with { Error = T("Dieser Kontakt ist gesperrt.", "This contact is locked."), Field = "ContactId" },
            Entry(1913, DocumentKinds.Quote, IdOf(1903), For(15, "Praxis Dr. Albers") with { Subject = T("Gegensprechanlage, zweite Tür", "Intercom, second door"), Lines = [Line(T("Gegensprechanlage GS-4", "Intercom GS-4"), 1, piece, 1250)] }, OutboxState.Sent, 31),
            Entry(1914, DocumentKinds.Quote, IdOf(WaitingQuote), For(Nordlicht, "Studio Nordlicht") with
            {
                Subject = T("Lautsprecher für den Schneideraum", "Speakers for the editing room"), ValidUntil = DocumentDay.AddDays(14),
                Lines = [Line(T("Regallautsprecher RL-3", "Bookshelf speaker RL-3"), 2, piece, 289), Line(T("Lautsprecherkabel 2×2,5 mm²", "Speaker cable 2×2.5 mm²"), 1, T("Rolle", "roll"), 83.19m)],
            }, OutboxState.Pending, 6),
        ];
    }
}
