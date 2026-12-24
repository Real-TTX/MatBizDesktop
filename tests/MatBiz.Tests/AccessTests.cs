using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>Who may change something, and when: the services ask it themselves, not only the buttons.</summary>
public sealed class AccessTests : SyncWorld
{
    private static readonly Guid Hotel = SampleCompany.IdOf(SampleCompany.Hafenblick);
    private static readonly Guid Turntable = SampleCompany.IdOf(SampleCompany.Turntable);

    /// <summary>Everything a service can change, by the right it needs.</summary>
    private static IReadOnlyList<(string Right, Func<Task> Work)> Works =>
    [
        (ContactService.WriteRight, () => ContactService.SaveAsync(null, ContactService.New(ContactKind.Company) with { Name = "Neu" }, 0, new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.SaveAsync(Hotel, ContactService.InputOf(ContactService.Find(Hotel)!), 4, new WriteAttempt())),
        (ContactService.DeleteRight, () => ContactService.DeleteAsync(Hotel, 4, new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.SaveAddressAsync(Hotel, null, new AddressInput { City = "Kiel" }, null, new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.RemoveAddressAsync(Hotel, SampleCompany.IdOf(1301), new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.SavePersonAsync(Hotel, new LinkInput { PersonId = SampleCompany.IdOf(16) }, new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.RemovePersonAsync(Hotel, SampleCompany.IdOf(SampleCompany.Petersen), new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.AddNoteAsync(Hotel, new Contracts.Contacts.NoteInput { Text = "Neu" }, new WriteAttempt())),
        (ContactService.WriteRight, () => ContactService.RemoveNoteAsync(Hotel, SampleCompany.IdOf(1321), new WriteAttempt())),
        (ItemService.WriteRight, () => ItemService.SaveAsync(null, ItemService.New(ItemKind.Goods) with { Name = "Neu" }, 0, new WriteAttempt())),
        (ItemService.WriteRight, () => ItemService.SaveAsync(Turntable, ItemService.InputOf(ItemService.Find(Turntable)!), 3, new WriteAttempt())),
        (ItemService.DeleteRight, () => ItemService.DeleteAsync(Turntable, 3, new WriteAttempt())),
        (ItemService.WriteRight, () => ItemService.AddPriceAsync(Turntable, new ItemPriceInput(50, 600), new WriteAttempt())),
        (ItemService.WriteRight, () => ItemService.RemovePriceAsync(Turntable, SampleCompany.IdOf(4401), new WriteAttempt())),
    ];

    public AccessTests()
    {
        ContactService.RegisterKinds();
        ItemService.RegisterKinds();
        Biz.Records().AddSample();
    }

    [Fact]
    public async Task Without_the_right_or_offline_no_service_writes()
    {
        // without the right: every one refuses with the same sentence, and the server hears nothing
        Biz.Rights = [ContactService.ReadRight, ItemService.ReadRight];
        await Open();
        Assert.NotNull(ContactService.Find(Hotel));
        foreach (var (right, work) in Works)
        {
            Assert.False(WriteAccess.Has(right));
            Assert.Equal("Dafür fehlt dir das Recht.", (await Assert.ThrowsAsync<BusinessException>(work)).Message);
        }

        // with it but without the server
        Biz.Rights = null;
        await Session.RefreshAsync();
        Assert.All(Works, entry => Assert.True(WriteAccess.Has(entry.Right)));
        Biz.GoOffline();
        await SyncService.SyncNowAsync();
        foreach (var (right, work) in Works)
        {
            Assert.False(WriteAccess.Has(right));
            await Assert.ThrowsAsync<BusinessException>(work);
        }

        Assert.DoesNotContain(Biz.Calls, call => call.IdempotencyKey is not null);
        Assert.Equal(9, Cache.Count<ContactDto>()); // reading goes on

        // and with both of them every one does what it says
        Biz.GoOnline();
        await SyncService.SyncNowAsync();
        await Works[0].Work();
        await Works[3].Work();
        Assert.Equal(2, Biz.Calls.Count(call => call.IdempotencyKey is not null));
    }
}
