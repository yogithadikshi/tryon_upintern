using System.Net.Http.Headers;
using System.Text.Json;

namespace TryonBackend.Services;

public interface ISarvamSpeechToTextService
{
    Task<SpeechToTextResult> TranscribeAsync(
        IFormFile audio,
        CancellationToken cancellationToken);
}

public sealed record SpeechToTextResult(string Transcript, string? LanguageCode);

public sealed class SarvamSpeechToTextService(
    HttpClient httpClient,
    IConfiguration configuration) : ISarvamSpeechToTextService
{
    public async Task<SpeechToTextResult> TranscribeAsync(
        IFormFile audio,
        CancellationToken cancellationToken)
    {
        var apiKey = configuration["Assistant:Sarvam:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new AssistantProviderException("Sarvam", "not_configured");
        }

        await using var audioStream = audio.OpenReadStream();
        using var multipart = new MultipartFormDataContent();
        using var fileContent = new StreamContent(audioStream);
        if (string.IsNullOrWhiteSpace(audio.ContentType))
        {
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        }
        else if (MediaTypeHeaderValue.TryParse(audio.ContentType, out var contentType))
        {
            fileContent.Headers.ContentType = contentType;
        }
        else
        {
            throw new AssistantProviderException("Sarvam", "invalid_audio_content_type");
        }

        multipart.Add(fileContent, "file", Path.GetFileName(audio.FileName));
        multipart.Add(new StringContent("saaras:v4"), "model");
        multipart.Add(new StringContent("transcribe"), "mode");
        multipart.Add(new StringContent("unknown"), "language_code");

        using var request = new HttpRequestMessage(HttpMethod.Post, "speech-to-text")
        {
            Content = multipart
        };
        request.Headers.Add("api-subscription-key", apiKey);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new AssistantProviderException("Sarvam", "unavailable", innerException: exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AssistantProviderException("Sarvam", "timeout", innerException: exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new AssistantProviderException(
                    "Sarvam",
                    "request_rejected",
                    response.StatusCode);
            }

            await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            JsonDocument document;
            try
            {
                document = await JsonDocument.ParseAsync(
                    responseStream,
                    cancellationToken: cancellationToken);
            }
            catch (JsonException exception)
            {
                throw new AssistantProviderException(
                    "Sarvam",
                    "invalid_response",
                    innerException: exception);
            }

            using (document)
            {
                try
                {
                    var transcript = document.RootElement.TryGetProperty("transcript", out var transcriptElement)
                        ? transcriptElement.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(transcript))
                    {
                        throw new JsonException("Sarvam returned no transcript.");
                    }

                    var languageCode = document.RootElement.TryGetProperty("language_code", out var languageElement)
                        ? languageElement.GetString()
                        : null;

                    return new SpeechToTextResult(transcript, languageCode);
                }
                catch (InvalidOperationException exception)
                {
                    throw new AssistantProviderException(
                        "Sarvam",
                        "invalid_response",
                        innerException: exception);
                }
                catch (JsonException exception)
                {
                    throw new AssistantProviderException(
                        "Sarvam",
                        "invalid_response",
                        innerException: exception);
                }
            }
        }
    }
}
