namespace MatBiz.Core.Models;

/// <summary>
/// Somebody changed the record since the person read it, so nothing was saved. The cache has the record as it is now; a page shows the message with "Neu laden" and never overwrites by itself.
/// </summary>
public sealed class ConflictException(string message, object? current) : BusinessException(message)
{
    /// <summary>The record as the server has it now (the DTO of its kind); null when this client cannot read it.</summary>
    public object? Current { get; } = current;
}
