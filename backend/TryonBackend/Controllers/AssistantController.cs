using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using TryonBackend.DTOs;
using TryonBackend.Services;

namespace TryonBackend.Controllers;

[ApiController]
[Route("api/assistant")]
public sealed class AssistantController(
    ISarvamSpeechToTextService speechToText,
    IGeminiAssistantService gemini,
    IAssistantCatalogService catalog) : ControllerBase
{
    private const long MaximumAudioBytes = 20 * 1024 * 1024;
    private const long MaximumAudioRequestBytes = MaximumAudioBytes + 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    [HttpPost("chat")]
    public async Task<IActionResult> Chat(
        [FromBody] AssistantChatRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { message = "Message is required." });
        }

        var message = request.Message.Trim();
        var metadata = await catalog.GetMetadataAsync(cancellationToken);
        var previousRecommendations = await catalog.GetProductsByIdsAsync(
            request.Context?.PreviousProductIds,
            cancellationToken);
        AssistantIntentExtraction extraction;
        try
        {
            extraction = await gemini.ExtractIntentAsync(
                message,
                null,
                request.Context,
                metadata,
                cancellationToken,
                previousRecommendations);
        }
        catch (AssistantProviderException exception)
        {
            return ProviderFailure(exception);
        }

        var result = await catalog.ResolveAndSearchAsync(
            extraction,
            request.Context,
            metadata,
            cancellationToken,
            previousRecommendations);

        return await CreateResponseAsync(message, extraction, result, cancellationToken);
    }

    [HttpPost("audio")]
    [RequestSizeLimit(MaximumAudioRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaximumAudioRequestBytes)]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> ProcessAudio(
        [FromForm] AssistantAudioFormRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Audio is null || request.Audio.Length == 0)
        {
            return BadRequest(new { message = "A non-empty audio file is required." });
        }

        if (request.Audio.Length > MaximumAudioBytes)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                code = "audio_too_large",
                message = "Audio files must be 20 MB or smaller."
            });
        }

        using (var audioStream = request.Audio.OpenReadStream())
        {
            var duration = AudioDurationValidator.TryGetWaveDuration(audioStream);
            if (duration > AudioDurationValidator.MaximumDuration)
            {
                return BadRequest(new
                {
                    code = "audio_too_long",
                    message = "Audio must be 30 seconds or shorter."
                });
            }
        }

        AssistantConversationContext? context = null;
        if (!string.IsNullOrWhiteSpace(request.ContextJson))
        {
            if (request.ContextJson.Length > 5000)
            {
                return BadRequest(new { message = "Context is too large." });
            }

            try
            {
                context = JsonSerializer.Deserialize<AssistantConversationContext>(
                    request.ContextJson,
                    JsonOptions);
            }
            catch (JsonException)
            {
                return BadRequest(new { message = "ContextJson must contain valid assistant context JSON." });
            }
        }

        SpeechToTextResult transcription;
        try
        {
            transcription = await speechToText.TranscribeAsync(
                request.Audio,
                cancellationToken);
        }
        catch (AssistantProviderException exception)
        {
            return ProviderFailure(exception);
        }

        if (transcription.Transcript.Length > 2000)
        {
            return BadRequest(new { message = "The transcribed message is too long." });
        }

        var metadata = await catalog.GetMetadataAsync(cancellationToken);
        var previousRecommendations = await catalog.GetProductsByIdsAsync(
            context?.PreviousProductIds,
            cancellationToken);
        AssistantIntentExtraction extraction;
        try
        {
            extraction = await gemini.ExtractIntentAsync(
                transcription.Transcript,
                transcription.LanguageCode,
                context,
                metadata,
                cancellationToken,
                previousRecommendations);
        }
        catch (AssistantProviderException exception)
        {
            return ProviderFailure(exception);
        }

        var result = await catalog.ResolveAndSearchAsync(
            extraction,
            context,
            metadata,
            cancellationToken,
            previousRecommendations);

        return await CreateResponseAsync(
            transcription.Transcript,
            extraction,
            result,
            cancellationToken,
            transcription.Transcript);
    }

    private async Task<IActionResult> CreateResponseAsync(
        string customerMessage,
        AssistantIntentExtraction extraction,
        AssistantCatalogResult result,
        CancellationToken cancellationToken,
        string? transcript = null)
    {
        AssistantGeneratedResponse generatedResponse;
        try
        {
            generatedResponse = await gemini.GenerateReplyAsync(
                customerMessage,
                extraction,
                result,
                cancellationToken);
        }
        catch (AssistantProviderException exception)
        {
            return ProviderFailure(exception);
        }

        var productsById = result.Products.ToDictionary(product => product.ProductId);
        var rankedIds = generatedResponse.RecommendedProductIds
            .Where(productsById.ContainsKey)
            .Distinct()
            .ToArray();
        var products = rankedIds
            .Select(productId => productsById[productId])
            .ToArray();
        var language = result.Context.Language ?? "Unknown";
        var context = products.Length > 0
            ? result.Context with
            {
                PreviousProductIds = products
                    .Select(product => product.ProductId)
                    .ToArray()
            }
            : result.Context;
        return Ok(new AssistantChatResponse(
            generatedResponse.Reply,
            language,
            context,
            result.ClarificationRequired,
            result.TotalMatches,
            products,
            transcript));
    }

    private IActionResult ProviderFailure(AssistantProviderException exception)
    {
        var provider = exception.Provider;
        if (exception.ErrorCode == "not_configured")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "assistant_provider_not_configured",
                message = $"{provider} is not configured on this server."
            });
        }

        if (exception.ErrorCode == "invalid_audio_content_type")
        {
            return BadRequest(new
            {
                code = "invalid_audio_content_type",
                message = "The uploaded audio has an invalid content type."
            });
        }

        if (exception.Provider == "Sarvam" &&
            exception.ProviderStatusCode == HttpStatusCode.BadRequest)
        {
            return BadRequest(new
            {
                code = "audio_rejected",
                message = "Sarvam rejected the audio. Use a supported format and keep it to 30 seconds or shorter."
            });
        }

        if (exception.Provider == "Sarvam" &&
            exception.ProviderStatusCode == HttpStatusCode.RequestEntityTooLarge)
        {
            return StatusCode(StatusCodes.Status413PayloadTooLarge, new
            {
                code = "audio_too_large",
                message = "The audio request exceeds the 20 MB limit."
            });
        }

        if (exception.ProviderStatusCode == HttpStatusCode.TooManyRequests)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "assistant_provider_busy",
                message = provider == "Gemini"
                    ? "Gemini quota or request-rate limit was reached. Please try again shortly."
                    : $"{provider} is temporarily busy. Please try again shortly."
            });
        }

        if (provider == "Gemini" &&
            exception.ProviderStatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_authentication_failed",
                message = "Gemini authentication or API access was rejected. Check the server-side key permissions."
            });
        }

        if (provider == "Gemini" &&
            exception.ProviderStatusCode == HttpStatusCode.NotFound)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_model_unavailable",
                message = "The configured Gemini model or API endpoint was not found."
            });
        }

        if (provider == "Gemini" &&
            exception.ErrorCode == "unexpected_provider_response")
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_unexpected_provider_response",
                message = "Gemini returned an unexpected error response. Check server diagnostics."
            });
        }

        if (provider == "Gemini" &&
            exception.ProviderStatusCode == HttpStatusCode.BadRequest)
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_request_rejected",
                message = "Gemini rejected the request format."
            });
        }

        if (provider == "Gemini" &&
            exception.ErrorCode == "malformed_json")
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_malformed_response",
                message = "Gemini returned data that could not be read safely."
            });
        }

        if (provider == "Gemini" &&
            exception.ErrorCode == "invalid_response_shape")
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_response_shape_invalid",
                message = "Gemini did not return the expected structured data."
            });
        }

        if (provider == "Gemini" &&
            exception.ErrorCode == "response_text_missing")
        {
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code = "gemini_response_text_missing",
                message = "Gemini did not return usable intent data."
            });
        }

        if (provider == "Gemini" &&
            exception.ErrorCode is "invalid_budget" or "invalid_filter" or "invalid_slots")
        {
            var code = exception.ErrorCode switch
            {
                "invalid_budget" => "gemini_invalid_budget",
                "invalid_filter" => "gemini_invalid_filter",
                _ => "gemini_invalid_slots"
            };
            var message = exception.ErrorCode switch
            {
                "invalid_budget" => "Gemini returned inconsistent budget constraints.",
                "invalid_filter" => "Gemini returned a filter value that failed validation.",
                _ => "Gemini returned intent fields that failed validation."
            };
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                code,
                message
            });
        }

        if (exception.ErrorCode == "timeout" ||
            exception.ProviderStatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout)
        {
            return StatusCode(StatusCodes.Status504GatewayTimeout, new
            {
                code = "assistant_provider_timeout",
                message = $"{provider} did not respond in time."
            });
        }

        if (exception.ErrorCode == "unavailable")
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                code = "assistant_provider_unavailable",
                message = $"{provider} could not be reached."
            });
        }

        return StatusCode(StatusCodes.Status502BadGateway, new
        {
            code = "assistant_provider_error",
            message = $"{provider} could not process the request."
        });
    }
}
