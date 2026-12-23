namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The one connection for every call to a MatBiz server (<see cref="Contracts.Client.MatBizClient"/>). No redirect is followed: the key goes to the server the person named and to no other.
/// </summary>
internal static class ServerHttp
{
    private static readonly Lazy<HttpClient> Shared = new(() => Create(NewHandler()));

    private static HttpClient? _forTests;

    public static HttpClient Client => _forTests ?? Shared.Value;

    internal static SocketsHttpHandler NewHandler() => new() { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) };

    /// <summary>What the server reads in <c>User-Agent</c>: <c>MatBiz/42 (windows)</c>.</summary>
    public static string UserAgent => $"{AppInfo.ProductName}/{AppInfo.BuildNumber} ({(OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux")})";

    /// <summary>Tests: answers in place of the servers, also for the sign-in (null: the network).</summary>
    internal static HttpMessageHandler? HandlerForTests { get; private set; }

    /// <summary>Tests: the wait between two questions of the sign-in.</summary>
    internal static Func<TimeSpan, CancellationToken, Task>? DelayForTests { get; private set; }

    internal static void UseHandlerForTests(HttpMessageHandler? handler, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _forTests = handler is null ? null : Create(handler);
        (HandlerForTests, DelayForTests) = (handler, delay);
    }

    internal static HttpClient Create(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }
}
