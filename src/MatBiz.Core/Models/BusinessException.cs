namespace MatBiz.Core.Models;

/// <summary>
/// A rule of the business layer was not met (validation, permission, state). The message is German and meant for the
/// user; <see cref="Field"/> names the input it belongs to, so the UI can show it right there.
/// </summary>
public class BusinessException(string message, string? field = null) : Exception(message)
{
    public string? Field { get; } = field;

    /// <summary>The server was not reached, so it was not asked and did nothing: a draft can be kept on this computer instead.</summary>
    internal bool IsNotReached { get; init; }
}
