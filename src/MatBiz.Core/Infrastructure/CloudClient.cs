using MatCloud.Contract;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The calls of MatBiz to MatCloud: a thin wrapper around <see cref="MatCloudClient"/> (the copied contract) for the sign-in, the account and the general sync of the app <see cref="CloudApps.Biz"/>.
/// One instance per server and key. Only <see cref="Business.CloudService"/> and <see cref="Business.ServerDirectory"/> use it. No redirect is followed: the key goes to the MatCloud the person
/// named and to no other.
/// </summary>
internal sealed class CloudClient : IDisposable
{
    private static readonly Lazy<HttpMessageHandler> Shared = new(ServerHttp.NewHandler);

    private static HttpMessageHandler? _forTests;
    private static Func<TimeSpan, CancellationToken, Task>? _delayForTests;

    private readonly MatCloudClient _client;

    public CloudClient(string serverUrl, string? key) => _client = new MatCloudClient(serverUrl, key, ServerHttp.UserAgent, _forTests ?? Shared.Value);

    /// <summary>Tests: answers in place of MatCloud, and the wait between two questions of the sign-in (null: the network and the clock).</summary>
    internal static void UseHandlerForTests(HttpMessageHandler? handler, Func<TimeSpan, CancellationToken, Task>? delay = null) => (_forTests, _delayForTests) = (handler, delay);

    /// <summary>The wait between two questions whether the person has decided.</summary>
    public static Task DelayAsync(TimeSpan time, CancellationToken ct) => (_delayForTests ?? Task.Delay)(time, ct);

    public Task<DeviceLinkStart> StartLinkAsync(CancellationToken ct) =>
        _client.StartLinkAsync(new DeviceLinkRequest(DeviceName, AppInfo.PlatformName, AppInfo.Version, CloudApps.Biz), ct);

    public Task<DeviceLinkPollResponse> PollLinkAsync(string pollToken, CancellationToken ct) => _client.PollLinkAsync(pollToken, ct);

    public Task<DeviceLoginResponse?> RedeemHandoffAsync(DeviceHandoff handoff, CancellationToken ct) => _client.RedeemHandoffAsync(handoff, ct);

    public Task<AccountInfo> GetAccountAsync(CancellationToken ct) => _client.GetAccountAsync(ct);

    public Task LogoutAsync(CancellationToken ct) => _client.LogoutAsync(ct);

    public Task<SyncChangeSet> GetChangesAsync(long since, CancellationToken ct) => _client.GetChangesAsync(since, SyncContract.MaxBatchSize, ct);

    public Task<SyncPushResponse> PushAsync(IReadOnlyList<SyncItemDto> items, CancellationToken ct) => _client.PushAsync(new SyncPushRequest(items), ct);

    public void Dispose() => _client.Dispose();

    /// <summary>The name of this computer in the list of devices at MatCloud, which names the app beside it.</summary>
    private static string DeviceName => AppInfo.MachineName is { Length: > CloudContract.MaxDeviceNameLength } name ? name[..CloudContract.MaxDeviceNameLength] : AppInfo.MachineName;
}
