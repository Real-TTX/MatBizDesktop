using MatBiz.Contracts.Contacts;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>How a list of contacts is ordered.</summary>
public enum ContactOrder
{
    Name = 0,
    Number = 1,
    City = 2,
}

/// <summary>Which contacts a list shows; null: all of them.</summary>
public sealed record ContactFilter(string Search = "", ContactKind? Kind = null, ContactRole? Role = null, ContactOrder Order = ContactOrder.Name);

/// <summary>
/// The contacts of the open company: customers, suppliers and the people in their firms. Read from the cache, saved at the server (<see cref="Records"/>). Addresses, people and notes have paths of
/// their own there: they are read online and saved at once.
/// </summary>
public static class ContactService
{
    /// <summary>The kind, as the server calls it.</summary>
    public const string Type = "contacts.contact";

    public const string ReadRight = "contacts.read";
    public const string WriteRight = "contacts.write";
    public const string DeleteRight = "contacts.delete";

    public const string SalutationList = "contacts.salutation";
    public const string GroupList = "contacts.group";

    private const string Addresses = "addresses";
    private const string Persons = "persons";
    private const string Notes = "notes";

    /// <summary>The kind of the module, before <see cref="SyncService.Start"/>.</summary>
    public static void RegisterKinds() => CacheKinds.Register("contacts", Type, new RecordPaths("contacts"), ContactJson.Default.ContactDto, contact => contact.Name,
        contact => string.Join('\n', contact.Number, contact.Addition, contact.City, contact.Email, contact.Phone, contact.Mobile, contact.VatId, string.Join('\n', contact.Tags ?? [])));

    // ---------------------------------------------------------------------------------------------------------------- reading

    /// <summary>The contacts of a list, in its order.</summary>
    public static IReadOnlyList<ContactDto> List(ContactFilter? filter = null)
    {
        var wanted = filter ?? new ContactFilter();
        return [.. Arrange(Cache.All<ContactDto>().Where(contact => Matches(contact, wanted.Search)), wanted)];
    }

    /// <summary>The choices and the order of a list, without its search.</summary>
    public static IEnumerable<ContactDto> Arrange(IEnumerable<ContactDto> contacts, ContactFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var names = StringComparer.CurrentCultureIgnoreCase;
        var chosen = contacts.Where(contact => (filter.Kind is not { } kind || contact.Kind == kind) && (filter.Role is not { } role || HasRole(contact, role)));
        return filter.Order switch
        {
            ContactOrder.Number => chosen.OrderBy(contact => contact.Number, StringComparer.OrdinalIgnoreCase).ThenBy(contact => contact.Name, names),
            ContactOrder.City => chosen.OrderBy(contact => string.IsNullOrWhiteSpace(contact.City)).ThenBy(contact => contact.City, names).ThenBy(contact => contact.Name, names),
            _ => chosen.OrderBy(contact => contact.Name, names).ThenBy(contact => contact.Number, StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>Every word of a search stands in the contact, without regard to case and accents.</summary>
    public static bool Matches(ContactDto contact, string search)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return SearchWords.Match(search, contact.Name, contact.Number, contact.Addition, contact.City, contact.Email, contact.Phone, contact.Mobile);
    }

    public static ContactDto? Find(Guid id) => Cache.Find<ContactDto>(id);

    /// <summary>What stands below the name in a list: the company of a person, the first person of a company, or its addition.</summary>
    public static string? LineBelow(ContactDto contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return contact.Kind == ContactKind.Person
            ? contact.ParentId is { } parent ? Find(parent)?.Name : contact.Addition
            : PersonsOf(contact.Id).FirstOrDefault()?.Name ?? contact.Addition;
    }

    /// <summary>The people whose company this is, as far as the contacts say so themselves; the server knows more about them (<see cref="PersonsAsync"/>).</summary>
    public static IReadOnlyList<ContactDto> PersonsOf(Guid company) =>
        [.. Cache.All<ContactDto>().Where(contact => contact.Kind == ContactKind.Person && contact.ParentId == company).OrderBy(contact => contact.Name, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The address of the server's page of a contact.</summary>
    public static string? WebUrlOf(Guid id) => ShellService.WebUrlOf(Type, id);

    // ---------------------------------------------------------------------------------------------------------------- a contact

    /// <summary>What an empty form starts with.</summary>
    public static ContactInput New(ContactKind kind) => new() { Kind = kind, IsCustomer = true, IsBusiness = kind == ContactKind.Company, Country = Session.Company?.Country };

    /// <summary>A contact as the server wants it back: with everything it holds, also what no form here shows. What is left out would be cleared.</summary>
    public static ContactInput InputOf(ContactDto contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return new ContactInput
        {
            Number = contact.Number, Kind = contact.Kind, Status = contact.Status, IsCustomer = contact.IsCustomer, IsSupplier = contact.IsSupplier,
            Name = contact.Name, Addition = contact.Addition, Salutation = contact.Salutation, Title = contact.Title, FirstName = contact.FirstName, LastName = contact.LastName,
            Email = contact.Email, Phone = contact.Phone, Mobile = contact.Mobile, Website = contact.Website,
            Street = contact.Street, PostalCode = contact.PostalCode, City = contact.City, Country = contact.Country, Language = contact.Language,
            IsBusiness = contact.IsBusiness, VatId = contact.VatId, TaxNumber = contact.TaxNumber, BuyerReference = contact.BuyerReference, InvoiceEmail = contact.InvoiceEmail,
            Iban = contact.Iban, Bic = contact.Bic, PaymentTermDays = contact.PaymentTermDays, TaxCase = contact.TaxCase, PriceGroup = contact.PriceGroup,
            Industry = contact.Industry, Group = contact.Group, Source = contact.Source, ParentId = contact.ParentId, Tags = contact.Tags, Remarks = contact.Remarks,
            CustomFields = contact.CustomFields,
        };
    }

    /// <summary>What obviously stands in the way; everything else the server says.</summary>
    public static IReadOnlyList<FieldProblem> ProblemsOf(ContactInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var problems = new List<FieldProblem>();
        if (input.Kind == ContactKind.Company && string.IsNullOrWhiteSpace(input.Name))
        {
            problems.Add(new FieldProblem("name", T("Gib einen Namen ein.", "Enter a name.")));
        }

        if (input.Kind == ContactKind.Person && string.IsNullOrWhiteSpace(input.LastName))
        {
            problems.Add(new FieldProblem("lastName", T("Gib einen Nachnamen ein.", "Enter a last name.")));
        }

        foreach (var (field, address) in new[] { ("email", input.Email), ("invoiceEmail", input.InvoiceEmail) })
        {
            if (!string.IsNullOrWhiteSpace(address) && !LooksLikeEmail(address.Trim()))
            {
                problems.Add(new FieldProblem(field, T("Das ist keine E-Mail-Adresse.", "This is not an e-mail address.")));
            }
        }

        return problems;
    }

    /// <summary>Saves a contact; without an <paramref name="id"/> a new one, whose number the server gives.</summary>
    /// <param name="id">The contact; null: a new one.</param>
    /// <param name="input">Everything of it (<see cref="InputOf"/>).</param>
    /// <param name="revision">The state the form was filled with; of no meaning for a new one.</param>
    /// <param name="attempt">The form's.</param>
    /// <param name="ct">Ends the waiting.</param>
    public static async Task<ContactDto> SaveAsync(Guid? id, ContactInput input, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        FieldProblem.Demand(ProblemsOf(input));
        var words = RecordInput.Of(input, ContactJson.Default.ContactInput);
        return id is { } known
            ? await Records.SaveAsync<ContactDto>(known, words, revision, attempt, ct: ct).ConfigureAwait(false)
            : await Records.CreateAsync<ContactDto>(words, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Deletes a contact. Null: it is gone. A contact: documents name it, so the server locked it instead.</summary>
    public static async Task<ContactDto?> DeleteAsync(Guid id, long revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(DeleteRight, attempt);
        return await Records.DeleteAsync<ContactDto>(id, revision, attempt, ct: ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------------------------------------------------------- its addresses, people and notes

    public static Task<ServerAnswer<List<AddressDto>>> AddressesAsync(Guid id, CancellationToken ct = default) =>
        ShellService.AskAsync($"contacts/{id:D}/{Addresses}", ContactJson.Default.ListAddressDto, ct);

    /// <summary>Saves an address; without an <paramref name="addressId"/> a new one. <paramref name="revision"/> is the one the form was filled with.</summary>
    public static async Task SaveAddressAsync(Guid id, Guid? addressId, AddressInput input, long? revision, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(WriteRight, attempt);
        if (string.IsNullOrWhiteSpace(input.City))
        {
            throw new BusinessException(T("Gib einen Ort ein.", "Enter a city."), "city");
        }

        await Records.SavePartAsync<ContactDto>(id, Addresses, addressId, RecordInput.Of(input, ContactJson.Default.AddressInput), revision, attempt, ct: ct).ConfigureAwait(false);
    }

    public static async Task RemoveAddressAsync(Guid id, Guid addressId, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        await Records.DeletePartAsync<ContactDto>(id, Addresses, addressId, null, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>The people of a company.</summary>
    public static Task<ServerAnswer<List<ContactLinkDto>>> PersonsAsync(Guid id, CancellationToken ct = default) =>
        ShellService.AskAsync($"contacts/{id:D}/{Persons}", ContactJson.Default.ListContactLinkDto, ct);

    /// <summary>Puts a person, a contact of its own, into a company, or changes what it does there.</summary>
    public static async Task SavePersonAsync(Guid id, LinkInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(WriteRight, attempt);
        if (input.PersonId == Guid.Empty)
        {
            throw new BusinessException(T("Wähle eine Person.", "Choose a person."), "personId");
        }

        await Records.SavePartAsync<ContactDto>(id, Persons, null, RecordInput.Of(input with { CompanyId = id }, ContactJson.Default.LinkInput), null, attempt, ct: ct).ConfigureAwait(false);
    }

    /// <summary>Takes a person out of a company; the contact of the person stays.</summary>
    public static async Task RemovePersonAsync(Guid id, Guid personId, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        await Records.DeletePartAsync<ContactDto>(id, Persons, personId, null, attempt, ct: ct).ConfigureAwait(false);
    }

    public static Task<ServerAnswer<List<NoteDto>>> NotesAsync(Guid id, CancellationToken ct = default) =>
        ShellService.AskAsync($"contacts/{id:D}/{Notes}", ContactJson.Default.ListNoteDto, ct);

    public static async Task AddNoteAsync(Guid id, NoteInput input, WriteAttempt attempt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        WriteAccess.Demand(WriteRight, attempt);
        if (string.IsNullOrWhiteSpace(input.Text))
        {
            throw new BusinessException(T("Schreib etwas in die Notiz.", "Write something in the note."), "text");
        }

        await Records.SavePartAsync<ContactDto>(id, Notes, null, RecordInput.Of(input, ContactJson.Default.NoteInput), null, attempt, ct: ct).ConfigureAwait(false);
    }

    public static async Task RemoveNoteAsync(Guid id, Guid noteId, WriteAttempt attempt, CancellationToken ct = default)
    {
        WriteAccess.Demand(WriteRight, attempt);
        await Records.DeletePartAsync<ContactDto>(id, Notes, noteId, null, attempt, ct: ct).ConfigureAwait(false);
    }

    private static bool HasRole(ContactDto contact, ContactRole role) => role == ContactRole.Supplier ? contact.IsSupplier : contact.IsCustomer;

    /// <summary>One @ with something before and behind it. The server knows more; a stricter rule here would refuse what it takes.</summary>
    private static bool LooksLikeEmail(string text) => !text.Any(char.IsWhiteSpace) && text.Split('@') is [{ Length: > 0 }, { Length: > 0 }];
}
