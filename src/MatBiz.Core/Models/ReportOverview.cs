using MatBiz.Contracts.Reports;

namespace MatBiz.Core.Models;

/// <summary>The figures of a period with everything the page shows below them. What the person may not see, or did not come, is null.</summary>
public sealed record ReportOverview(SummaryDto Summary, SeriesDto? Revenue, IReadOnlyList<RankingRowDto>? Contacts, IReadOnlyList<RankingRowDto>? Items, IReadOnlyList<ViewDto>? Views)
{
    /// <summary>A part that belongs there did not come: the page says so instead of leaving it out without a word.</summary>
    public bool IsIncomplete { get; init; }
}
