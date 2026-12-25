using MatBiz.Contracts.Fields;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Tests;

/// <summary>What the forms offer beside the records: value lists, categories, fields of the company's own.</summary>
public sealed class LookupTests : SyncWorld
{
    public LookupTests()
    {
        ContactService.RegisterKinds();
        ItemService.RegisterKinds();
    }

    [Fact]
    public async Task Units_categories_and_field_definitions_are_readable_offline()
    {
        Lookups.Start();
        await Open();
        await Until(() => Lookups.Units().Count > 0);
        AssertThere();
        Assert.True(await SyncService.SyncNowAsync()); // the cache keeps them
        await Restart(); // Session.Reset ends the following too, as the end of the program does
        AssertThere();

        // the next start without the server: they come out of the cache
        Biz.GoOffline();
        await Restart();
        AssertThere();
        Assert.False(await Lookups.RefreshAsync());
        AssertThere();

        // another company has its own, and nothing of the first one is shown there
        Biz.GoOnline();
        await ConnectionService.ChooseCompanyAsync(SampleCompany.OtherId);
        Assert.Empty(Lookups.Units());

        static void AssertThere()
        {
            Assert.Contains(Lookups.Units(), unit => unit is { Key: "stueck", Label: "Stück" });
            Assert.Equal("Plattenspieler", Lookups.Categories().Single(category => category.Id == SampleCompany.IdOf(901)).Name);
            Assert.Equal(["kundenkarte", "kunde_seit", "liefertag", "newsletter"], Lookups.FieldsOf(ContactService.Type).Select(field => field.Key).Take(4));
            Assert.NotEmpty(Lookups.FieldsOf(ItemService.Type));
            Assert.Equal("Händler", Lookups.LabelOf(ContactService.GroupList, "haendler"));
            Assert.Equal("nobody", Lookups.LabelOf(ContactService.GroupList, "nobody"));
            Assert.Equal(("stueck", "DE"), (Lookups.NewItem?.GoodsUnit, Lookups.NewContact?.Country));
        }
    }

    [Fact]
    public async Task They_are_asked_for_again_with_every_new_answer_about_who_is_signed_in()
    {
        var changes = 0;
        Lookups.Changed += Count;
        try
        {
            Lookups.Start();
            await Open();
            await Until(() => changes > 0 && Biz.CallsOf("GET lookups").Count == 2); // with the sign-in, and once the cache is filled: who it is is asked again then
            await SyncService.SyncNowAsync(); // the stream does not bring them
            Assert.Equal(2, Biz.CallsOf("GET lookups").Count);
            await Session.RefreshAsync();
            await Until(() => Biz.CallsOf("GET lookups").Count == 3);
        }
        finally
        {
            Lookups.Changed -= Count;
        }

        void Count(object? sender, EventArgs e) => Interlocked.Increment(ref changes);
    }

    [Fact]
    public async Task What_an_older_server_does_not_have_is_empty_and_no_error()
    {
        Biz.Shell.Missing.Add("lookups");
        Biz.Shell.Missing.Add("fields");
        await Open();
        await Lookups.RefreshAsync();
        Assert.Empty(Lookups.Units());
        Assert.Empty(Lookups.FieldsOf(ContactService.Type));
        Assert.NotEmpty(Lookups.Categories());
    }

    [Fact]
    public void A_type_of_field_of_a_newer_server_stays_unknown()
    {
        var fields = System.Text.Json.JsonSerializer.Deserialize("""
            [{"id":"0198c1a0-0000-7000-8000-000000000001","recordType":"contacts.contact","key":"a","label":"A","type":"Signature","sortOrder":1,"required":false,"active":true,"revision":1},
             {"id":"0198c1a0-0000-7000-8000-000000000002","recordType":"contacts.contact","key":"b","label":"B","type":"MultiSelect","sortOrder":2,"required":false,"active":true,"revision":1}]
            """, LookupJson.Default.ListCustomFieldDto)!;
        Assert.Equal([CustomFieldTypeConverter.Unknown, CustomFieldType.MultiSelect], fields.Select(field => field.Type));
    }
}
