using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Items;

namespace MatBiz.Core.Infrastructure;

/// <summary>The JSON of the items and of what lies below them (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(ItemDto))]
[JsonSerializable(typeof(ItemInput))]
[JsonSerializable(typeof(ItemPriceInput))]
[JsonSerializable(typeof(List<ItemPriceDto>))]
[JsonSerializable(typeof(List<ItemImageDto>))]
internal sealed partial class ItemJson : JsonSerializerContext;
