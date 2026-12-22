using System.Text.RegularExpressions;

namespace MatBiz.Tests;

/// <summary>
/// Who may write in the workflow that builds and publishes MatBiz: installed versions take their update from its releases without asking, so no step that runs a
/// package, a build target or a test may hold a token that replaces them.
/// </summary>
public sealed class WorkflowTests
{
    private static readonly string Workflow = Repository.Read(".github", "workflows", "desktop.yml");

    /// <summary>What stands above the jobs holds for all of them.</summary>
    private static readonly string Top = Workflow[..Workflow.IndexOf("\njobs:\n", StringComparison.Ordinal)];

    private static readonly string[] Steps = Regex.Split(Workflow[Top.Length..], "\n      - ").Skip(1).ToArray();

    [Fact]
    public void Only_the_job_that_publishes_may_write()
    {
        Assert.Contains("\npermissions:\n  contents: read\n  packages: read", Top);
        var publish = Workflow.IndexOf("\n  publish:\n", StringComparison.Ordinal);
        var write = Assert.Single(Regex.Matches(Workflow, @":\s*write\b"));
        Assert.True(write.Index > publish, "a job that builds may write");
        Assert.DoesNotContain("dotnet ", Workflow[publish..]); // it runs no code of the solution
    }

    [Fact]
    public void The_token_reaches_only_the_steps_that_restore()
    {
        Assert.DoesNotMatch(@"_TOKEN:|secrets\.|github\.token", Top);
        static bool Restores(string step) => step.Contains("dotnet restore", StringComparison.Ordinal) || step.Contains("dotnet publish", StringComparison.Ordinal);
        Assert.Equal(4, Steps.Count(Restores)); // restore and publish, on Windows and on macOS
        Assert.All(Steps, step => Assert.Equal(Restores(step), step.Contains("NUGET_AUTH_TOKEN:", StringComparison.Ordinal)));

        var checkouts = Steps.Where(step => step.StartsWith("uses: actions/checkout@", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, checkouts.Count);
        Assert.All(checkouts, step => Assert.Contains("persist-credentials: false", step));
    }
}
