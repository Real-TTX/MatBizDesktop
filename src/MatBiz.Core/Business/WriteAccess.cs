using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>
/// Whether something can be changed now: the person has the right in the open company, and the server is there. The pages switch their buttons by it, and every service that writes asks it once
/// more itself (<see cref="Demand"/>): a button that was forgotten changes nothing.
/// </summary>
public static class WriteAccess
{
    /// <summary>The right is there and the server too.</summary>
    public static bool Has(string right) => Session.Can(right) && SyncService.CanWrite;

    /// <summary>The sentence for a right that is missing.</summary>
    public static string NoRight => T("Dafür fehlt dir das Recht.", "You don’t have the right to do that.");

    /// <summary>Refuses with the sentence a page shows.</summary>
    /// <exception cref="BusinessException">The right is missing, or the server is away.</exception>
    internal static void Demand(string right, WriteAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (!Session.Can(right))
        {
            throw new BusinessException(NoRight);
        }

        if (!SyncService.CanWrite)
        {
            throw attempt.Open is null ? ApiErrors.NotReached() : new BusinessException(ApiErrors.MaybeSaved);
        }
    }
}
