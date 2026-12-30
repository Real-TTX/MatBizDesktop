using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Reports;
using MatBiz.Core.Models;

namespace MatBiz.Core.Infrastructure;

/// <summary>The JSON of the reports (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(SummaryDto))]
[JsonSerializable(typeof(SeriesDto))]
[JsonSerializable(typeof(List<RankingRowDto>))]
[JsonSerializable(typeof(List<ViewDto>))]
[JsonSerializable(typeof(ReportResultDto))]
[JsonSerializable(typeof(ReportOverview))]
internal sealed partial class ReportJson : JsonSerializerContext;
