using System.Net;

namespace BugTracker.Ado;

public sealed class AdoAuthenticationException : Exception
{
    public AdoAuthenticationException(string message) : base(message) { }
}

public sealed class AdoRequestException : Exception
{
    public HttpStatusCode? Status { get; }

    public AdoRequestException(string message, HttpStatusCode? status = null) : base(message)
    {
        Status = status;
    }
}
