using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TryonBackend.DTOs;
using TryonBackend.Services;
using Xunit;

namespace TryonBackend.Tests;

public sealed class AssistantNaturalLanguageRegressionTests
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private static readonly AssistantCatalogMetadata Catalog = new(
        new[]
        {
            new AssistantCatalogGender(71, "Male"),
            new AssistantCatalogGender(93, "Female")
        },
        new[]
        {
            new AssistantCatalogCategory(16, "Necklace"),
            new AssistantCatalogCategory(28, "Rings"),
            new AssistantCatalogCategory(46, "Earrings"),
            new AssistantCatalogCategory(55, "Bangle"),
            new AssistantCatalogCategory(56, "Bracelet"),
            new AssistantCatalogCategory(57, "Nose Pin"),
            new AssistantCatalogCategory(58, "Anklet"),
            new AssistantCatalogCategory(59, "Pendant")
        },
        new[] { "Gold", "Rose Gold", "Diamond", "Silver" },
        new[] { "Gold", "Rose Gold", "Diamond", "Silver" });

    public sealed record IntentCase(
        string Group,
        string InputForm,
        string Message,
        AssistantIntentExtraction Expected)
    {
        public override string ToString() => $"{Group}/{InputForm}: {Message}";
    }

    public sealed record FollowUpTurn(
        string Message,
        AssistantIntentExtraction ExpectedExtraction,
        AssistantConversationContext ExpectedContext);

    public sealed record ConversationCase(string Name, IReadOnlyList<FollowUpTurn> Turns)
    {
        public override string ToString() => Name;
    }

    public static IEnumerable<object[]> IntentRegressionCases =>
        GetIntentCases().Select(testCase => new object[] { testCase });

    public static IEnumerable<object[]> FollowUpConversationCases =>
        GetFollowUpConversations().Select(testCase => new object[] { testCase });

    [Fact]
    public void RegressionDataset_CoversRequestedBudgetsLanguagesAndFollowUps()
    {
        var cases = GetIntentCases().ToArray();

        Assert.True(cases.Count(testCase => testCase.Group == "below") >= 25);
        Assert.True(cases.Count(testCase => testCase.Group == "above") >= 25);
        Assert.True(cases.Count(testCase => testCase.Group == "range") >= 15);
        Assert.True(cases.Count(testCase => testCase.Group == "exact-or-approximate") >= 15);
        Assert.True(cases.Count(testCase => testCase.InputForm == "Tamil") >= 20);
        Assert.True(cases.Count(testCase => testCase.InputForm == "Tanglish") >= 20);
        Assert.Equal(4, GetFollowUpConversations().Count);
        Assert.Equal(20, GetFollowUpConversations().Sum(testCase => testCase.Turns.Count));
    }

    [Theory]
    [MemberData(nameof(IntentRegressionCases))]
    public async Task ExtractIntentAsync_ProcessesMockedNaturalLanguageRegressionCase(
        IntentCase testCase)
    {
        using var response = CreateStructuredResponse(testCase.Expected);
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);

        var extraction = await service.ExtractIntentAsync(
            testCase.Message,
            null,
            null,
            Catalog,
            CancellationToken.None);
        var resolution = AssistantSlotResolver.Resolve(extraction, null, Catalog);

        Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
        Assert.Equal(testCase.Expected.Intent, extraction.Intent);
        Assert.Equal(testCase.Expected.SearchMode, extraction.SearchMode);
        Assert.Equal(testCase.Expected.Language, extraction.Language);
        Assert.Equal(testCase.Expected.Gender, extraction.Gender);
        Assert.Equal(testCase.Expected.Category, extraction.Category);
        Assert.Equal(testCase.Expected.Metal, extraction.Metal);
        Assert.Equal(testCase.Expected.Occasion, extraction.Occasion);
        Assert.Equal(testCase.Expected.Style, extraction.Style);
        Assert.Equal(testCase.Expected.BudgetType, extraction.BudgetType);
        Assert.Equal(testCase.Expected.BudgetAmount, extraction.BudgetAmount);
        Assert.Equal(testCase.Expected.BudgetMinimum, extraction.BudgetMinimum);
        Assert.Equal(testCase.Expected.BudgetMaximum, extraction.BudgetMaximum);
        Assert.Equal(testCase.Expected.BudgetNeedsClarification, extraction.BudgetNeedsClarification);
        Assert.Equal(testCase.Expected.CatalogTextCriteria, extraction.CatalogTextCriteria);
        Assert.Equal(testCase.Expected.Category, resolution.Context.Category);
        Assert.Equal(testCase.Expected.Gender, resolution.Context.Gender);
        Assert.Equal(testCase.Expected.Metal, resolution.Context.Metal);
        Assert.Equal(testCase.Expected.Occasion, resolution.Context.Occasion);
        Assert.Equal(testCase.Expected.Style, resolution.Context.Style);
        var expectedContextBudgetMinimum = testCase.Expected.BudgetType switch
        {
            "exact" => testCase.Expected.BudgetAmount,
            "approximate" => testCase.Expected.BudgetAmount * 0.8m,
            _ => testCase.Expected.BudgetMinimum
        };
        var expectedContextBudgetMaximum = testCase.Expected.BudgetType switch
        {
            "exact" => testCase.Expected.BudgetAmount,
            "approximate" => testCase.Expected.BudgetAmount * 1.2m,
            _ => testCase.Expected.BudgetMaximum
        };
        Assert.Equal(expectedContextBudgetMinimum, resolution.Context.BudgetMinimum);
        Assert.Equal(expectedContextBudgetMaximum, resolution.Context.BudgetMaximum);
        Assert.Equal(
            testCase.Expected.BudgetType is
                "upper_limit" or "lower_limit" or "range" or "exact" or "approximate"
                    ? testCase.Expected.BudgetType
                    : null,
            resolution.Context.BudgetType);
        Assert.Equal(
            testCase.Expected.BudgetMentioned && testCase.Expected.BudgetNeedsClarification
                ? "budget"
                : null,
            resolution.ClarificationType);

        using var requestDocument = JsonDocument.Parse(handler.RequestBody!);
        var serializedInput = requestDocument.RootElement
            .GetProperty("contents")[0]
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        using var inputDocument = JsonDocument.Parse(serializedInput!);
        Assert.Equal(
            testCase.Message,
            inputDocument.RootElement.GetProperty("customerMessage").GetString());
    }

    [Theory]
    [MemberData(nameof(FollowUpConversationCases))]
    public async Task ExtractIntentAsync_ResolvesMockedFollowUpConversation(
        ConversationCase conversation)
    {
        AssistantConversationContext? context = null;

        foreach (var turn in conversation.Turns)
        {
            using var response = CreateStructuredResponse(turn.ExpectedExtraction);
            using var httpClient = CreateHttpClient(response);
            var service = CreateService(httpClient);
            var extraction = await service.ExtractIntentAsync(
                turn.Message,
                null,
                context,
                Catalog,
                CancellationToken.None);
            var resolution = AssistantSlotResolver.Resolve(
                extraction,
                context,
                Catalog);

            Assert.Null(AssistantIntentValidator.GetFailureCategory(extraction));
            Assert.Equal(turn.ExpectedExtraction.SearchMode, extraction.SearchMode);
            AssertContext(turn.ExpectedContext, resolution.Context);
            context = resolution.Context;
        }
    }

    [Theory]
    [InlineData("Tamil", "இங்கே உங்கள் கோரிக்கைக்கு பொருந்தும் வடிவங்கள்.")]
    [InlineData("Tanglish", "Idho unga request-ku match aagura designs.")]
    public async Task GenerateReplyAsync_UsesTamilOrTanglishFromDetectedLanguage(
        string inputForm,
        string expectedReply)
    {
        var modelText = JsonSerializer.Serialize(new
        {
            reply = expectedReply,
            recommendedProductIds = Array.Empty<int>()
        });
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
        using var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        var handler = new FixedResponseHandler(response);
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://generativelanguage.googleapis.com/")
        };
        var service = CreateService(httpClient);
        var extraction = new AssistantIntentExtraction
        {
            Intent = "conversation",
            SearchMode = AssistantSearchModes.None,
            Language = "Tamil"
        };
        var result = new AssistantCatalogResult(
            Context(language: "Tamil"),
            Array.Empty<AssistantProductDto>(),
            0,
            false,
            null,
            false);

        var generated = await service.GenerateReplyAsync(
            inputForm == "Tanglish" ? "Idho jewellery kaaminga" : "நகைகள் காட்டுங்கள்",
            extraction,
            result,
            CancellationToken.None);

        Assert.Equal(expectedReply, generated.Reply);
        using var requestDocument = JsonDocument.Parse(handler.RequestBody!);
        var input = requestDocument.RootElement
            .GetProperty("contents")[0]
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        using var inputDocument = JsonDocument.Parse(input!);
        Assert.Equal("Tamil", inputDocument.RootElement.GetProperty("language").GetString());
        var instruction = requestDocument.RootElement
            .GetProperty("systemInstruction")
            .GetProperty("parts")[0]
            .GetProperty("text")
            .GetString();
        Assert.Contains("If the customer used Tanglish, reply in natural Tanglish.", instruction);
        Assert.Contains("Reply naturally in the customer's language and script.", instruction);
    }

    private static IReadOnlyList<IntentCase> GetIntentCases()
    {
        var cases = new List<IntentCase>();

        cases.AddRange(
        [
            Budget("below", "English", "Show me rings below ₹50,000.", "upper_limit", maximum: 50000m, category: "Rings"),
            Budget("below", "English", "I want a necklace under ₹1 lakh.", "upper_limit", maximum: 100000m, category: "Necklace"),
            Budget("below", "English", "Show earrings costing less than ₹20,000.", "upper_limit", maximum: 20000m, category: "Earrings"),
            Budget("below", "English", "My budget is maximum ₹75,000.", "upper_limit", maximum: 75000m),
            Budget("below", "English", "Don't show anything above ₹30,000.", "upper_limit", maximum: 30000m),
            Budget("below", "English", "I can spend only ₹40,000.", "upper_limit", maximum: 40000m),
            Budget("below", "English", "Find jewellery within my ₹25,000 budget.", "upper_limit", maximum: 25000m),
            Budget("below", "English", "Keep the price below one lakh.", "upper_limit", maximum: 100000m),
            Budget("below", "English", "Nothing more than fifty thousand.", "upper_limit", maximum: 50000m),
            Budget("below", "English", "Show affordable necklaces under 80k.", "upper_limit", maximum: 80000m, category: "Necklace"),
            Budget("below", "Tamil", "₹50,000 க்குக் கீழே மோதிரங்கள் காட்டுங்கள்.", "upper_limit", maximum: 50000m, category: "Rings"),
            Budget("below", "Tamil", "ஒரு லட்சத்திற்குக் குறைவான நெக்லஸ் வேண்டும்.", "upper_limit", maximum: 100000m, category: "Necklace"),
            Budget("below", "Tamil", "₹20,000 க்கும் குறைவான காதணிகள் காட்டுங்கள்.", "upper_limit", maximum: 20000m, category: "Earrings"),
            Budget("below", "Tamil", "எனது அதிகபட்ச பட்ஜெட் ₹75,000.", "upper_limit", maximum: 75000m),
            Budget("below", "Tamil", "₹30,000 க்கு மேல் எதையும் காட்ட வேண்டாம்.", "upper_limit", maximum: 30000m),
            Budget("below", "Tamil", "என்னால் ₹40,000 மட்டுமே செலவு செய்ய முடியும்.", "upper_limit", maximum: 40000m),
            Budget("below", "Tamil", "25 ஆயிரத்துக்குள் நகைகள் காட்டுங்கள்.", "upper_limit", maximum: 25000m),
            Budget("below", "Tamil", "ஒரு லட்சத்துக்கு குறைவா காட்டுங்கள்.", "upper_limit", maximum: 100000m),
            Budget("below", "Tanglish", "50000 ku keela rings kaaminga.", "upper_limit", maximum: 50000m, category: "Rings"),
            Budget("below", "Tanglish", "1 lakh ku kammiya necklace venum.", "upper_limit", maximum: 100000m, category: "Necklace"),
            Budget("below", "Tanglish", "20000 vida kammiya earrings kaaminga.", "upper_limit", maximum: 20000m, category: "Earrings"),
            Budget("below", "Tanglish", "En maximum budget 75000 dhaan.", "upper_limit", maximum: 75000m),
            Budget("below", "Tanglish", "30000 ku mela edhuvum kaatadheenga.", "upper_limit", maximum: 30000m),
            Budget("below", "Tanglish", "En budget 40000 mattum dhaan.", "upper_limit", maximum: 40000m),
            Budget("below", "Tanglish", "25000 kulla jewellery kaaminga.", "upper_limit", maximum: 25000m),
            Budget("below", "Tanglish", "1 lakh ku keela necklace venum.", "upper_limit", maximum: 100000m, category: "Necklace"),
            Budget("below", "English", "Show collections under 70,000.", "upper_limit", maximum: 70000m),

            Budget("above", "English", "Show rings above ₹1 lakh.", "lower_limit", minimum: 100000m, category: "Rings"),
            Budget("above", "English", "I want necklaces costing more than ₹2 lakh.", "lower_limit", minimum: 200000m, category: "Necklace"),
            Budget("above", "English", "Show jewellery above ₹50,000.", "lower_limit", minimum: 50000m),
            Budget("above", "English", "Find premium jewellery above ₹3 lakh.", "lower_limit", minimum: 300000m),
            Budget("above", "English", "Don't show anything below ₹25,000.", "lower_limit", minimum: 25000m),
            Budget("above", "English", "Show gold necklaces more expensive than ₹1 lakh.", "lower_limit", minimum: 100000m, category: "Necklace", metal: "Gold"),
            Budget("above", "English", "I want something costing at least ₹75,000.", "lower_limit", minimum: 75000m),
            Budget("above", "Tamil", "ஒரு லட்சத்திற்கு மேல் உள்ள மோதிரங்கள் காட்டுங்கள்.", "lower_limit", minimum: 100000m, category: "Rings"),
            Budget("above", "Tamil", "இரண்டு லட்சத்திற்கு மேல் விலையுள்ள நெக்லஸ் வேண்டும்.", "lower_limit", minimum: 200000m, category: "Necklace"),
            Budget("above", "Tamil", "₹50,000 க்கு மேல் உள்ள நகைகள் காட்டுங்கள்.", "lower_limit", minimum: 50000m),
            Budget("above", "Tamil", "மூன்று லட்சத்திற்கு மேல் விலையுள்ள நகைகள் வேண்டும்.", "lower_limit", minimum: 300000m),
            Budget("above", "Tamil", "₹25,000 க்குக் கீழே எதையும் காட்ட வேண்டாம்.", "lower_limit", minimum: 25000m),
            Budget("above", "Tamil", "குறைந்தபட்சம் ₹75,000 விலையுள்ள நகைகள் காட்டுங்கள்.", "lower_limit", minimum: 75000m),
            Budget("above", "Tanglish", "1 lakh ku mela rings kaaminga.", "lower_limit", minimum: 100000m, category: "Rings"),
            Budget("above", "Tanglish", "2 lakh vida adhigama necklace venum.", "lower_limit", minimum: 200000m, category: "Necklace"),
            Budget("above", "Tanglish", "50000 ku mela jewellery kaaminga.", "lower_limit", minimum: 50000m),
            Budget("above", "Tanglish", "3 lakh ku mela premium jewellery venum.", "lower_limit", minimum: 300000m),
            Budget("above", "Tanglish", "25000 ku keela edhuvum kaatadheenga.", "lower_limit", minimum: 25000m),
            Budget("above", "Tanglish", "Minimum 75000 price irukura jewellery kaaminga.", "lower_limit", minimum: 75000m),
            Budget("above", "English", "Show necklaces starting at ₹60,000.", "lower_limit", minimum: 60000m, category: "Necklace"),
            Budget("above", "English", "Find rings priced at least ₹90,000.", "lower_limit", minimum: 90000m, category: "Rings"),
            Budget("above", "Tamil", "எண்பதாயிரத்துக்கு மேல் உள்ள நகைகள் காட்டுங்கள்.", "lower_limit", minimum: 80000m),
            Budget("above", "Tamil", "இரண்டு லட்சத்திற்கும் அதிகமான மோதிரங்கள் வேண்டும்.", "lower_limit", minimum: 200000m, category: "Rings"),
            Budget("above", "Tanglish", "75000 mela irukura rings kaaminga.", "lower_limit", minimum: 75000m, category: "Rings"),
            Budget("above", "Tanglish", "100000 vida adhigama jewellery venum.", "lower_limit", minimum: 100000m),

            Budget("range", "English", "Show rings between ₹20,000 and ₹50,000.", "range", minimum: 20000m, maximum: 50000m, category: "Rings"),
            Budget("range", "English", "Necklaces between ₹1 lakh and ₹2 lakh.", "range", minimum: 100000m, maximum: 200000m, category: "Necklace"),
            Budget("range", "English", "Show earrings in the ₹10,000–₹25,000 range.", "range", minimum: 10000m, maximum: 25000m, category: "Earrings"),
            Budget("range", "English", "My budget is between ₹50,000 and ₹1 lakh.", "range", minimum: 50000m, maximum: 100000m),
            Budget("range", "English", "Find jewellery from ₹30,000 to ₹80,000.", "range", minimum: 30000m, maximum: 80000m),
            Budget("range", "Tamil", "₹20,000 முதல் ₹50,000 வரை மோதிரங்கள் காட்டுங்கள்.", "range", minimum: 20000m, maximum: 50000m, category: "Rings"),
            Budget("range", "Tamil", "ஒரு லட்சம் முதல் இரண்டு லட்சம் வரை நெக்லஸ் வேண்டும்.", "range", minimum: 100000m, maximum: 200000m, category: "Necklace"),
            Budget("range", "Tamil", "₹10,000 முதல் ₹25,000 வரையிலான காதணிகள் காட்டுங்கள்.", "range", minimum: 10000m, maximum: 25000m, category: "Earrings"),
            Budget("range", "Tamil", "எனது பட்ஜெட் ₹50,000 முதல் ஒரு லட்சம் வரை.", "range", minimum: 50000m, maximum: 100000m),
            Budget("range", "Tamil", "முப்பதாயிரம் முதல் எண்பதாயிரம் வரை நகைகள் காட்டுங்கள்.", "range", minimum: 30000m, maximum: 80000m),
            Budget("range", "Tanglish", "20000 la irundhu 50000 varaikum rings kaaminga.", "range", minimum: 20000m, maximum: 50000m, category: "Rings"),
            Budget("range", "Tanglish", "1 lakh to 2 lakh kulla necklace venum.", "range", minimum: 100000m, maximum: 200000m, category: "Necklace"),
            Budget("range", "Tanglish", "10000 to 25000 range la earrings kaaminga.", "range", minimum: 10000m, maximum: 25000m, category: "Earrings"),
            Budget("range", "Tanglish", "En budget 50000 la irundhu 1 lakh varaikum.", "range", minimum: 50000m, maximum: 100000m),
            Budget("range", "Tanglish", "30000 lendhu 80000 varaikum jewellery venum.", "range", minimum: 30000m, maximum: 80000m),

            Budget("exact-or-approximate", "English", "Show me a ring for exactly ₹25,000.", "exact", amount: 25000m, category: "Rings"),
            Budget("exact-or-approximate", "English", "Find something around ₹30,000.", "approximate", amount: 30000m),
            Budget("exact-or-approximate", "English", "My budget is approximately ₹1 lakh.", "approximate", amount: 100000m),
            Budget("exact-or-approximate", "English", "Something close to ₹50,000.", "approximate", amount: 50000m),
            Budget("exact-or-approximate", "English", "I have exactly ₹75,000.", "upper_limit", maximum: 75000m),
            Budget("exact-or-approximate", "English", "I have around ₹2 lakh to spend.", "approximate", amount: 200000m),
            Budget("exact-or-approximate", "Tamil", "சரியாக ₹25,000 விலையுள்ள மோதிரம் காட்டுங்கள்.", "exact", amount: 25000m, category: "Rings"),
            Budget("exact-or-approximate", "Tamil", "₹30,000 அளவில் ஏதாவது காட்டுங்கள்.", "approximate", amount: 30000m),
            Budget("exact-or-approximate", "Tamil", "எனது பட்ஜெட் சுமார் ஒரு லட்சம்.", "approximate", amount: 100000m),
            Budget("exact-or-approximate", "Tamil", "₹50,000 அருகில் ஏதாவது காட்டுங்கள்.", "approximate", amount: 50000m),
            Budget("exact-or-approximate", "Tamil", "என்னிடம் சரியாக ₹75,000 உள்ளது.", "upper_limit", maximum: 75000m),
            Budget("exact-or-approximate", "Tanglish", "Exact ah 25000 price la ring kaaminga.", "exact", amount: 25000m, category: "Rings"),
            Budget("exact-or-approximate", "Tanglish", "30000 pakkathula edhavadhu kaaminga.", "approximate", amount: 30000m),
            Budget("exact-or-approximate", "Tanglish", "En budget approximately 1 lakh.", "approximate", amount: 100000m),
            Budget("exact-or-approximate", "Tanglish", "50000 range la edhavadhu venum.", "approximate", amount: 50000m),
            Budget("exact-or-approximate", "Tanglish", "En kitta exact ah 75000 dhaan irukku.", "upper_limit", maximum: 75000m),
            Budget("exact-or-approximate", "Tanglish", "Around 2 lakh budget la jewellery kaaminga.", "approximate", amount: 200000m),

            Product("preference", "English", "Show me traditional necklaces.", category: "Necklace", style: "traditional", criteria: [Criterion("design", "traditional")]),
            Product("preference", "English", "I want simple earrings.", category: "Earrings", style: "simple", criteria: [Criterion("design", "simple")]),
            Product("preference", "English", "Show me lightweight jewellery.", style: "lightweight", criteria: [Criterion("comfort", "lightweight")]),
            Product("preference", "English", "I need a heavy bridal necklace.", category: "Necklace", occasion: "bridal", style: "heavy", criteria: [Criterion("weight", "heavy"), Criterion("occasion", "bridal")]),
            Product("preference", "English", "Show modern rings.", category: "Rings", style: "modern", criteria: [Criterion("design", "modern")]),
            Product("preference", "English", "I prefer antique designs.", style: "antique", criteria: [Criterion("design", "antique")]),
            Product("preference", "English", "Show daily wear jewellery.", occasion: "daily wear", criteria: [Criterion("occasion", "daily wear")]),
            Product("preference", "English", "I want something unique.", style: "unique", criteria: [Criterion("design", "unique")]),
            Product("preference", "English", "Show me elegant jewellery.", style: "elegant", criteria: [Criterion("style", "elegant")]),
            Product("preference", "English", "I need a simple bracelet.", category: "Bracelet", style: "simple", criteria: [Criterion("design", "simple")]),
            Product("preference", "English", "I want temple jewellery.", criteria: [Criterion("design", "temple")]),
            Product("preference", "English", "Show me minimal designs.", style: "minimal", criteria: [Criterion("design", "minimal")]),
            Product("preference", "Tamil", "பாரம்பரிய நெக்லஸ்கள் காட்டுங்கள்.", category: "Necklace", style: "traditional", criteria: [Criterion("design", "traditional")]),
            Product("preference", "Tamil", "எளிமையான காதணிகள் வேண்டும்.", category: "Earrings", style: "simple", criteria: [Criterion("design", "simple")]),
            Product("preference", "Tamil", "எடை குறைவான நகைகள் வேண்டும்.", style: "lightweight", criteria: [Criterion("comfort", "lightweight")]),
            Product("preference", "Tamil", "கனமான திருமண நெக்லஸ் வேண்டும்.", category: "Necklace", occasion: "wedding", style: "heavy", criteria: [Criterion("weight", "heavy"), Criterion("occasion", "wedding")]),
            Product("preference", "Tamil", "நவீன மோதிரங்கள் காட்டுங்கள்.", category: "Rings", style: "modern", criteria: [Criterion("design", "modern")]),
            Product("preference", "Tamil", "பழமையான வடிவமைப்புகள் பிடிக்கும்.", style: "antique", criteria: [Criterion("design", "antique")]),
            Product("preference", "Tamil", "தினமும் அணியக்கூடிய நகைகள் காட்டுங்கள்.", occasion: "daily wear", criteria: [Criterion("occasion", "daily wear")]),
            Product("preference", "Tamil", "வித்தியாசமான வடிவமைப்பு வேண்டும்.", style: "unique", criteria: [Criterion("design", "unique")]),
            Product("preference", "Tamil", "அழகான எளிமையான நகைகள் காட்டுங்கள்.", style: "simple", criteria: [Criterion("design", "simple"), Criterion("style", "elegant")]),
            Product("preference", "Tanglish", "Traditional necklace kaaminga.", category: "Necklace", style: "traditional", criteria: [Criterion("design", "traditional")]),
            Product("preference", "Tanglish", "Simple earrings venum.", category: "Earrings", style: "simple", criteria: [Criterion("design", "simple")]),
            Product("preference", "Tanglish", "Lightweight jewellery venum.", style: "lightweight", criteria: [Criterion("comfort", "lightweight")]),
            Product("preference", "Tanglish", "Heavy bridal necklace venum.", category: "Necklace", occasion: "bridal", style: "heavy", criteria: [Criterion("weight", "heavy"), Criterion("occasion", "bridal")]),
            Product("preference", "Tanglish", "Modern rings kaaminga.", category: "Rings", style: "modern", criteria: [Criterion("design", "modern")]),
            Product("preference", "Tanglish", "Antique design pudikkum.", style: "antique", criteria: [Criterion("design", "antique")]),
            Product("preference", "Tanglish", "Daily wear jewellery kaaminga.", occasion: "daily wear", criteria: [Criterion("occasion", "daily wear")]),
            Product("preference", "Tanglish", "Unique design venum.", style: "unique", criteria: [Criterion("design", "unique")]),
            Product("preference", "Tanglish", "Elegant ah irukura jewellery venum.", style: "elegant", criteria: [Criterion("style", "elegant")]),
            Product("preference", "Tanglish", "Minimal design kaaminga.", style: "minimal", criteria: [Criterion("design", "minimal")]),

            Product("preference", "English", "Show me gold jewellery.", metal: "Gold"),
            Product("preference", "English", "I prefer silver earrings.", category: "Earrings", metal: "Silver"),
            Product("preference", "English", "Show rose gold rings.", category: "Rings", metal: "Rose Gold"),
            Product("preference", "English", "I want diamond necklaces.", category: "Necklace", metal: "Diamond"),
            Product("preference", "English", "Show oxidised silver jewellery.", metal: "Silver", criteria: [Criterion("design", "oxidised")]),
            Product("preference", "English", "Not gold, show silver.", metal: "Silver"),
            Product("preference", "English", "Change the metal to rose gold.", metal: "Rose Gold", searchMode: AssistantSearchModes.Refinement),
            Product("preference", "English", "I prefer gold over silver.", metal: "Gold"),
            Product("preference", "Tamil", "தங்க நகைகள் காட்டுங்கள்.", metal: "Gold"),
            Product("preference", "Tamil", "வெள்ளி காதணிகள் வேண்டும்.", category: "Earrings", metal: "Silver"),
            Product("preference", "Tamil", "ரோஸ் கோல்ட் மோதிரங்கள் காட்டுங்கள்.", category: "Rings", metal: "Rose Gold"),
            Product("preference", "Tamil", "வைர நெக்லஸ்கள் வேண்டும்.", category: "Necklace", metal: "Diamond"),
            Product("preference", "Tamil", "ஆக்சிடைஸ்டு சில்வர் நகைகள் காட்டுங்கள்.", metal: "Silver", criteria: [Criterion("design", "oxidised")]),
            Product("preference", "Tamil", "தங்கம் வேண்டாம், வெள்ளி காட்டுங்கள்.", metal: "Silver"),
            Product("preference", "Tanglish", "Gold jewellery kaaminga.", metal: "Gold"),
            Product("preference", "Tanglish", "Silver earrings venum.", category: "Earrings", metal: "Silver"),
            Product("preference", "Tanglish", "Rose gold rings kaaminga.", category: "Rings", metal: "Rose Gold"),
            Product("preference", "Tanglish", "Diamond necklace venum.", category: "Necklace", metal: "Diamond"),
            Product("preference", "Tanglish", "Oxidised silver jewellery kaaminga.", metal: "Silver", criteria: [Criterion("design", "oxidised")]),
            Product("preference", "Tanglish", "Gold vendaam, silver kaaminga.", metal: "Silver"),
            Product("preference", "Tanglish", "Rose gold ah maathunga.", metal: "Rose Gold", searchMode: AssistantSearchModes.Refinement),

            Product("preference", "English", "Show jewellery for men.", gender: "Male"),
            Product("preference", "English", "I want jewellery for women.", gender: "Female"),
            Product("preference", "English", "Show something for my wife.", gender: "Female"),
            Product("preference", "English", "I need a gift for my mother.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),
            Product("preference", "English", "Show rings for my husband.", category: "Rings", gender: "Male"),
            Product("preference", "English", "Something for a young girl.", gender: "Female"),
            Product("preference", "English", "I need a gift for my daughter.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),
            Product("preference", "Tamil", "ஆண்களுக்கான நகைகள் காட்டுங்கள்.", gender: "Male"),
            Product("preference", "Tamil", "பெண்களுக்கான நகைகள் வேண்டும்.", gender: "Female"),
            Product("preference", "Tamil", "என் மனைவிக்காக ஏதாவது காட்டுங்கள்.", gender: "Female"),
            Product("preference", "Tamil", "என் அம்மாவுக்கு பரிசாக ஏதாவது வேண்டும்.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),
            Product("preference", "Tamil", "என் கணவருக்கான மோதிரங்கள் காட்டுங்கள்.", category: "Rings", gender: "Male"),
            Product("preference", "Tamil", "என் மகளுக்கு பரிசு வேண்டும்.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),
            Product("preference", "Tanglish", "Gents jewellery kaaminga.", gender: "Male"),
            Product("preference", "Tanglish", "Ladies jewellery venum.", gender: "Female"),
            Product("preference", "Tanglish", "En wife ku edhavadhu kaaminga.", gender: "Female"),
            Product("preference", "Tanglish", "En amma ku gift venum.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),
            Product("preference", "Tanglish", "En husband ku rings kaaminga.", category: "Rings", gender: "Male"),
            Product("preference", "Tanglish", "En daughter ku gift venum.", gender: "Female", occasion: "gift", criteria: [Criterion("occasion", "gift")]),

            Product("preference", "English", "I need jewellery for my wedding.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "English", "Show birthday gift ideas.", occasion: "birthday", criteria: [Criterion("occasion", "birthday")]),
            Product("preference", "English", "Something for an anniversary.", occasion: "anniversary", criteria: [Criterion("occasion", "anniversary")]),
            Product("preference", "English", "I am attending a wedding.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "English", "Show something for a festival.", occasion: "festival", criteria: [Criterion("occasion", "festival")]),
            Product("preference", "English", "I need jewellery for daily office wear.", occasion: "office wear", criteria: [Criterion("occasion", "office wear")]),
            Product("preference", "English", "Suggest something for a family function.", occasion: "family function", criteria: [Criterion("occasion", "family function")]),
            Product("preference", "Tamil", "என் திருமணத்திற்கு நகைகள் வேண்டும்.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "Tamil", "பிறந்தநாள் பரிசுக்கு ஏற்ற நகைகள் காட்டுங்கள்.", occasion: "birthday", criteria: [Criterion("occasion", "birthday")]),
            Product("preference", "Tamil", "திருமண நாள் பரிசாக ஏதாவது வேண்டும்.", occasion: "anniversary", criteria: [Criterion("occasion", "anniversary")]),
            Product("preference", "Tamil", "நான் ஒரு திருமணத்திற்கு செல்கிறேன்.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "Tamil", "பண்டிகைக்கு ஏற்ற நகைகள் காட்டுங்கள்.", occasion: "festival", criteria: [Criterion("occasion", "festival")]),
            Product("preference", "Tamil", "அலுவலகத்திற்கு தினமும் அணிய நகைகள் வேண்டும்.", occasion: "office wear", criteria: [Criterion("occasion", "office wear")]),
            Product("preference", "Tanglish", "En wedding ku jewellery venum.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "Tanglish", "Birthday gift ku jewellery kaaminga.", occasion: "birthday", criteria: [Criterion("occasion", "birthday")]),
            Product("preference", "Tanglish", "Anniversary ku edhavadhu venum.", occasion: "anniversary", criteria: [Criterion("occasion", "anniversary")]),
            Product("preference", "Tanglish", "Naan wedding ku poren.", occasion: "wedding", criteria: [Criterion("occasion", "wedding")]),
            Product("preference", "Tanglish", "Festival ku suitable ah jewellery kaaminga.", occasion: "festival", criteria: [Criterion("occasion", "festival")]),
            Product("preference", "Tanglish", "Daily office wear ku jewellery venum.", occasion: "office wear", criteria: [Criterion("occasion", "office wear")]),

            Product("preference", "English", "Something matching a green saree.", criteria: [Criterion("coordination", "green saree")]),
            Product("preference", "English", "Show jewellery matching a red dress.", criteria: [Criterion("coordination", "red dress")]),
            Product("preference", "English", "I want something elegant for a silk saree.", style: "elegant", criteria: [Criterion("coordination", "silk saree"), Criterion("style", "elegant")]),
            Product("preference", "English", "Show gold jewellery for a maroon saree.", metal: "Gold", criteria: [Criterion("coordination", "maroon saree")]),
            Product("preference", "Tamil", "பச்சை நிற சேலைக்கு பொருத்தமான நகைகள் வேண்டும்.", criteria: [Criterion("coordination", "green saree")]),
            Product("preference", "Tamil", "சிவப்பு நிற உடைக்கு பொருத்தமான நகைகள் காட்டுங்கள்.", criteria: [Criterion("coordination", "red dress")]),
            Product("preference", "Tamil", "பட்டுச் சேலைக்கு அழகான நகைகள் வேண்டும்.", style: "elegant", criteria: [Criterion("coordination", "silk saree"), Criterion("style", "elegant")]),
            Product("preference", "Tanglish", "Green saree ku match aagura jewellery venum.", criteria: [Criterion("coordination", "green saree")]),
            Product("preference", "Tanglish", "Red dress ku matching jewellery kaaminga.", criteria: [Criterion("coordination", "red dress")]),
            Product("preference", "Tanglish", "Silk saree ku elegant jewellery venum.", style: "elegant", criteria: [Criterion("coordination", "silk saree"), Criterion("style", "elegant")]),
            Product("preference", "Tanglish", "Maroon saree ku gold jewellery kaaminga.", metal: "Gold", criteria: [Criterion("coordination", "maroon saree")]),

            Product("ambiguous", "English", "Show me something nice."),
            Product("ambiguous", "English", "I have a budget.", budgetMentioned: true, budgetType: "unclear", budgetNeedsClarification: true),
            Product("ambiguous", "English", "Show expensive jewellery.", criteria: [Criterion("price_preference", "expensive")]),
            Product("ambiguous", "English", "Not too costly.", criteria: [Criterion("price_preference", "affordable")]),
            Budget("ambiguous", "English", "Around 1 lakh.", "approximate", amount: 100000m),
            Budget("ambiguous", "Tanglish", "1 lakh ku mela.", "lower_limit", minimum: 100000m),
            Budget("ambiguous", "Tanglish", "1 lakh varaikum.", "upper_limit", maximum: 100000m),
            Budget("ambiguous", "Tanglish", "1 lakh irundhu 2 lakh varaikum.", "range", minimum: 100000m, maximum: 200000m),
            Budget("ambiguous", "Tanglish", "1 lakh dhaan.", "upper_limit", maximum: 100000m),
            Product("ambiguous", "English", "Show me 2 rings.", category: "Rings"),
            Product("ambiguous", "English", "Show 5 necklaces.", category: "Necklace"),
            Product("ambiguous", "English", "I don't know what I want.", intent: "conversation", searchMode: AssistantSearchModes.None),
            Product("ambiguous", "English", "Surprise me."),
            Product("ambiguous", "English", "Show me your best collection.")
        ]);

        return cases;
    }

    private static IReadOnlyList<ConversationCase> GetFollowUpConversations() =>
    [
        new ConversationCase(
            "Conversation A",
            [
                Turn("Show gold necklaces under ₹50,000.", Product(
                    "follow-up", "English", "Show gold necklaces under ₹50,000.",
                    category: "Necklace", metal: "Gold", budgetMentioned: true,
                    budgetType: "upper_limit", budgetMaximum: 50000m),
                    Context(category: "Necklace", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m)),
                Turn("Show something cheaper.", Product(
                    "follow-up", "English", "Show something cheaper.",
                    searchMode: AssistantSearchModes.Cheaper),
                    Context(category: "Necklace", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m)),
                Turn("Show something more expensive.", Product(
                    "follow-up", "English", "Show something more expensive.",
                    searchMode: AssistantSearchModes.MoreExpensive),
                    Context(category: "Necklace", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m)),
                Turn("Any other designs?", Product(
                    "follow-up", "English", "Any other designs?",
                    searchMode: AssistantSearchModes.Alternative),
                    Context(category: "Necklace", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m)),
                Turn("Show me more.", Product(
                    "follow-up", "English", "Show me more.",
                    searchMode: AssistantSearchModes.More),
                    Context(category: "Necklace", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m))
            ]),
        new ConversationCase(
            "Conversation B",
            [
                Turn("Enakku gold bracelet venum.", Product(
                    "follow-up", "Tamil", "Enakku gold bracelet venum.",
                    category: "Bracelet", metal: "Gold"),
                    Context(language: "Tamil", category: "Bracelet", metal: "Gold")),
                Turn("50000 ku keela kaaminga.", Product(
                    "follow-up", "Tamil", "50000 ku keela kaaminga.",
                    searchMode: AssistantSearchModes.Refinement, budgetMentioned: true,
                    budgetType: "upper_limit", budgetMaximum: 50000m),
                    Context(language: "Tamil", category: "Bracelet", metal: "Gold", budgetType: "upper_limit", budgetMaximum: 50000m)),
                Turn("Actually 1 lakh ku mela venum.", Product(
                    "follow-up", "Tamil", "Actually 1 lakh ku mela venum.",
                    searchMode: AssistantSearchModes.Refinement, budgetMentioned: true,
                    budgetType: "lower_limit", budgetMinimum: 100000m),
                    Context(language: "Tamil", category: "Bracelet", metal: "Gold", budgetType: "lower_limit", budgetMinimum: 100000m)),
                Turn("Silver la irukka?", Product(
                    "follow-up", "Tamil", "Silver la irukka?",
                    searchMode: AssistantSearchModes.Refinement, metal: "Silver"),
                    Context(language: "Tamil", category: "Bracelet", metal: "Silver", budgetType: "lower_limit", budgetMinimum: 100000m)),
                Turn("Vera design kaaminga.", Product(
                    "follow-up", "Tamil", "Vera design kaaminga.",
                    searchMode: AssistantSearchModes.Alternative),
                    Context(language: "Tamil", category: "Bracelet", metal: "Silver", budgetType: "lower_limit", budgetMinimum: 100000m))
            ]),
        new ConversationCase(
            "Conversation C",
            [
                Turn("Show jewellery for my wife.", Product(
                    "follow-up", "English", "Show jewellery for my wife.", gender: "Female"),
                    Context(gender: "Female")),
                Turn("She prefers traditional designs.", Product(
                    "follow-up", "English", "She prefers traditional designs.",
                    searchMode: AssistantSearchModes.Refinement, style: "traditional",
                    criteria: [Criterion("style", "traditional")]),
                    Context(gender: "Female", style: "traditional", criteria: [Criterion("style", "traditional")])),
                Turn("Keep the budget below ₹75,000.", Product(
                    "follow-up", "English", "Keep the budget below ₹75,000.",
                    searchMode: AssistantSearchModes.Refinement, budgetMentioned: true,
                    budgetType: "upper_limit", budgetMaximum: 75000m),
                    Context(gender: "Female", style: "traditional", criteria: [Criterion("style", "traditional")],
                        budgetType: "upper_limit", budgetMaximum: 75000m)),
                Turn("Actually, make it rose gold.", Product(
                    "follow-up", "English", "Actually, make it rose gold.",
                    searchMode: AssistantSearchModes.Refinement, metal: "Rose Gold"),
                    Context(gender: "Female", metal: "Rose Gold", style: "traditional",
                        criteria: [Criterion("style", "traditional")],
                        budgetType: "upper_limit", budgetMaximum: 75000m)),
                Turn("Show something simpler.", Product(
                    "follow-up", "English", "Show something simpler.",
                    searchMode: AssistantSearchModes.Refinement, style: "simple",
                    criteria: [Criterion("style", "simple")]),
                    Context(gender: "Female", metal: "Rose Gold", style: "simple",
                        criteria: [Criterion("style", "simple")],
                        budgetType: "upper_limit", budgetMaximum: 75000m))
            ]),
        new ConversationCase(
            "Conversation D",
            [
                Turn("Show me diamond rings.", Product(
                    "follow-up", "English", "Show me diamond rings.",
                    category: "Rings", metal: "Diamond"),
                    Context(category: "Rings", metal: "Diamond")),
                Turn("My budget is ₹1 lakh.", Product(
                    "follow-up", "English", "My budget is ₹1 lakh.",
                    searchMode: AssistantSearchModes.Refinement, budgetMentioned: true,
                    budgetType: "upper_limit", budgetMaximum: 100000m),
                    Context(category: "Rings", metal: "Diamond",
                        budgetType: "upper_limit", budgetMaximum: 100000m)),
                Turn("Something cheaper.", Product(
                    "follow-up", "English", "Something cheaper.",
                    searchMode: AssistantSearchModes.Cheaper),
                    Context(category: "Rings", metal: "Diamond",
                        budgetType: "upper_limit", budgetMaximum: 100000m)),
                Turn("Remove the budget restriction.", Product(
                    "follow-up", "English", "Remove the budget restriction.",
                    searchMode: AssistantSearchModes.Refinement, budgetMentioned: true,
                    budgetType: "clear"),
                    Context(category: "Rings", metal: "Diamond")),
                Turn("Show more designs.", Product(
                    "follow-up", "English", "Show more designs.",
                    searchMode: AssistantSearchModes.More),
                    Context(category: "Rings", metal: "Diamond"))
            ])
    ];

    private static FollowUpTurn Turn(
        string message,
        IntentCase testCase,
        AssistantConversationContext? expectedContext = null) =>
        new(message, testCase.Expected, expectedContext ?? Context());

    private static IntentCase Budget(
        string group,
        string inputForm,
        string message,
        string budgetType,
        decimal? minimum = null,
        decimal? maximum = null,
        decimal? amount = null,
        string? category = null,
        string? metal = null) =>
        Product(
            group,
            inputForm,
            message,
            category: category,
            metal: metal,
            budgetMentioned: true,
            budgetType: budgetType,
            budgetAmount: amount,
            budgetMinimum: minimum,
            budgetMaximum: maximum);

    private static IntentCase Product(
        string group,
        string inputForm,
        string message,
        string? category = null,
        string? metal = null,
        string? gender = null,
        string? occasion = null,
        string? style = null,
        IReadOnlyList<AssistantCatalogTextCriterion>? criteria = null,
        string searchMode = AssistantSearchModes.NewSearch,
        string intent = "product_search",
        bool budgetMentioned = false,
        string budgetType = "none",
        decimal? budgetAmount = null,
        decimal? budgetMinimum = null,
        decimal? budgetMaximum = null,
        bool budgetNeedsClarification = false)
    {
        criteria ??= Array.Empty<AssistantCatalogTextCriterion>();
        return new IntentCase(
            group,
            inputForm,
            message,
            new AssistantIntentExtraction
            {
                Intent = intent,
                SearchMode = searchMode,
                Language = inputForm is "Tamil" or "Tanglish" ? "Tamil" : "English",
                GenderMentioned = gender is not null,
                Gender = gender,
                CategoryMentioned = category is not null,
                Category = category,
                MetalMentioned = metal is not null,
                Metal = metal,
                OccasionMentioned = occasion is not null,
                Occasion = occasion,
                StyleMentioned = style is not null,
                Style = style,
                CatalogTextCriteriaMentioned = criteria.Count > 0,
                CatalogTextCriteria = criteria.ToList(),
                BudgetMentioned = budgetMentioned,
                BudgetType = budgetType,
                BudgetAmount = budgetAmount,
                BudgetMinimum = budgetMinimum,
                BudgetMaximum = budgetMaximum,
                BudgetNeedsClarification = budgetNeedsClarification
            });
    }

    private static AssistantCatalogTextCriterion Criterion(string aspect, string value) =>
        new(aspect, value);

    private static AssistantConversationContext Context(
        string? language = "English",
        string? gender = null,
        string? category = null,
        string? metal = null,
        string? occasion = null,
        string? style = null,
        IReadOnlyList<AssistantCatalogTextCriterion>? criteria = null,
        string? budgetType = null,
        decimal? budgetMinimum = null,
        decimal? budgetMaximum = null) =>
        new()
        {
            Language = language,
            Gender = gender,
            Category = category,
            Metal = metal,
            Occasion = occasion,
            Style = style,
            CatalogTextCriteria = criteria ?? Array.Empty<AssistantCatalogTextCriterion>(),
            BudgetType = budgetType,
            BudgetMinimum = budgetMinimum,
            BudgetMaximum = budgetMaximum
        };

    private static void AssertContext(
        AssistantConversationContext expected,
        AssistantConversationContext actual)
    {
        Assert.Equal(expected.Language, actual.Language);
        Assert.Equal(expected.Gender, actual.Gender);
        Assert.Equal(expected.Category, actual.Category);
        Assert.Equal(expected.Metal, actual.Metal);
        Assert.Equal(expected.Occasion, actual.Occasion);
        Assert.Equal(expected.Style, actual.Style);
        Assert.Equal(expected.BudgetType, actual.BudgetType);
        Assert.Equal(expected.BudgetMinimum, actual.BudgetMinimum);
        Assert.Equal(expected.BudgetMaximum, actual.BudgetMaximum);
        Assert.Equal(expected.CatalogTextCriteria, actual.CatalogTextCriteria);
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
            Content = new StringContent(body, Encoding.UTF8, "application/json")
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

    private sealed class FixedResponseHandler(HttpResponseMessage response)
        : HttpMessageHandler
    {
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            await ReadResponseAsync(request, cancellationToken);

        private async Task<HttpResponseMessage> ReadResponseAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return response;
        }
    }
}
