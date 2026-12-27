using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Home;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Notifications;
using MatBiz.Contracts.Records;
using MatBiz.Contracts.Shell;
using MatBiz.Contracts.Todos;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The JSON of the menu, "Heute", the points and the search (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.
/// </summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(MenuDto))]
[JsonSerializable(typeof(HomeDto))]
[JsonSerializable(typeof(TodoDto))]
[JsonSerializable(typeof(SearchResultDto))]
[JsonSerializable(typeof(NotificationDto))]
[JsonSerializable(typeof(PageResult<NotificationDto>))]
internal sealed partial class ShellJson : JsonSerializerContext;
