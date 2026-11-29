namespace Newsdata.Api.Exceptions;

/// <summary>
/// A real-time WebSocket stream failure
/// (see <see cref="Newsdata.Api.NewsDataApiWebSocket"/>).
///
/// <para>When the server explained the failure in an error response before
/// closing (<c>{"status":"error","results":{"message":...,"code":...}}</c>),
/// the message is the server's explanation, <see cref="ErrorCode"/> its code
/// (for example <c>Unauthorized</c> or <c>ServerError</c>) and
/// <see cref="ResponseBody"/> the raw response.</para>
/// </summary>
public class NewsdataWebSocketException : NewsdataException
{
    /// <summary>The raw error response the server sent before closing, or null when none.</summary>
    public string? ResponseBody { get; }

    /// <summary>
    /// The server's error code (<c>Unauthorized</c>, <c>ApiLimitExceeded</c>,
    /// <c>DeviceLimitExceeded</c>, <c>ServerError</c>, ...), or null when unknown.
    /// </summary>
    public string? ErrorCode { get; }

    public NewsdataWebSocketException(string message, Exception? cause = null)
        : this(message, cause, null, null) { }

    public NewsdataWebSocketException(
        string message, Exception? cause, string? responseBody, string? errorCode)
        : base(message, cause ?? new Exception(message))
    {
        ResponseBody = responseBody;
        ErrorCode = errorCode;
    }
}
