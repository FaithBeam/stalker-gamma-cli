namespace Stalker.Gamma.Services;

/// <summary>
/// A failure every other request would hit too, e.g. a Cloudflare challenge or DNS that can't
/// resolve hosts, so the install stops at once instead of retrying or going on to the next addon.
/// </summary>
public abstract class StopInstallException(string message, Exception? innerException = null)
    : Exception(message, innerException);
