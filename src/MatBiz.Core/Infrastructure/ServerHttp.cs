namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The one connection for every call to a MatBiz server (<see cref="Contracts.Client.MatBizClient"/>). No redirect is followed: the key goes to the server the person named and to no other.
/// </summary>
internal static class ServerHttp
{
    private static readonly Lazy<SocketsHttpHandler> Handler = new(NewHandler);
    private static readonly Lazy<HttpClient> Shared = new(() => Create(Handler.Value));
    private static readonly Lazy<HttpClient> Patient = new(() => Create(Handler.Value, UploadTime));

    /// <summary>A big file on a slow line takes longer than any other call.</summary>
    internal static readonly TimeSpan UploadTime = TimeSpan.FromMinutes(10);

    private static readonly AsyncLocal<RetryAfter?> Asked = new();

    private static readonly AsyncLocal<PageCount?> Counted = new();

    private static HttpClient? _forTests;

    public static HttpClient Client => _forTests ?? Shared.Value;

    /// <summary>The connection for sending files in place of <paramref name="client"/>: the same one, with more patience.</summary>
    public static HttpClient ForUploads(HttpClient client) => Shared.IsValueCreated && ReferenceEquals(client, Shared.Value) ? Patient.Value : client;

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

    /// <summary>From now on the calls of the caller note here how long a server asks to wait (<c>Retry-After</c>): <see cref="Contracts.Client.MatBizClient"/> does not pass the header on.</summary>
    public static RetryAfter WatchRetryAfter() => Asked.Value = new RetryAfter();

    /// <summary>From now on the calls of the caller note here how many pages a document has (<c>X-Page-Count</c> of its preview): <see cref="Contracts.Client.MatBizClient"/> does not pass the header on.</summary>
    public static PageCount WatchPageCount() => Counted.Value = new PageCount();

    internal static HttpClient Create(HttpMessageHandler handler, TimeSpan? time = null)
    {
        var client = new HttpClient(new HeaderReader(handler), disposeHandler: false) { Timeout = time ?? TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        return client;
    }

    /// <summary>How long the server asked to wait; null when it did not.</summary>
    internal sealed class RetryAfter
    {
        public TimeSpan? Time { get; set; }
    }

    /// <summary>The pages of the document the last picture is of; null when the server did not say.</summary>
    internal sealed class PageCount
    {
        public int? Pages { get; set; }
    }

    private sealed class HeaderReader(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (asked, counted) = (Asked.Value, Counted.Value);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (asked is not null && !response.IsSuccessStatusCode && response.Headers.RetryAfter is { } header)
            {
                // a moment is measured with the clock of the server: the one of this computer may be wrong
                asked.Time = header.Delta ?? header.Date - (response.Headers.Date ?? DateTimeOffset.UtcNow);
            }

            if (counted is not null && response.Headers.TryGetValues("X-Page-Count", out var pages) && int.TryParse(pages.First(), out var count) && count > 0)
            {
                counted.Pages = count;
            }

            return response;
        }
    }
}
