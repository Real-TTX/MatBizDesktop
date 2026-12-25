using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Home;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Core.Business;

/// <summary>
/// What a server answers about the sample company (<see cref="SampleCompany"/>) beside its records, in memory: the menu, "Heute", closing a point, the search, what lies below a contact or an item
/// and what the forms offer. The pictures and the self test ask it through the client they always use; the server of the tests takes its answers from here as well.
/// </summary>
/// <param name="modules">The modules that are on; null: all of the company.</param>
/// <param name="missing">What this server does not have, by the first word of the path (<c>home</c>): 404, as an older one answers.</param>
internal sealed class SampleAnswers(IReadOnlyCollection<string>? modules = null, IReadOnlyCollection<string>? missing = null) : HttpMessageHandler
{
    private const string Api = "/api/apps/v1/";

    private readonly HashSet<Guid> _closed = [];
    private HomePeriod? _period; // the server remembers what the person chose last

    /// <summary>The modules that are on; null: all of the company.</summary>
    public IReadOnlyCollection<string>? Modules { get; set; } = modules;

    /// <summary>What this server does not have.</summary>
    public HashSet<string> Missing { get; } = [.. missing ?? []];

    /// <summary>What is answered here, by the first word of the path.</summary>
    public static IReadOnlyList<string> Paths { get; } = ["menu", "home", "search", "todos", "contacts", "items", "lookups", "fields"];

    /// <summary>The answer to a question about a company as JSON; null: there is no such thing.</summary>
    public string? Answer(string method, string path, string query, Guid? company)
    {
        if (Missing.Contains(path.Split('/')[0]))
        {
            return null;
        }

        return (method, path.Split('/')) switch
        {
            ("GET", ["menu"]) => Text(SampleCompany.Menu(company, Modules, _closed), ShellJson.Default.MenuDto),
            ("GET", ["home"]) => Text(SampleCompany.Home(company, _period = HomePeriods.Parse(ValueOf(query, "period")) ?? _period, Modules, _closed), ShellJson.Default.HomeDto),
            ("GET", ["search"]) => Text(SampleCompany.Search(ValueOf(query, "q") ?? "", company, Modules, int.TryParse(ValueOf(query, "perType"), out var most) ? most : 10), ShellJson.Default.SearchResultDto),
            ("POST", ["todos", var id, "close"]) when Guid.TryParse(id, out var todo) && SampleCompany.Close(todo, company) is { } closed => _closed.Add(todo) || true
                ? Text(closed, ShellJson.Default.TodoDto)
                : null,
            ("GET", ["contacts", "defaults"]) => Text(SampleCompany.Lookups().NewContact!, LookupJson.Default.ContactDefaultsDto),
            ("GET", ["contacts", var id, "addresses"]) when Guid.TryParse(id, out var contact) => Text(SampleCompany.Addresses(contact), ContactJson.Default.ListAddressDto),
            ("GET", ["contacts", var id, "persons"]) when Guid.TryParse(id, out var contact) => Text(SampleCompany.Persons(contact), ContactJson.Default.ListContactLinkDto),
            ("GET", ["contacts", var id, "notes"]) when Guid.TryParse(id, out var contact) => Text(SampleCompany.Notes(contact), ContactJson.Default.ListNoteDto),
            ("GET", ["items", "categories"]) => Text(SampleCompany.Categories(), LookupJson.Default.ListCategoryDto),
            ("GET", ["items", "defaults"]) => Text(SampleCompany.Lookups().NewItem!, LookupJson.Default.ItemDefaultsDto),
            ("GET", ["items", var id, "prices"]) when Guid.TryParse(id, out var item) => Text(SampleCompany.Prices(item), ItemJson.Default.ListItemPriceDto),
            ("GET", ["items", _, "images"]) => "[]",
            ("GET", ["lookups"]) => Text([.. SampleCompany.Lookups().Lists], LookupJson.Default.ListLookupListDto),
            ("GET", ["fields", var type]) => SampleCompany.Lookups().Fields.GetValueOrDefault(Uri.UnescapeDataString(type)) is { } fields ? Text([.. fields], LookupJson.Default.ListCustomFieldDto) : null,
            _ => null,
        };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath.StartsWith(Api, StringComparison.Ordinal) ? uri.AbsolutePath[Api.Length..] : "";
        if (!Paths.Contains(path.Split('/')[0]))
        {
            return Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ConnectionError, "The sample company has no server."));
        }

        Guid? company = request.Headers.TryGetValues(ApiHeaders.Company, out var values) && Guid.TryParse(values.First(), out var id) ? id : null;
        return Task.FromResult(Answer(request.Method.Method, path, uri.Query, company) is { } answer
            ? new HttpResponseMessage { Content = new StringContent(answer, Encoding.UTF8, "application/json") }
            : new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(new JsonObject { ["status"] = 404, ["code"] = ApiCodes.NotFound }.ToJsonString(), Encoding.UTF8, "application/problem+json"),
            });
    }

    private static string Text<T>(T value, JsonTypeInfo<T> json) => JsonSerializer.Serialize(value, json);

    private static string? ValueOf(string query, string name) =>
        query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2)).FirstOrDefault(pair => pair[0] == name) is [_, var value] ? Uri.UnescapeDataString(value.Replace('+', ' ')) : null;
}
