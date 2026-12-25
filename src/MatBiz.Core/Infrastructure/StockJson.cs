using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Stock;

namespace MatBiz.Core.Infrastructure;

/// <summary>The JSON of the stock (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(StockLevelDto))]
[JsonSerializable(typeof(StockSummaryDto))]
[JsonSerializable(typeof(PageResult<StockRowDto>))]
[JsonSerializable(typeof(Business.StockOverview))]
[JsonSerializable(typeof(LocationDto))]
[JsonSerializable(typeof(List<LocationDto>))]
[JsonSerializable(typeof(StocktakeDto))]
[JsonSerializable(typeof(MovementDto))]
[JsonSerializable(typeof(PageResult<MovementDto>))]
[JsonSerializable(typeof(PageResult<ReservationDto>))]
[JsonSerializable(typeof(BookingInput))]
[JsonSerializable(typeof(TransferInput))]
[JsonSerializable(typeof(CountInput))]
[JsonSerializable(typeof(ReorderInput))]
[JsonSerializable(typeof(StocktakeStartInput))]
[JsonSerializable(typeof(StocktakeCountsInput))]
[JsonSerializable(typeof(StockRevisionInput))]
internal sealed partial class StockJson : JsonSerializerContext;

/// <summary>The JSON of the purchasing beside its orders, which are documents (<see cref="DocumentJson"/>).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(SupplierConditionDto))]
[JsonSerializable(typeof(List<ExpectedOrderDto>))]
[JsonSerializable(typeof(ReceiptDto))]
[JsonSerializable(typeof(List<ReceiptDto>))]
[JsonSerializable(typeof(ReceiptInput))]
[JsonSerializable(typeof(ReceiptReverseInput))]
[JsonSerializable(typeof(ReorderProposalDto))]
[JsonSerializable(typeof(ReorderOrdersInput))]
[JsonSerializable(typeof(ReorderResultDto))]
internal sealed partial class PurchasingJson : JsonSerializerContext;
