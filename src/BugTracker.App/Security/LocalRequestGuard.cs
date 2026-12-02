namespace BugTracker.App.Security;

/// <summary>Refuses requests whose Host is not the loopback name (DNS rebinding), and every non-GET request that lacks <c>X-BugTracker: 1</c> (a cross-site form or simple request cannot set it).</summary>
public sealed class LocalRequestGuard(RequestDelegate next)
{
    public const string HeaderName = "X-BugTracker";

    public Task InvokeAsync(HttpContext context)
    {
        if (!IsLocalHost(context.Request.Host.Host) || (!HttpMethods.IsGet(context.Request.Method) && !HasHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        return next(context);
    }

    private static bool IsLocalHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1";

    private static bool HasHeader(HttpContext context)
        => context.Request.Headers[HeaderName].ToString() == "1";
}
