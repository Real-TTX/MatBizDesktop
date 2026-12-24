using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Contacts;

namespace MatBiz.Core.Infrastructure;

/// <summary>The JSON of the contacts and of what lies below them (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(ContactDto))]
[JsonSerializable(typeof(ContactInput))]
[JsonSerializable(typeof(AddressInput))]
[JsonSerializable(typeof(List<AddressDto>))]
[JsonSerializable(typeof(LinkInput))]
[JsonSerializable(typeof(List<ContactLinkDto>))]
[JsonSerializable(typeof(NoteInput))]
[JsonSerializable(typeof(List<NoteDto>))]
internal sealed partial class ContactJson : JsonSerializerContext;
