using System.ComponentModel.DataAnnotations;

namespace TryonBackend.DTOs;

public sealed record AssistantChatRequest(
    [Required, StringLength(2000, MinimumLength = 1)] string Message,
    AssistantConversationContext? Context = null
);

public sealed class AssistantAudioFormRequest
{
    public IFormFile? Audio { get; set; }
    public string? ContextJson { get; set; }
}

public sealed record AssistantConversationContext
{
    public string? Language { get; init; }
    public string? Gender { get; init; }
    public string? Category { get; init; }
    public string? Metal { get; init; }
    public string? Occasion { get; init; }
    public string? Style { get; init; }
    public IReadOnlyList<AssistantCatalogTextCriterion> CatalogTextCriteria { get; init; } =
        Array.Empty<AssistantCatalogTextCriterion>();
    public string? BudgetType { get; init; }
    public decimal? BudgetMinimum { get; init; }
    public decimal? BudgetMaximum { get; init; }
    public IReadOnlyList<int> PreviousProductIds { get; init; } = Array.Empty<int>();
}

public sealed record AssistantCatalogTextCriterion(
    string Aspect,
    string Value,
    bool Exclude = false,
    bool Remove = false
);

public sealed record AssistantProductImageDto(
    int ImageId,
    string ImagePath,
    bool IsPrimary,
    int DisplayOrder
);

public sealed record AssistantProductDto(
    int ProductId,
    string ProductName,
    string ItemCode,
    string MetalType,
    decimal? Price,
    string? Description,
    int GenderCategoryId,
    string Gender,
    string Category,
    string? PrimaryImage,
    IReadOnlyList<AssistantProductImageDto> Images
);

public sealed record AssistantChatResponse(
    string Reply,
    string Language,
    AssistantConversationContext Context,
    bool ClarificationRequired,
    int TotalMatches,
    IReadOnlyList<AssistantProductDto> Products,
    string? Transcript = null
);
