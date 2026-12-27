using System.Text.Json;
using System.Text.Json.Serialization;
using MatBiz.Contracts.Client;
using MatBiz.Contracts.Documents;
using MatBiz.Contracts.Invoicing;
using MatBiz.Contracts.Lists;
using MatBiz.Contracts.Purchasing;
using MatBiz.Contracts.Sales;

namespace MatBiz.Core.Infrastructure;

/// <summary>The JSON of the documents (the published program is trimmed). As in <see cref="MatBizJson"/> a word of an enum this client does not know becomes its first one.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, Converters = [typeof(TolerantEnumConverterFactory)])]
[JsonSerializable(typeof(DocumentDto))]
[JsonSerializable(typeof(DocumentInput))]
[JsonSerializable(typeof(DocumentChainDto))]
[JsonSerializable(typeof(DocumentActionInput))]
[JsonSerializable(typeof(SuccessorInput))]
[JsonSerializable(typeof(CounterInput))]
[JsonSerializable(typeof(QuoteToOrderInput))]
[JsonSerializable(typeof(PrepareInput))]
[JsonSerializable(typeof(PriceModeInput))]
[JsonSerializable(typeof(PriceModeResult))]
[JsonSerializable(typeof(InvoiceListItem))]
[JsonSerializable(typeof(PageResult<InvoiceListItem>))]
[JsonSerializable(typeof(InvoiceBalanceDto))]
[JsonSerializable(typeof(LineRequest))]
[JsonSerializable(typeof(DocumentLineInput))]
[JsonSerializable(typeof(DeliveryDto))]
[JsonSerializable(typeof(DeliveryInput))]
[JsonSerializable(typeof(OrderToDeliveryInput))]
[JsonSerializable(typeof(List<DocumentOpenQuantity>))]
[JsonSerializable(typeof(List<PaymentTermDto>))]
[JsonSerializable(typeof(InvoiceImportDto))]
internal sealed partial class DocumentJson : JsonSerializerContext;
