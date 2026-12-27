using System.Text.Json.Serialization;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// What an entry of the list of servers holds in MatCloud (collection <c>servers</c>, key = the id of the connection): the address, the names and the company, nothing else. Never a key, never
/// what signs somebody in. A new field here is seen by every MatCloud account that syncs: ask first whether it belongs there.
/// </summary>
internal sealed record ServerEntry(string? ServerUrl, string? ServerName, Guid? CompanyId, string? CompanyName);

/// <summary>The JSON of <see cref="ServerEntry"/>, generated: the published program is trimmed.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ServerEntry))]
internal sealed partial class CloudJson : JsonSerializerContext;
