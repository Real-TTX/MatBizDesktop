using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Purchasing;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Documents;

namespace MatBiz.Tests;

/// <summary>A file as it came in a form.</summary>
internal sealed record FakeUpload(string Name, string Hash, byte[] Content, string Body);

/// <summary>
/// <c>POST purchasing/invoices/import</c> as the server does it: a draft for each file it does not have (201), the one it made for the same bytes again (200, <c>alreadyThere</c>), a no at the field
/// <c>file</c> for what is no invoice. An answer below 500 is kept under its key and given again, also a no; the same key with other words is a mistake of the program.
/// </summary>
internal sealed class FakeImports
{
    public const string Path = "purchasing/invoices/import";

    private readonly Dictionary<string, (string Body, (HttpStatusCode, string?, string?) Answer)> _kept = [];

    /// <summary>What there is: the company, the bytes and the draft.</summary>
    public List<(Guid Company, string Hash, string Name, Guid Document)> Drafts { get; } = [];

    /// <summary>The keys the files came with, in their order.</summary>
    public List<string> Keys { get; } = [];

    /// <summary>Refuses each file whose name this says yes to (<c>type_mismatch</c>).</summary>
    public Func<string, bool> IsWrong { get; set; } = _ => false;

    /// <summary>Reads a form; null: it is none.</summary>
    public static async Task<FakeUpload?> ReadAsync(HttpContent? content, CancellationToken ct)
    {
        if (content is not MultipartFormDataContent form)
        {
            return null;
        }

        var part = form.Single();
        var disposition = part.Headers.ContentDisposition!;
        Assert.Equal("file", disposition.Name!.Trim('"'));
        var bytes = await part.ReadAsByteArrayAsync(ct);
        return new FakeUpload(disposition.FileNameStar ?? disposition.FileName!.Trim('"'), Hash(bytes), bytes, Hash(await form.ReadAsByteArrayAsync(ct)));
    }

    public (HttpStatusCode Status, string? Json, string? Code) Answer(Guid company, FakeUpload? upload, string key, bool isAllowed)
    {
        Assert.NotNull(upload);
        Keys.Add(key.Split(' ')[^1]);
        if (_kept.TryGetValue(key, out var kept))
        {
            return kept.Body == upload.Body ? kept.Answer : (HttpStatusCode.UnprocessableEntity, null, ApiCodes.IdempotencyMismatch);
        }

        var answer = Make(company, upload, isAllowed);
        _kept[key] = (upload.Body, answer);
        return answer;
    }

    private (HttpStatusCode, string?, string?) Make(Guid company, FakeUpload upload, bool isAllowed)
    {
        if (!isAllowed)
        {
            return (HttpStatusCode.Forbidden, null, ApiCodes.Forbidden);
        }

        if (upload.Content.Length == 0 || IsWrong(upload.Name))
        {
            return (HttpStatusCode.UnprocessableEntity, null, upload.Content.Length == 0 ? "empty" : "type_mismatch");
        }

        var known = Drafts.FindIndex(draft => draft.Company == company && draft.Hash == upload.Hash);
        if (known < 0)
        {
            Drafts.Add((company, upload.Hash, upload.Name, Guid.NewGuid()));
        }

        var document = SampleStock.PurchaseOrders()[0].Document with { Id = Drafts[known < 0 ? ^1 : known].Document, TypeId = PurchasingDocuments.Invoice, Number = null, State = "draft", Phase = DocumentPhase.Draft };
        return (known < 0 ? HttpStatusCode.Created : HttpStatusCode.OK, JsonSerializer.Serialize(new InvoiceImportDto(document, known >= 0, null, null), DocumentJson.Default.InvoiceImportDto), null);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
