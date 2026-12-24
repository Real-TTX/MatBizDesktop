using System.Text.Json;
using MatBiz.Contracts.Contacts;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>The contacts of the open company: read from the cache, saved at the server, and what lies below them.</summary>
public sealed class ContactTests : SyncWorld
{
    private static readonly Guid Hotel = SampleCompany.IdOf(SampleCompany.Hafenblick);

    public ContactTests() => ContactService.RegisterKinds();

    [Fact]
    public async Task A_contact_is_saved_through_the_api_and_the_cache_has_the_answer()
    {
        await Open();
        var made = await ContactService.SaveAsync(null, ContactService.New(ContactKind.Company) with { Name = "Tonstudio Kaiser", City = "Kiel", Email = "post@kaiser.example" }, 0, new WriteAttempt());
        Assert.Equal(("Tonstudio Kaiser", "DE", true, 1L), (made.Name, made.Country, made.IsCustomer, made.Revision));
        Assert.StartsWith("K-", made.Number, StringComparison.Ordinal); // the server gave it
        Assert.Equal(made.Number, ContactService.Find(made.Id)?.Number);
        var call = Assert.Single(Biz.CallsOf("POST contacts"));
        Assert.NotNull(call.IdempotencyKey);

        // everything a contact holds goes back with a change, also what the form does not show; the revision is the one that was read
        Biz.Records().Store(made with { Remarks = "Nur vormittags anrufen", Iban = "DE02120300000000202051", Tags = ["Messe"] });
        await SyncService.SyncNowAsync();
        var read = ContactService.Find(made.Id)!;
        var changed = await ContactService.SaveAsync(read.Id, ContactService.InputOf(read) with { City = "Lübeck" }, read.Revision, new WriteAttempt());
        Assert.Equal(("Lübeck", "Nur vormittags anrufen", "DE02120300000000202051", "Messe", 3L), (changed.City, changed.Remarks, changed.Iban, changed.Tags.Single(), changed.Revision));
        Assert.Equal("Lübeck", ContactService.Find(made.Id)?.City);

        // deleted, or kept locked because a document names it
        Assert.Null(await ContactService.DeleteAsync(changed.Id, changed.Revision, new WriteAttempt()));
        Assert.Null(ContactService.Find(made.Id));
        var named = Biz.Records().Store(new ContactDto { Id = Guid.NewGuid(), Name = "Hotel Seeblick", IsCustomer = true, Status = ContactStatus.Active });
        Biz.Records().Named.Add(named.Id);
        await SyncService.SyncNowAsync();
        Assert.Equal(ContactStatus.Locked, (await ContactService.DeleteAsync(named.Id, named.Revision, new WriteAttempt()))?.Status);
        Assert.Equal(ContactStatus.Locked, ContactService.Find(named.Id)?.Status);
    }

    [Fact]
    public async Task A_refusal_of_the_server_names_the_field()
    {
        await Open();
        var input = ContactService.New(ContactKind.Company) with { Name = "Klangwerk", Email = "anna@klangwerk" };
        Assert.Empty(ContactService.ProblemsOf(input)); // only the server knows that this is no address
        var refused = await Assert.ThrowsAsync<BusinessException>(() => ContactService.SaveAsync(null, input, 0, new WriteAttempt()));
        Assert.Equal("email", refused.Field);
        Assert.Empty(Cache.All<ContactDto>());

        // what is obvious never leaves this computer
        var calls = Biz.Calls.Count;
        Assert.Equal("name", (await Assert.ThrowsAsync<BusinessException>(() => ContactService.SaveAsync(null, ContactService.New(ContactKind.Company), 0, new WriteAttempt()))).Field);
        Assert.Equal("lastName", (await Assert.ThrowsAsync<BusinessException>(() => ContactService.SaveAsync(null, ContactService.New(ContactKind.Person) with { FirstName = "Anna" }, 0, new WriteAttempt()))).Field);
        Assert.Equal("invoiceEmail", (await Assert.ThrowsAsync<BusinessException>(() => ContactService.SaveAsync(null, input with { Email = null, InvoiceEmail = "rechnung" }, 0, new WriteAttempt()))).Field);
        Assert.DoesNotContain(Biz.Calls.Skip(calls), call => call.Name.StartsWith("POST", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_older_save_is_a_conflict_and_overwrites_nothing()
    {
        Biz.Records().AddSample();
        await Open();
        var read = ContactService.Find(Hotel)!;
        Biz.Records().Store(read with { Phone = "0431 999" }); // somebody else, meanwhile

        var conflict = await Assert.ThrowsAsync<ConflictException>(() => ContactService.SaveAsync(Hotel, ContactService.InputOf(read) with { Phone = "0431 111" }, read.Revision, new WriteAttempt()));
        Assert.Equal("Dieser Datensatz wurde inzwischen geändert.", conflict.Message);
        Assert.Equal("0431 999", (conflict.Current as ContactDto)?.Phone);
        Assert.Equal("0431 999", Biz.Records().Contacts.Single(contact => contact.Id == Hotel).Phone);
        Assert.Equal("0431 999", ContactService.Find(Hotel)?.Phone);

        // an address has a revision of its own
        var address = Biz.Records().AddressesOf(Hotel)[0];
        await ContactService.SaveAddressAsync(Hotel, address.Id, new AddressInput { Kind = address.Kind, City = "Kiel" }, address.Revision, new WriteAttempt());
        await Assert.ThrowsAsync<ConflictException>(() => ContactService.SaveAddressAsync(Hotel, address.Id, new AddressInput { Kind = address.Kind, City = "Plön" }, address.Revision, new WriteAttempt()));
        Assert.Equal("Kiel", Biz.Records().AddressesOf(Hotel).Single(known => known.Id == address.Id).City);
    }

    [Fact]
    public async Task Addresses_people_and_notes_are_saved_at_once()
    {
        Biz.Records().AddSample();
        await Open();
        await ContactService.SaveAddressAsync(Hotel, null, new AddressInput { Kind = AddressKind.Other, City = "Plön" }, null, new WriteAttempt());
        var addresses = (await ContactService.AddressesAsync(Hotel)).Value!;
        Assert.Equal(["Kiel", "Kiel", "Plön"], addresses.Select(address => address.City));
        await ContactService.RemoveAddressAsync(Hotel, addresses[2].Id, new WriteAttempt());
        await ContactService.RemoveAddressAsync(Hotel, addresses[2].Id, new WriteAttempt()); // gone is gone
        Assert.Equal(2, (await ContactService.AddressesAsync(Hotel)).Value!.Count);
        Assert.Equal("city", (await Assert.ThrowsAsync<BusinessException>(() => ContactService.SaveAddressAsync(Hotel, null, new AddressInput(), null, new WriteAttempt()))).Field);

        await ContactService.SavePersonAsync(Hotel, new LinkInput { PersonId = SampleCompany.IdOf(16), Position = "Technik" }, new WriteAttempt());
        Assert.Equal(["Einkauf", "Technik"], (await ContactService.PersonsAsync(Hotel)).Value!.Select(person => person.Position));
        await ContactService.RemovePersonAsync(Hotel, SampleCompany.IdOf(16), new WriteAttempt());
        Assert.Single((await ContactService.PersonsAsync(Hotel)).Value!);
        Assert.NotNull(ContactService.Find(SampleCompany.IdOf(16)));

        await ContactService.AddNoteAsync(Hotel, new Contracts.Contacts.NoteInput { Kind = NoteKind.Call, Text = "Ruft morgen zurück" }, new WriteAttempt());
        var note = (await ContactService.NotesAsync(Hotel)).Value!.Single(note => note.Text == "Ruft morgen zurück");
        Assert.Equal(NoteKind.Call, note.Kind);
        await ContactService.RemoveNoteAsync(Hotel, note.Id, new WriteAttempt());
        Assert.Equal(2, (await ContactService.NotesAsync(Hotel)).Value!.Count);
    }

    [Fact]
    public async Task The_list_is_searched_chosen_and_ordered()
    {
        Biz.Records().AddSample();
        await Open();
        Assert.Equal(["Studio Nordlicht", "Nordwind Akustik GmbH"], ContactService.List(new ContactFilter("nord", Order: ContactOrder.Number)).Select(contact => contact.Name));
        Assert.Equal(["Café Elbblick"], ContactService.List(new ContactFilter("cafe hamburg")).Select(contact => contact.Name)); // every word, without the accent
        Assert.Equal(["Audiovertrieb Süd", "Nordwind Akustik GmbH"], ContactService.List(new ContactFilter(Role: ContactRole.Supplier)).Select(contact => contact.Name));
        Assert.Equal(["Miriam Petersen", "Thomas Brandt"], ContactService.List(new ContactFilter(Kind: ContactKind.Person)).Select(contact => contact.Name));
        Assert.Equal("Miriam Petersen", ContactService.List(new ContactFilter(Order: ContactOrder.City))[^1].Name); // one without a city comes last
        Assert.Equal("Miriam Petersen", ContactService.LineBelow(ContactService.Find(Hotel)!));
        Assert.Equal("Hotel Hafenblick KG", ContactService.LineBelow(ContactService.Find(SampleCompany.IdOf(SampleCompany.Petersen))!));
        Assert.Equal(["Hotel Hafenblick KG"], Cache.Search("hafenblick kiel").Select(hit => hit.Title));
        Assert.Equal($"{Server}/Company/Open/{SampleCompany.Id:D}?returnUrl=%2FOpen%2Fcontacts.contact%2F{Hotel:D}", ContactService.WebUrlOf(Hotel));
        Assert.Equal("""{"kundenkarte":"HH-2204","newsletter":true,"kunde_seit":"2021-05-17","liefertag":"di"}""", JsonSerializer.Serialize(ContactService.InputOf(ContactService.Find(Hotel)!).CustomFields));
    }
}
