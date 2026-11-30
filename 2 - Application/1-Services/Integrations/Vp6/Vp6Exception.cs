using System.Net;

namespace _2___Application._1_Services.Integrations.Vp6;

public enum Vp6Error { Configuration, Authentication, Authorization, Timeout, Unavailable, InvalidResponse, RequestRejected }

// Never retain response bodies, request URLs, credentials or tokens in exceptions.
public sealed class Vp6Exception : Exception
{
    public Vp6Error Error { get; }
    public HttpStatusCode? StatusCode { get; }
    public HttpRequestError? TransportError { get; }
    public Vp6Exception(Vp6Error error, HttpStatusCode? statusCode = null, HttpRequestError? transportError = null)
        : base($"Falha na integração VP6: {error}.")
    {
        Error = error;
        StatusCode = statusCode;
        TransportError = transportError;
    }
}
