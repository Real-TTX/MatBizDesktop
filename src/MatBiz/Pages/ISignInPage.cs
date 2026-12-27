namespace MatBiz.Pages;

/// <summary>A page that signs this computer in somewhere, in the browser. Leaving it cancels the sign-in and asks nothing, so nobody comes back to it with "Zurück".</summary>
internal interface ISignInPage
{
    /// <summary>Somebody types an address or is in the browser: MatBiz must not end by itself now.</summary>
    bool IsInUse { get; }
}
