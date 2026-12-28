using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Fields;
using MatBiz.Contracts.Items;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// What the forms of a company offer beside its records: the value lists, the categories of the items, the fields of its own by the kind of record and what a new record starts with. The cache
/// keeps it as one JSON.
/// </summary>
internal sealed record LookupData(IReadOnlyList<LookupListDto> Lists, IReadOnlyList<CategoryDto> Categories, IReadOnlyDictionary<string, IReadOnlyList<CustomFieldDto>> Fields)
{
    public static LookupData Empty { get; } = new([], [], new Dictionary<string, IReadOnlyList<CustomFieldDto>>());

    /// <summary>What a new item starts with; null: the server does not say (an older one, or nothing is known yet).</summary>
    public ItemDefaultsDto? NewItem { get; init; }

    /// <summary>What a new contact starts with; null: the server does not say.</summary>
    public ContactDefaultsDto? NewContact { get; init; }

    /// <summary>What a new document starts with, by its type: for the drafts that begin without the server. Null: the cache of an earlier version did not keep it.</summary>
    public IReadOnlyDictionary<string, DocumentInput>? NewDocuments { get; init; }

    /// <summary>The terms of payment; null: not known.</summary>
    public IReadOnlyList<PaymentTermDto>? PaymentTerms { get; init; }
}

/// <summary>
/// The type of a field, where a word this client does not know stays one it does not know (<see cref="Unknown"/>). The tolerant reading of the other enums would make a text of it, and a form
/// would write a text into something that is none.
/// </summary>
internal sealed class CustomFieldTypeConverter : JsonConverter<CustomFieldType>
{
    /// <summary>A type of a newer server.</summary>
    public const CustomFieldType Unknown = (CustomFieldType)(-1);

    public override CustomFieldType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return Unknown;
        }

        return Enum.TryParse<CustomFieldType>(reader.GetString(), ignoreCase: true, out var known) && Enum.IsDefined(known) ? known : Unknown;
    }

    public override void Write(Utf8JsonWriter writer, CustomFieldType value, JsonSerializerOptions options) => writer.WriteStringValue(Enum.IsDefined(value) ? value.ToString() : "Unknown");
}

/// <summary>The JSON of <see cref="LookupData"/> and of the answers it is made of (the published program is trimmed).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(CustomFieldTypeConverter), typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(LookupData))]
[JsonSerializable(typeof(List<LookupListDto>))]
[JsonSerializable(typeof(List<CategoryDto>))]
[JsonSerializable(typeof(List<CustomFieldDto>))]
[JsonSerializable(typeof(ItemDefaultsDto))]
[JsonSerializable(typeof(ContactDefaultsDto))]
internal sealed partial class LookupJson : JsonSerializerContext;
