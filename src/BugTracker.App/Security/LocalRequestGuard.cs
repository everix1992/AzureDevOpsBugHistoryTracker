namespace BugTracker.App.Security;

/// <summary>Refuses requests whose Host is not the loopback name (DNS rebinding), and state-changing requests that lack the
/// custom <c>X-BugTracker</c> header (a cross-site form or simple request cannot set it).</summary>
public sealed class LocalRequestGuard(RequestDelegate next)
{
    public const string HeaderName = "X-BugTracker";

    public Task InvokeAsync(HttpContext context)
    {
        if (!IsLocalHost(context.Request.Host.Host) || (!IsSafeMethod(context.Request.Method) && !HasHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        return next(context);
    }

    private static bool IsLocalHost(string host)
        => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host == "127.0.0.1";

    private static bool IsSafeMethod(string method)
        => HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method);

    private static bool HasHeader(HttpContext context)
        => !string.IsNullOrEmpty(context.Request.Headers[HeaderName].ToString());
}
