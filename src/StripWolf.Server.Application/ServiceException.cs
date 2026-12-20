namespace StripWolf.Server.Application;

/// <summary>
/// Why a use case refused a request. The values are the HTTP status codes the API adapters answer with (Spring's
/// <c>ResponseStatusException</c> in Komga), so the mapping in the adapters is a cast and stays exact.
/// </summary>
public enum ServiceError
{
    BadRequest = 400,
    Unauthorized = 401,
    Forbidden = 403,
    NotFound = 404,
    Conflict = 409,
    LengthRequired = 411,
    PayloadTooLarge = 413,
    UnsupportedMediaType = 415,
    UnprocessableEntity = 422,
    TooManyRequests = 429,
    BadGateway = 502,
    ServiceUnavailable = 503,
    InsufficientStorage = 507,
}

/// <summary>Thrown by the use cases (and the endpoints) to refuse a request; the API adapters turn it into an error answer</summary>
public sealed class ServiceException(ServiceError error, string? message = null) : Exception(message ?? DefaultMessage(error))
{
    public ServiceError Error { get; } = error;

    /// <summary>The HTTP status code of <see cref="Error"/></summary>
    public int Status => (int)Error;

    /// <summary>Response headers sent with the error body (e.g. <c>Upload-Offset</c>)</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>Which failure this is, for a caller that handles one kind (such as <see cref="Uploads.UploadService.NameTaken"/>); never sent</summary>
    public string? Code { get; init; }

    public static ServiceException NotFound(string? message = null) => new(ServiceError.NotFound, message);

    public static ServiceException BadRequest(string message) => new(ServiceError.BadRequest, message);

    public static ServiceException Forbidden() => new(ServiceError.Forbidden);

    /// <summary>The reason phrase of the status code, the message when none is given</summary>
    public static string DefaultMessage(ServiceError error) => error switch
    {
        ServiceError.BadRequest => "Bad Request",
        ServiceError.Unauthorized => "Unauthorized",
        ServiceError.Forbidden => "Forbidden",
        ServiceError.NotFound => "Not Found",
        ServiceError.Conflict => "Conflict",
        ServiceError.LengthRequired => "Length Required",
        ServiceError.PayloadTooLarge => "Content Too Large",
        ServiceError.UnsupportedMediaType => "Unsupported Media Type",
        ServiceError.UnprocessableEntity => "Unprocessable Content",
        ServiceError.TooManyRequests => "Too Many Requests",
        ServiceError.BadGateway => "Bad Gateway",
        ServiceError.ServiceUnavailable => "Service Unavailable",
        ServiceError.InsufficientStorage => "Insufficient Storage",
        _ => "Error",
    };
}
