using System.Net;

namespace TryonBackend.Services;

public sealed class AssistantProviderException(
    string provider,
    string errorCode,
    HttpStatusCode? providerStatusCode = null,
    Exception? innerException = null)
    : Exception($"{provider} provider request failed ({errorCode}).", innerException)
{
    public string Provider { get; } = provider;
    public string ErrorCode { get; } = errorCode;
    public HttpStatusCode? ProviderStatusCode { get; } = providerStatusCode;
}
