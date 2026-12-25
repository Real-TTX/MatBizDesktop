using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Domain.Items;
using ContactInput = MatBiz.Contracts.Contacts.ContactInput;

namespace MatBiz.Tests;

/// <summary>An answer of a module; a code instead of a record is a problem.</summary>
internal sealed record FakeAnswer(HttpStatusCode Status, JsonNode? Answer = null, string? Code = null, string? Field = null)
{
    public static FakeAnswer NotFound { get; } = new(HttpStatusCode.NotFound, null, ApiCodes.NotFound);

    public static FakeAnswer Done { get; } = new(HttpStatusCode.NoContent);

    public static FakeAnswer Refused(string code, string? field = null) => new(HttpStatusCode.UnprocessableEntity, null, code, field);
}

/// <summary>
/// The contacts and items of one company of <see cref="FakeMatBiz"/> with what lies below them, by the rules of <c>/api/apps/v1/contacts</c> and <c>/items</c> of the server as far as the program
/// meets them. They stand in the same stream as the notes. There are none at the beginning: a test adds what it needs, or the ones of the sample company (<see cref="AddSample"/>).
/// </summary>
internal sealed class FakeModules
{
    private readonly Lock _gate;
    private readonly FakeTable<ContactDto> _contacts;
    private readonly FakeTable<ItemDto> _items;
    private readonly Dictionary<Guid, List<AddressDto>> _addresses = [];
    private readonly Dictionary<Guid, List<ContactLinkDto>> _persons = [];
    private readonly Dictionary<Guid, List<Contracts.Contacts.NoteDto>> _notes = [];
    private readonly Dictionary<Guid, List<ItemPriceDto>> _prices = [];

    public FakeModules(Lock gate, FakeNotes stream)
    {
        _gate = gate;
        Documents = new FakeDocuments(gate, stream, this);
        Stock = new FakeStock(stream, this);
        _contacts = new FakeTable<ContactDto>(stream, ContactService.Type, ContactJson.Default.ContactDto, contact => contact.Revision);
        _items = new FakeTable<ItemDto>(stream, ItemService.Type, ItemJson.Default.ItemDto, item => item.Revision) { Seen = item => SeesPurchasePrices && NewItem.UsesPurchasePrices ? item : item with { PurchasePrice = null, Margin = null } };
    }

    /// <summary>The quotes, orders, invoices and credit notes.</summary>
    public FakeDocuments Documents { get; }

    /// <summary>The stock, the receipts and the delivery notes.</summary>
    public FakeStock Stock { get; }

    /// <summary>False: the person has no right to the purchase prices, no answer has them.</summary>
    public bool SeesPurchasePrices { get; set; } = true;

    /// <summary>What the company set for new items (<c>items/defaults</c>).</summary>
    public ItemDefaultsDto NewItem { get; set; } = SampleCompany.Lookups().NewItem!;

    /// <summary>What the company set for new contacts (<c>contacts/defaults</c>).</summary>
    public ContactDefaultsDto NewContact { get; set; } = SampleCompany.Lookups().NewContact!;

    /// <summary>The contacts a document names: deleting one locks it.</summary>
    public HashSet<Guid> Named { get; } = [];

    /// <summary>The first picture of an item.</summary>
    public Dictionary<Guid, byte[]> Pictures { get; } = [];

    public IReadOnlyList<ContactDto> Contacts => Locked(() => _contacts.All);

    public IReadOnlyList<ItemDto> Items => Locked(() => _items.All);

    /// <summary>The paths of the modules; the categories are an answer of the sample company.</summary>
    public static bool Has(string path) => FakeStock.IsPath(path) || FakeDocuments.IsPath(path) || path.Split('/') is ["contacts", ..] or ["items"] or ["items", not "categories", ..];

    /// <summary>The contacts and items of the sample company, with everything below them.</summary>
    public void AddSample() => Locked(() =>
    {
        foreach (var contact in SampleCompany.Contacts())
        {
            _contacts.Store(contact.Id, contact);
            _addresses[contact.Id] = SampleCompany.Addresses(contact.Id);
            _persons[contact.Id] = SampleCompany.Persons(contact.Id);
            _notes[contact.Id] = SampleCompany.Notes(contact.Id);
        }

        foreach (var item in SampleCompany.Items())
        {
            _items.Store(item.Id, item);
            _prices[item.Id] = SampleCompany.Prices(item.Id);
        }

        return true;
    });

    /// <summary>The stock of the sample company with its purchases and delivery notes; the items and the orders are there before.</summary>
    public void AddStock() => Locked(() =>
    {
        Stock.AddSample();
        return true;
    });

    /// <summary>Somebody else does something in the stock, or it is another one from the beginning.</summary>
    public void ChangeStock(Action<FakeStock> change) => Locked(() =>
    {
        change(Stock);
        return true;
    });

    /// <summary>Somebody else adds or changes a contact.</summary>
    public ContactDto Store(ContactDto contact) => Locked(() => _contacts.Store(contact.Id, contact with { Revision = (_contacts.Find(contact.Id)?.Revision ?? 0) + 1 }));

    /// <summary>Somebody else adds or changes an item.</summary>
    public ItemDto Store(ItemDto item) => Locked(() => _items.Store(item.Id, item with { Revision = (_items.Find(item.Id)?.Revision ?? 0) + 1 }));

    /// <summary>A record is another one without a new revision: a right or a setting shows more of it. The stream does not say so.</summary>
    public void Rewrite(ItemDto item) => Locked(() => _items.Replace(item.Id, item));

    /// <summary>The people of a company.</summary>
    public List<ContactLinkDto> PersonsOf(Guid contact) => Locked(() => PartsOf(_persons, contact).ToList());

    /// <summary>The notes of a contact.</summary>
    public List<Contracts.Contacts.NoteDto> NotesOf(Guid contact) => Locked(() => PartsOf(_notes, contact).ToList());

    /// <summary>The addresses of a contact.</summary>
    public List<AddressDto> AddressesOf(Guid contact) => Locked(() => PartsOf(_addresses, contact).ToList());

    /// <summary>The prices of an item.</summary>
    public List<ItemPriceDto> PricesOf(Guid item) => Locked(() => PartsOf(_prices, item).ToList());

    /// <summary>A record of one of the two for the stream; null: neither has it.</summary>
    internal JsonNode? Record(string type, Guid id) => type switch
    {
        ContactService.Type => _contacts.JsonOf(id),
        ItemService.Type => _items.JsonOf(id),
        _ => Stock.Record(type, id),
    };

    internal FakeAnswer Answer(string method, string path, JsonObject? body, string query)
    {
        if (FakeStock.IsPath(path) || (path.Split('/') is ["sales", "orders", _, "open-quantities"] && System.Web.HttpUtility.ParseQueryString(query)["target"] is null or DocumentKinds.Delivery))
        {
            return Stock.Answer(method, path, query, body);
        }

        if (FakeDocuments.IsPath(path))
        {
            return Documents.Answer(method, path, query, body);
        }

        var parts = path.Split('/');
        if (parts.Length == 1)
        {
            return method != "POST" ? new FakeAnswer(HttpStatusCode.MethodNotAllowed, null, "method")
                : parts[0] == "contacts" ? _contacts.Create(body!, (id, words) => Checked(id, null, words)) : _items.Create(body!, (id, words) => CheckedItem(id, null, words));
        }

        if ((method, path) is ("GET", "items/defaults" or "contacts/defaults"))
        {
            return new FakeAnswer(HttpStatusCode.OK, parts[0] == "items" ? JsonSerializer.SerializeToNode(NewItem, LookupJson.Default.ItemDefaultsDto) : JsonSerializer.SerializeToNode(NewContact, LookupJson.Default.ContactDefaultsDto));
        }

        if (!Guid.TryParse(parts[1], out var id))
        {
            return FakeAnswer.NotFound;
        }

        if (parts[0] == "contacts")
        {
            return _contacts.Find(id) is not { } contact ? FakeAnswer.NotFound
                : parts.Length > 2 ? BelowContact(method, contact, parts[2], parts.Length > 3 ? Guid.Parse(parts[3]) : null, body)
                : _contacts.Change(method, id, body, words => Checked(id, contact, words),
                    () => !Named.Contains(id) ? null : contact.Status == ContactStatus.Locked ? contact : contact with { Status = ContactStatus.Locked, Revision = contact.Revision + 1 });
        }

        return _items.Find(id) is not { } item ? FakeAnswer.NotFound
            : parts.Length > 2 ? BelowItem(method, item, parts[2], parts.Length > 3 ? Guid.Parse(parts[3]) : null, body)
            : _items.Change(method, id, body, words => CheckedItem(id, item, words), () => null);
    }

    /// <summary>The picture behind <c>items/{id}/images/{id}/content</c>; null for any other path.</summary>
    internal byte[]? Picture(string path) => path.Split('/') is ["items", var id, "images", _, "content"] ? Pictures.GetValueOrDefault(Guid.Parse(id)) : null;

    // ---------------------------------------------------------------------------------------------------------------- contacts

    private (ContactDto?, FakeAnswer?) Checked(Guid id, ContactDto? before, JsonObject words)
    {
        var input = words.Deserialize(ContactJson.Default.ContactInput)!;
        var name = input.Kind == ContactKind.Company ? input.Name?.Trim() : string.Join(' ', new[] { input.Title, input.FirstName, input.LastName }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var problem = before?.Status == ContactStatus.Locked ? FakeAnswer.Refused("locked")
            : input.Kind == ContactKind.Company && string.IsNullOrEmpty(name) ? FakeAnswer.Refused("required", "Name")
            : input.Kind == ContactKind.Person && string.IsNullOrWhiteSpace(input.LastName) ? FakeAnswer.Refused("required", "LastName")
            : input.Email is { } email && !Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$") ? FakeAnswer.Refused(ApiCodes.Invalid, "Email")
            : input.Country is { Length: not 2 } ? FakeAnswer.Refused(ApiCodes.Invalid, "Country")
            : input.Status == ContactStatus.Locked ? FakeAnswer.Refused(ApiCodes.Invalid, "Status")
            : null;
        var (custom, wrong) = CustomFields(ContactService.Type, before?.CustomFields, input.CustomFields);
        return (problem ?? wrong) is { } refused ? (null, refused) : (new ContactDto
        {
            Id = id, Revision = (before?.Revision ?? 0) + 1, Number = before?.Number ?? $"K-{_contacts.Made + 20:00000}", Kind = input.Kind, Status = input.Status, IsCustomer = input.IsCustomer,
            IsSupplier = input.IsSupplier, Name = name!, Addition = input.Addition, Salutation = input.Salutation, Title = input.Title, FirstName = input.FirstName, LastName = input.LastName,
            Email = input.Email, Phone = input.Phone, Mobile = input.Mobile, Website = input.Website, Street = input.Street, PostalCode = input.PostalCode, City = input.City, Country = input.Country ?? NewContact.Country,
            Language = input.Language, IsBusiness = input.IsBusiness ?? input.Kind == ContactKind.Company, VatId = input.VatId, TaxNumber = input.TaxNumber, BuyerReference = input.BuyerReference,
            InvoiceEmail = input.InvoiceEmail, Iban = input.Iban, Bic = input.Bic, PaymentTermDays = input.PaymentTermDays, TaxCase = input.TaxCase, PriceGroup = input.PriceGroup, Industry = input.Industry,
            Group = input.Group, Source = input.Source, ParentId = input.ParentId, Tags = input.Tags ?? [], Remarks = input.Remarks, CustomFields = custom, Created = Now, Updated = Now,
            MainContactId = before?.MainContactId, MainContactName = before?.MainContactName,
        }, null);
    }

    /// <summary>A link of the contact is another one: its main contact is named anew. The stream brings it with the revision it had.</summary>
    private void NameMainContact(Guid id)
    {
        if (_contacts.Find(id) is { } contact)
        {
            var links = _persons.Values.SelectMany(links => links).Where(link => (contact.Kind == ContactKind.Person ? link.PersonId : link.CompanyId) == id);
            var first = links.OrderByDescending(link => link.IsPrimary).FirstOrDefault();
            _contacts.Store(id, contact with
            {
                MainContactId = contact.Kind == ContactKind.Person ? first?.CompanyId : first?.PersonId, MainContactName = contact.Kind == ContactKind.Person ? first?.CompanyName : first?.PersonName,
            });
        }
    }

    private FakeAnswer BelowContact(string method, ContactDto contact, string parts, Guid? id, JsonObject? body)
    {
        if (method != "GET" && parts != "notes" && contact.Status == ContactStatus.Locked) // the history of a locked contact goes on
        {
            return FakeAnswer.Refused("locked");
        }

        switch (parts)
        {
            case "addresses":
                var addresses = PartsOf(_addresses, contact.Id);
                return Below(method, addresses, id, body, address => address.Id, ContactJson.Default.ListAddressDto, ContactJson.Default.AddressDto, () =>
                {
                    var input = body!.Deserialize(ContactJson.Default.AddressInput)!;
                    var before = addresses.Find(address => address.Id == id);
                    if (input.Revision is { } seen && before is not null && seen != before.Revision)
                    {
                        return new FakeAnswer(HttpStatusCode.Conflict, JsonSerializer.SerializeToNode(before, ContactJson.Default.AddressDto), ApiCodes.Conflict);
                    }

                    return string.IsNullOrWhiteSpace(input.City) ? FakeAnswer.Refused("required", "City") : Put(addresses, address => address.Id, new AddressDto(id ?? input.Id ?? Guid.NewGuid(), contact.Id, input.Kind, input.Name,
                        input.Addition, input.Street, input.PostalCode, input.City, input.Country ?? "DE", input.IsDefault || addresses.TrueForAll(other => other.Kind != input.Kind), (before?.Revision ?? 0) + 1), ContactJson.Default.AddressDto, isNew: id is null);
                });
            case "persons":
                var persons = PartsOf(_persons, contact.Id);
                var answer = Below(method, persons, id, null, person => person.PersonId, ContactJson.Default.ListContactLinkDto, ContactJson.Default.ContactLinkDto, () =>
                {
                    var input = body!.Deserialize(ContactJson.Default.LinkInput)!;
                    if (_contacts.Find(input.PersonId) is not { } person)
                    {
                        return FakeAnswer.NotFound;
                    }

                    if (input.IsPrimary)
                    {
                        _persons[contact.Id] = persons = [.. persons.Select(other => other with { IsPrimary = false })];
                    }

                    return Put(persons, link => link.PersonId, new ContactLinkDto(Guid.NewGuid(), person.Id, person.Name, contact.Id, contact.Name,
                        input.Position, input.Department, input.Email, input.Phone, input.IsPrimary, 1), ContactJson.Default.ContactLinkDto, isNew: false);
                });
                if (method != "GET" && answer.Code is null)
                {
                    NameMainContact(contact.Id);
                    NameMainContact(id ?? body!["personId"]!.GetValue<Guid>());
                }

                return answer;
            case "notes":
                var notes = PartsOf(_notes, contact.Id);
                return Below(method, notes, id, body, note => note.Id, ContactJson.Default.ListNoteDto, ContactJson.Default.NoteDto, () =>
                {
                    var input = body!.Deserialize(ContactJson.Default.NoteInput)!;
                    return string.IsNullOrWhiteSpace(input.Text) ? FakeAnswer.Refused("required", "Text")
                        : Put(notes, note => note.Id, new Contracts.Contacts.NoteDto(input.Id ?? Guid.NewGuid(), contact.Id, input.Kind, input.OccurredAt ?? Now, input.Text, "Anna Beispiel"), ContactJson.Default.NoteDto, isNew: true);
                });
            default:
                return FakeAnswer.NotFound;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- items

    private (ItemDto?, FakeAnswer?) CheckedItem(Guid id, ItemDto? before, JsonObject words)
    {
        var input = words.Deserialize(ItemJson.Default.ItemInput)!;
        var problem = string.IsNullOrWhiteSpace(input.Name) ? FakeAnswer.Refused("required", "Name")
            : !string.IsNullOrEmpty(input.Gtin) && !Gtin.IsValid(input.Gtin) ? FakeAnswer.Refused("invalid_gtin", "Gtin")
            : null;
        var (custom, wrong) = CustomFields(ItemService.Type, before?.CustomFields, input.CustomFields);
        var purchase = SeesPurchasePrices && NewItem.UsesPurchasePrices ? input.PurchasePrice : before?.PurchasePrice;
        var unit = input.Unit ?? (input.Kind == ItemKind.Service ? NewItem.ServiceUnit : NewItem.GoodsUnit) ?? "";
        return (problem ?? wrong) is { } refused ? (null, refused) : (new ItemDto
        {
            Id = id, Revision = (before?.Revision ?? 0) + 1, Number = before?.Number ?? $"{(input.Kind == ItemKind.Service ? 'L' : 'A')}-{_items.Made + 400:00000}", Kind = input.Kind, Status = input.Status,
            Name = input.Name!, ShortDescription = input.ShortDescription, Description = input.Description, CategoryId = input.CategoryId,
            Category = SampleCompany.Categories().Find(category => category.Id == input.CategoryId)?.Name, Unit = unit, UnitLabel = unit, SalesPrice = input.SalesPrice,
            PriceMode = input.PriceMode ?? before?.PriceMode ?? NewItem.PriceMode, PurchasePrice = purchase, Margin = ItemMath.Margin(input.SalesPrice, purchase), RateClass = input.RateClass ?? before?.RateClass ?? NewItem.RateClass,
            TracksStock = input.Kind == ItemKind.Goods && (input.TracksStock ?? true), Gtin = input.Gtin, WeightKg = input.WeightKg, Manufacturer = input.Manufacturer, ManufacturerNumber = input.ManufacturerNumber, Tags = input.Tags ?? [],
            Remarks = input.Remarks, MainImageFileId = before?.MainImageFileId, CustomFields = custom, Created = Now, Updated = Now,
        }, null);
    }

    private FakeAnswer BelowItem(string method, ItemDto item, string parts, Guid? id, JsonObject? body)
    {
        switch (parts)
        {
            case "prices":
                var prices = PartsOf(_prices, item.Id);
                return method == "PUT" ? FakeAnswer.NotFound : Below(method, prices, id, body, price => price.Id, ItemJson.Default.ListItemPriceDto, ItemJson.Default.ItemPriceDto, () =>
                {
                    var input = body!.Deserialize(ItemJson.Default.ItemPriceInput)!;
                    var tier = new PriceTier(input.MinQuantity ?? 1, input.Price ?? 0, input.PriceGroup, input.ValidFrom, input.ValidTo);
                    return input.Price is null ? FakeAnswer.Refused("required", "Price")
                        : PriceRules.Problem(tier) is { } wrong ? FakeAnswer.Refused(wrong == nameof(PriceTier.Price) ? "negative" : ApiCodes.Invalid, wrong)
                        : Put(prices, price => price.Id, new ItemPriceDto(input.Id ?? Guid.NewGuid(), tier.MinQuantity, tier.Price, tier.PriceGroup, tier.PriceGroup, tier.ValidFrom, tier.ValidTo), ItemJson.Default.ItemPriceDto, isNew: true);
                });
            case "images" when method == "GET" && id is null:
                return new FakeAnswer(HttpStatusCode.OK, Pictures.ContainsKey(item.Id)
                    ? new JsonArray(new JsonObject { ["id"] = SampleCompany.IdOf(1), ["fileId"] = SampleCompany.IdOf(2), ["fileName"] = "picture.png", ["contentType"] = "image/png", ["size"] = 70, ["sortOrder"] = 1, ["isMain"] = true })
                    : []);
            default:
                return FakeAnswer.NotFound;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- for both

    private static DateTime Now => AppClock.UtcNow.UtcDateTime;

    /// <summary>What was left out stays as it was, null takes the value away; a number has to be one.</summary>
    private static (JsonElement?, FakeAnswer?) CustomFields(string type, JsonElement? before, JsonElement? input)
    {
        var values = before is { ValueKind: JsonValueKind.Object } known ? JsonObject.Create(known)! : [];
        foreach (var value in input is { ValueKind: JsonValueKind.Object } words ? words.EnumerateObject().ToList() : [])
        {
            var field = SampleCompany.Lookups().Fields[type].FirstOrDefault(field => field.Key == value.Name);
            if (field is { Type: Contracts.Fields.CustomFieldType.Text } && value.Value.ValueKind == JsonValueKind.String && value.Value.GetString()!.Contains('!', StringComparison.Ordinal))
            {
                return (null, FakeAnswer.Refused(ApiCodes.Invalid, "cf." + value.Name)); // stands for every rule of the server this client does not know
            }

            values[value.Name] = value.Value.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(value.Value.GetRawText());
        }

        foreach (var gone in values.Where(value => value.Value is null).Select(value => value.Key).ToList())
        {
            values.Remove(gone);
        }

        return (values.Count == 0 ? null : JsonElement.Parse(values.ToJsonString()), null);
    }

    /// <param name="body">What the client sent, where it chooses the id of a new part; null: it does not.</param>
    private static FakeAnswer Below<T>(string method, List<T> parts, Guid? id, JsonObject? body, Func<T, Guid> idOf, JsonTypeInfo<List<T>> json, JsonTypeInfo<T> one, Func<FakeAnswer> put)
        where T : class
    {
        switch (method)
        {
            case "GET" when id is null:
                return new FakeAnswer(HttpStatusCode.OK, JsonSerializer.SerializeToNode(parts, json));
            case "POST" when id is null && body is not null && body["id"] is { } chosen && parts.Find(part => idOf(part) == chosen.GetValue<Guid>()) is { } there:
                return new FakeAnswer(HttpStatusCode.OK, JsonSerializer.SerializeToNode(there, one)); // the same create once more
            case "POST" when id is null:
                return put();
            case "PUT" when parts.Exists(part => idOf(part) == id):
                return put();
            case "DELETE" when parts.RemoveAll(part => idOf(part) == id) > 0:
                return FakeAnswer.Done;
            default:
                return FakeAnswer.NotFound;
        }
    }

    private static FakeAnswer Put<T>(List<T> parts, Func<T, Guid> idOf, T part, JsonTypeInfo<T> json, bool isNew)
    {
        parts.RemoveAll(other => idOf(other) == idOf(part));
        parts.Add(part);
        return new FakeAnswer(isNew ? HttpStatusCode.Created : HttpStatusCode.OK, JsonSerializer.SerializeToNode(part, json));
    }

    private static List<T> PartsOf<T>(Dictionary<Guid, List<T>> all, Guid id) => all.TryGetValue(id, out var parts) ? parts : all[id] = [];

    private TResult Locked<TResult>(Func<TResult> read)
    {
        lock (_gate)
        {
            return read();
        }
    }
}

/// <summary>The records of one kind at the server: created with the id of the client, changed with the revision it saw, deleted, each change a line in the stream.</summary>
internal sealed class FakeTable<T>(FakeNotes stream, string type, JsonTypeInfo<T> json, Func<T, long> revisionOf)
    where T : class
{
    private readonly Dictionary<Guid, T> _records = [];
    private readonly HashSet<Guid> _deleted = [];

    /// <summary>How the person sees a record.</summary>
    public Func<T, T> Seen { get; init; } = record => record;

    public IReadOnlyList<T> All => [.. _records.Values];

    /// <summary>So many were created here.</summary>
    public int Made { get; private set; }

    public T? Find(Guid id) => _records.GetValueOrDefault(id);

    public JsonNode? JsonOf(Guid id) => Find(id) is { } record ? JsonSerializer.SerializeToNode(Seen(record), json) : null;

    public T Store(Guid id, T record)
    {
        _records[id] = record;
        stream.Log(type, id, revisionOf(record), isDeleted: false);
        return record;
    }

    /// <summary>Another content without a line in the stream.</summary>
    public T Replace(Guid id, T record) => _records[id] = record;

    public FakeAnswer Create(JsonObject body, Func<Guid, JsonObject, (T? Record, FakeAnswer? Problem)> check)
    {
        var id = body["id"]?.GetValue<Guid>() ?? Guid.NewGuid();
        if (_records.ContainsKey(id))
        {
            return new FakeAnswer(HttpStatusCode.OK, JsonOf(id)); // the same create once more
        }

        if (_deleted.Contains(id))
        {
            return new FakeAnswer(HttpStatusCode.Conflict, null, "id_taken");
        }

        Made++;
        var (record, problem) = check(id, body);
        if (problem is not null)
        {
            Made--;
            return problem;
        }

        Store(id, record!);
        return new FakeAnswer(HttpStatusCode.Created, JsonOf(id));
    }

    /// <param name="method">GET, PUT or DELETE.</param>
    /// <param name="id">The record.</param>
    /// <param name="body">What the client sent.</param>
    /// <param name="check">The record as it is after a PUT, or what is wrong.</param>
    /// <param name="keep">What stays of a record that cannot be deleted; null: it goes.</param>
    public FakeAnswer Change(string method, Guid id, JsonObject? body, Func<JsonObject, (T? Record, FakeAnswer? Problem)> check, Func<T?> keep)
    {
        var before = _records[id];
        if (method == "GET")
        {
            return new FakeAnswer(HttpStatusCode.OK, JsonOf(id));
        }

        if (body?["revision"]?.GetValue<long>() is { } seen && seen != revisionOf(before))
        {
            return new FakeAnswer(HttpStatusCode.Conflict, JsonOf(id), ApiCodes.Conflict);
        }

        if (method == "PUT")
        {
            var (record, problem) = check(body!);
            if (problem is not null)
            {
                return problem;
            }

            Store(id, record!);
            return new FakeAnswer(HttpStatusCode.OK, JsonOf(id));
        }

        if (keep() is { } kept)
        {
            if (!ReferenceEquals(kept, before))
            {
                Store(id, kept);
            }

            return new FakeAnswer(HttpStatusCode.OK, JsonOf(id));
        }

        stream.Log(type, id, revisionOf(before) + 1, isDeleted: true);
        _records.Remove(id);
        _deleted.Add(id);
        return FakeAnswer.Done;
    }
}
