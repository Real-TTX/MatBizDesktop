namespace MatBiz.Core.Models;

/// <summary>How a kind of document is printed on this computer.</summary>
public sealed record DocumentPrinting
{
    /// <summary>The kind, as the server calls it (<c>invoicing.invoice</c>).</summary>
    public required string Type { get; init; }

    /// <summary>The printer; null: MatBiz asks, and takes the usual one.</summary>
    public string? Printer { get; init; }

    /// <summary>The paper source, as the printer calls it; null: the printer decides.</summary>
    public string? Source { get; init; }

    public int Copies { get; init; } = 1;

    /// <summary>"Beim Ausstellen drucken".</summary>
    public bool WhenIssued { get; init; }
}

/// <summary>How labels are printed on this computer.</summary>
public sealed record LabelPrinting
{
    /// <summary>The printer; null: none is chosen yet.</summary>
    public string? Printer { get; init; }

    /// <summary>The format (<see cref="Business.LabelFormat.Key"/>).</summary>
    public string? Format { get; init; }
}

/// <summary>A folder of this computer whose files go to one company as invoices of suppliers.</summary>
public sealed record InboxFolder
{
    public required Guid Connection { get; init; }

    public required Guid Company { get; init; }

    public string Path { get; init; } = "";

    public bool IsOn { get; init; }
}
