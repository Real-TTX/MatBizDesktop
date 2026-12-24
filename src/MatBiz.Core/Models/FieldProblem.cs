namespace MatBiz.Core.Models;

/// <summary>Something obvious that stands in the way of saving, found before the server is asked. The server checks everything itself all the same.</summary>
/// <param name="Field">The field, named as in the DTO (<c>email</c>).</param>
/// <param name="Message">What the person reads at it.</param>
public sealed record FieldProblem(string Field, string Message)
{
    /// <summary>Refuses with the first one.</summary>
    /// <exception cref="BusinessException">There is a problem.</exception>
    internal static void Demand(IReadOnlyList<FieldProblem> problems)
    {
        if (problems is [var first, ..])
        {
            throw new BusinessException(first.Message, first.Field);
        }
    }
}
