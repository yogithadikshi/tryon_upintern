using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TryonBackend.DTOs;
using TryonBackend.Services;
using Xunit;

namespace TryonBackend.Tests;

public sealed class GeminiAssistantServiceTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ExtractIntentAsync_ReportsNonJsonProviderErrorWithoutLeakingBody()
    {
        const string providerBody = "<html>provider response must not be exposed</html>";
        using var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(providerBody)
        };
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Assistant:Gemini:ApiKey"] = "offline-test-key"
            })
            .Build();
        var service = new GeminiAssistantService(
            httpClient,
            configuration,
            NullLogger<GeminiAssistantService>.Instance);
        var metadata = new AssistantCatalogMetadata(
            Array.Empty<AssistantCatalogGender>(),
            Array.Empty<AssistantCatalogCategory>(),
            Array.Empty<string>(),
            Array.Empty<string>());

        var exception = await Assert.ThrowsAsync<AssistantProviderException>(() =>
            service.ExtractIntentAsync(
                "gold necklace",
                null,
                null,
                metadata,
                CancellationToken.None));

        Assert.Equal("unexpected_provider_response", exception.ErrorCode);
        Assert.DoesNotContain(providerBody, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GenerateReplyAsync_UsesVerifiedCatalogueResultsForNaturalReply()
    {
        var modelText = JsonSerializer.Serialize(new
        {
            reply = "Here are the closest silver designs; their weight is not listed.",
            recommendedProductIds = new[] { 27, 999, 27 }
        });
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new[] { new { text = modelText } }
                            }
                        }
                    }
                }),
                System.Text.Encoding.UTF8,
                "application/json")
        };
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);
        var product = new AssistantProductDto(
            27,
            "Silver Filigree Earrings",
            "SE-27",
            "Silver",
            1200m,
            "Filigree pattern with compact setting",
            46,
            "Female",
            "Earrings",
            null,
            Array.Empty<AssistantProductImageDto>());
        var result = new AssistantCatalogResult(
            new AssistantConversationContext { Language = "English" },
            new[] { product },
            1,
            false,
            null,
            true);

        var generatedReply = await service.GenerateReplyAsync(
            "I need something lightweight in silver",
            new AssistantIntentExtraction { Language = "English" },
            result,
            CancellationToken.None);

        Assert.Equal(
            "Here are the closest silver designs; their weight is not listed.",
            generatedReply.Reply);
        Assert.Equal(new[] { 27 }, generatedReply.RecommendedProductIds);
        using var requestDocument = JsonDocument.Parse(handler.RequestBody!);
        var prompt = requestDocument.RootElement
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        var requestContent = requestDocument.RootElement
            .GetProperty("contents")
            .EnumerateArray()
            .First()
            .GetProperty("parts")
            .EnumerateArray()
            .First()
            .GetProperty("text")
            .GetString();

        Assert.Contains("Do not search for a preference by exact word match", prompt);
        Assert.Contains("An upper budget is a ceiling", prompt);
        Assert.Contains("Silver Filigree Earrings", requestContent);
        using var requestContentDocument = JsonDocument.Parse(requestContent!);
        var candidate = requestContentDocument.RootElement
            .GetProperty("catalogueCandidates")[0];
        Assert.Equal(27, candidate.GetProperty("productId").GetInt32());
        Assert.Equal(
            "Filigree pattern with compact setting",
            candidate.GetProperty("description").GetString());
        Assert.True(requestDocument.RootElement
            .GetProperty("generationConfig")
            .GetProperty("responseSchema")
            .GetProperty("properties")
            .TryGetProperty("recommendedProductIds", out _));
    }

    [Fact]
    public async Task ExtractIntentAsync_NormalizesDuplicateUpperLimitFields()
    {
        using var response = CreateStructuredResponse(
            budgetAmount: 50000m,
            budgetMaximum: 50000m);
        using var httpClient = CreateHttpClient(response);
        var service = CreateService(httpClient);
        var metadata = CreateEmptyCatalog();

        var extraction = await service.ExtractIntentAsync(
            "I am looking for a gold necklace under ₹50,000.",
            null,
            null,
            metadata,
            CancellationToken.None);

        Assert.Equal("Necklace", extraction.Category);
        Assert.Equal("Gold", extraction.Metal);
        Assert.Null(extraction.BudgetAmount);
        Assert.Equal(50000m, extraction.BudgetMaximum);
        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
    }

    [Fact]
    public async Task ExtractIntentAsync_AcceptsCanonicalMaximumOnlyUpperLimit()
    {
        var responseExtraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = "English",
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetMaximum = 7000m
        };
        using var response = CreateStructuredResponse(responseExtraction);
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);

        var extraction = await service.ExtractIntentAsync(
            "give collection below 7 thousand",
            null,
            null,
            CreateEmptyCatalog(),
            CancellationToken.None);

        Assert.Null(extraction.BudgetAmount);
        Assert.Equal(7000m, extraction.BudgetMaximum);
        Assert.Null(extraction.BudgetMinimum);
        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
    }

    [Fact]
    public async Task ExtractIntentAsync_NormalizesBudgetAndUnmentionedContextEchoes()
    {
        var responseExtraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.Refinement,
            Language = "English",
            Gender = "Female",
            Category = "Necklace",
            CategoryNeedsClarification = true,
            Metal = "Gold",
            MetalNeedsClarification = true,
            Occasion = "birthday",
            Style = "simple",
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("comfort", "lightweight")
            ],
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetAmount = 200000m,
            BudgetMinimum = 0m,
            BudgetMaximum = 200000m
        };
        using var response = CreateStructuredResponse(responseExtraction);
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);
        var previousContext = new AssistantConversationContext
        {
            Occasion = "birthday",
            Style = "simple",
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("comfort", "lightweight")
            ],
            BudgetType = "upper_limit",
            BudgetMaximum = 20000m
        };

        var extraction = await service.ExtractIntentAsync(
            "show collections under 2,00,000",
            null,
            previousContext,
            CreateEmptyCatalog(),
            CancellationToken.None);
        var resolved = AssistantSlotResolver.Resolve(
            extraction,
            previousContext,
            CreateEmptyCatalog());

        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
        Assert.Null(extraction.Gender);
        Assert.Null(extraction.Category);
        Assert.False(extraction.CategoryNeedsClarification);
        Assert.Null(extraction.Metal);
        Assert.False(extraction.MetalNeedsClarification);
        Assert.Null(extraction.Occasion);
        Assert.Null(extraction.Style);
        Assert.Empty(extraction.CatalogTextCriteria);
        Assert.Null(extraction.BudgetAmount);
        Assert.Null(extraction.BudgetMinimum);
        Assert.Equal(200000m, extraction.BudgetMaximum);
        Assert.Equal("birthday", resolved.Context.Occasion);
        Assert.Equal("simple", resolved.Context.Style);
        Assert.Equal(
            previousContext.CatalogTextCriteria,
            resolved.Context.CatalogTextCriteria);
        Assert.Equal(200000m, resolved.Context.BudgetMaximum);

        using var requestDocument = JsonDocument.Parse(
            handler.RequestBody!);
        var systemInstruction = requestDocument.RootElement
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        Assert.Contains(
            "\"show collections under 2,00,000\" means budgetMentioned=true",
            systemInstruction,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractIntentAsync_PreservesFreeFormCatalogueCriteria()
    {
        var responseExtraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = "English",
            CatalogTextCriteriaMentioned = true,
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("colour", "blue"),
                new AssistantCatalogTextCriterion("comfort", "lightweight")
            ]
        };
        using var response = CreateStructuredResponse(responseExtraction);
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);

        var extraction = await service.ExtractIntentAsync(
            "Something lightweight that coordinates with my blue saree",
            null,
            null,
            CreateEmptyCatalog(),
            CancellationToken.None);

        Assert.True(extraction.CatalogTextCriteriaMentioned);
        Assert.Equal(
            new[]
            {
                new AssistantCatalogTextCriterion("colour", "blue"),
                new AssistantCatalogTextCriterion("comfort", "lightweight")
            },
            extraction.CatalogTextCriteria);
        using var requestDocument = JsonDocument.Parse(handler.RequestBody!);
        var criteriaProperties = requestDocument.RootElement
            .GetProperty("generationConfig")
            .GetProperty("responseSchema")
            .GetProperty("properties")
            .GetProperty("catalogTextCriteria")
            .GetProperty("items")
            .GetProperty("properties");

        Assert.True(criteriaProperties.TryGetProperty("aspect", out _));
        Assert.True(criteriaProperties.TryGetProperty("value", out _));
        Assert.True(criteriaProperties.TryGetProperty("exclude", out _));
        Assert.True(criteriaProperties.TryGetProperty("remove", out _));
    }

    [Fact]
    public async Task ExtractIntentAsync_NormalizesLegacyUpperLimitAmountField()
    {
        var responseExtraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = "English",
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetAmount = 7000m
        };
        using var response = CreateStructuredResponse(responseExtraction);
        using var httpClient = CreateHttpClient(response);
        var service = CreateService(httpClient);

        var extraction = await service.ExtractIntentAsync(
            "under 7k",
            null,
            null,
            CreateEmptyCatalog(),
            CancellationToken.None);

        Assert.Null(extraction.BudgetAmount);
        Assert.Equal(7000m, extraction.BudgetMaximum);
        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
    }

    public static IEnumerable<object[]> NaturalBudgetLanguageCases =>
    [
        new object[] { "give collection below 7 thousand", "English", "upper_limit", null!, null!, 7000m },
        new object[] { "show collections under 70,000", "English", "upper_limit", null!, null!, 70000m },
        new object[] { "My budget is 20000", "English", "upper_limit", null!, null!, 20000m },
        new object[] { "give collections below 7,000", "English", "upper_limit", null!, null!, 7000m },
        new object[] { "under 7000", "English", "upper_limit", null!, null!, 7000m },
        new object[] { "below ₹7,000", "English", "upper_limit", null!, null!, 7000m },
        new object[] { "less than seven thousand rupees", "English", "upper_limit", null!, null!, 7000m },
        new object[] { "maximum 10k", "English", "upper_limit", null!, null!, 10000m },
        new object[] { "Give me jewellery above 5,000", "English", "lower_limit", null!, 5000m, null! },
        new object[] { "Find something starting from 10k", "English", "lower_limit", null!, 10000m, null! },
        new object[] { "I don't want to spend more than fifteen thousand", "English", "upper_limit", null!, null!, 15000m },
        new object[] { "between 5k and 10k", "English", "range", null!, 5000m, 10000m },
        new object[] { "exactly ₹8,000", "English", "exact", 8000m, null!, null! },
        new object[] { "around 20 thousand", "English", "approximate", 20000m, null!, null! },
        new object[] { "7 hazaar se kam", "Hindi", "upper_limit", null!, null!, 7000m },
        new object[] { "सात हजार से कम", "Hindi", "upper_limit", null!, null!, 7000m },
        new object[] { "5 hazaar se zyada", "Hindi", "lower_limit", null!, 5000m, null! },
        new object[] { "7 aayiram kulla", "Tamil", "upper_limit", null!, null!, 7000m },
        new object[] { "ஐந்தாயிரத்துக்கு மேல்", "Tamil", "lower_limit", null!, 5000m, null! },
        new object[] { "enaku 1 lakh ku mela oru ring venum", "Tamil", "lower_limit", null!, 100000m, null! },
        new object[] { "ஏழாயிரத்துக்கு கீழே", "Tamil", "upper_limit", null!, null!, 7000m },
        new object[] { "தோராயமாக 2 லட்சம்", "Tamil", "approximate", 200000m, null!, null! },
        new object[] { "करीब दो लाख", "Hindi", "approximate", 200000m, null!, null! }
    ];

    [Theory]
    [MemberData(nameof(NaturalBudgetLanguageCases))]
    public async Task ExtractIntentAsync_AcceptsCanonicalBudgetShapesForCommonPhrases(
        string phrase,
        string language,
        string budgetType,
        decimal? amount,
        decimal? minimum,
        decimal? maximum)
    {
        var responseExtraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = language,
            BudgetMentioned = true,
            BudgetType = budgetType,
            BudgetAmount = amount,
            BudgetMinimum = minimum,
            BudgetMaximum = maximum
        };
        using var response = CreateStructuredResponse(responseExtraction);
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);

        var extraction = await service.ExtractIntentAsync(
            phrase,
            null,
            null,
            CreateEmptyCatalog(),
            CancellationToken.None);
        var context = AssistantSlotResolver.Resolve(
            extraction,
            null,
            CreateEmptyCatalog()).Context;

        Assert.Equal(language, extraction.Language);
        Assert.Equal("product_search", extraction.Intent);
        Assert.Equal(budgetType, extraction.BudgetType);
        Assert.Equal(amount, extraction.BudgetAmount);
        Assert.Equal(minimum, extraction.BudgetMinimum);
        Assert.Equal(maximum, extraction.BudgetMaximum);
        Assert.Null(extraction.Category);
        Assert.Null(extraction.Gender);
        Assert.Null(extraction.Metal);
        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
        using var requestDocument = JsonDocument.Parse(handler.RequestBody!);
        var systemInstruction = requestDocument.RootElement
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        var serializedInput = requestDocument.RootElement
            .GetProperty("contents")[0]
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        using var inputDocument = JsonDocument.Parse(serializedInput!);
        Assert.Equal(
            phrase,
            inputDocument.RootElement.GetProperty("customerMessage").GetString());
        Assert.Contains("lower_limit", systemInstruction, StringComparison.Ordinal);
        Assert.Contains("lakh/crore", systemInstruction, StringComparison.Ordinal);
        Assert.Contains("unqualified amount", systemInstruction, StringComparison.Ordinal);
        Assert.Contains("ku mela", systemInstruction, StringComparison.Ordinal);
        var budgetTypes = requestDocument.RootElement
            .GetProperty("generationConfig")
            .GetProperty("responseSchema")
            .GetProperty("properties")
            .GetProperty("budgetType")
            .GetProperty("enum")
            .EnumerateArray()
            .Select(value => value.GetString())
            .ToArray();
        Assert.Contains("lower_limit", budgetTypes);
        Assert.Contains("exact", budgetTypes);
        Assert.Equal(
            budgetType == "approximate" ? amount!.Value * 0.8m :
                budgetType == "exact" ? amount : minimum,
            context.BudgetMinimum);
        Assert.Equal(
            budgetType == "approximate" ? amount!.Value * 1.2m :
                budgetType == "exact" ? amount : maximum,
            context.BudgetMaximum);
    }

    [Fact]
    public async Task ExtractIntentAsync_RejectsConflictingUpperLimitMaximum()
    {
        using var response = CreateStructuredResponse(
            budgetAmount: 50000m,
            budgetMaximum: 50001m);
        using var httpClient = CreateHttpClient(response);
        var service = CreateService(httpClient);

        var exception = await Assert.ThrowsAsync<AssistantProviderException>(() =>
            service.ExtractIntentAsync(
                "I am looking for a gold necklace under ₹50,000.",
                null,
                null,
                CreateEmptyCatalog(),
                CancellationToken.None));

        Assert.Equal("invalid_budget", exception.ErrorCode);
    }

    private static HttpResponseMessage CreateStructuredResponse(
        decimal budgetAmount,
        decimal budgetMaximum)
    {
        var extraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            Language = "English",
            CategoryMentioned = true,
            Category = "Necklace",
            MetalMentioned = true,
            Metal = "Gold",
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetAmount = budgetAmount,
            BudgetMaximum = budgetMaximum
        };
        return CreateStructuredResponse(extraction);
    }

    private static HttpResponseMessage CreateStructuredResponse(
        AssistantIntentExtraction extraction)
    {
        var modelText = JsonSerializer.Serialize(extraction, JsonOptions);
        var body = JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        parts = new[] { new { text = modelText } }
                    }
                }
            }
        });

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                body,
                System.Text.Encoding.UTF8,
                "application/json")
        };
    }

    private static HttpClient CreateHttpClient(HttpResponseMessage response) =>
        new(new FixedResponseHandler(response))
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };

    private static GeminiAssistantService CreateService(HttpClient httpClient)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Assistant:Gemini:ApiKey"] = "offline-test-key"
            })
            .Build();

        return new GeminiAssistantService(
            httpClient,
            configuration,
            NullLogger<GeminiAssistantService>.Instance);
    }

    private static AssistantCatalogMetadata CreateEmptyCatalog() =>
        new(
            Array.Empty<AssistantCatalogGender>(),
            Array.Empty<AssistantCatalogCategory>(),
            Array.Empty<string>(),
            Array.Empty<string>());

    private sealed class FixedResponseHandler(HttpResponseMessage response)
        : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return response;
        }
    }

}
