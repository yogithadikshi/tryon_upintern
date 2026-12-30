using System.Linq.Expressions;
using TryonBackend.DTOs;
using TryonBackend.Models;

namespace TryonBackend.Services;

public sealed record AssistantSlotResolution(
    AssistantConversationContext Context,
    IReadOnlyList<int> GenderIds,
    int? CategoryId,
    IReadOnlyList<string> ProductMetalValues,
    string? ClarificationType
);

public static class AssistantSlotResolver
{
    public static AssistantSlotResolution Resolve(
        AssistantIntentExtraction extraction,
        AssistantConversationContext? previousContext,
        AssistantCatalogMetadata metadata,
        IReadOnlyList<AssistantProductDto>? previousRecommendations = null)
    {
        var effectivePreviousContext =
            extraction.Intent == "product_search" &&
            extraction.SearchMode == AssistantSearchModes.NewSearch
                ? null
                : previousContext;
        previousRecommendations ??= Array.Empty<AssistantProductDto>();
        var language = NormalizeLanguage(extraction.Language) ??
            NormalizeLanguage(previousContext?.Language);

        var gender = NormalizeGender(effectivePreviousContext?.Gender);
        var genderNeedsClarification =
            effectivePreviousContext?.Gender is not null && gender is null;
        if (extraction.GenderMentioned)
        {
            gender = NormalizeGender(extraction.Gender);
            genderNeedsClarification = false;
        }

        var genderIds = gender is null
            ? Array.Empty<int>()
            : metadata.Genders
                .Where(x => CatalogGenderMatches(x.Name, gender))
                .Select(x => x.Id)
                .ToArray();

        var previousCategory = ResolveCategory(effectivePreviousContext?.Category, metadata);
        var category = previousCategory?.Name;
        var categoryId = previousCategory?.Id;
        var categoryNeedsClarification =
            effectivePreviousContext?.Category is not null && previousCategory is null;

        if (extraction.CategoryMentioned)
        {
            var match = ResolveCategory(extraction.Category, metadata);
            category = match?.Name;
            categoryId = match?.Id;
            categoryNeedsClarification = extraction.CategoryNeedsClarification ||
                (!string.IsNullOrWhiteSpace(extraction.Category) && match is null);
            if (categoryNeedsClarification)
            {
                category = null;
                categoryId = null;
            }
        }

        var previousMetal = NormalizeMetal(effectivePreviousContext?.Metal);
        var metal = previousMetal;
        var metalNeedsClarification = effectivePreviousContext?.Metal is not null &&
            (previousMetal is null || !CatalogueHasMetal(previousMetal, metadata));
        var productMetalValues = previousMetal is null
            ? Array.Empty<string>()
            : GetProductMetalValues(previousMetal, metadata);

        if (extraction.MetalMentioned)
        {
            metal = NormalizeMetal(extraction.Metal);
            productMetalValues = metal is null
                ? Array.Empty<string>()
                : GetProductMetalValues(metal, metadata);
            metalNeedsClarification = extraction.MetalNeedsClarification ||
                metal is null ||
                !CatalogueHasMetal(metal, metadata);
            if (metalNeedsClarification)
            {
                metal = null;
                productMetalValues = Array.Empty<string>();
            }
        }
        else if (metalNeedsClarification)
        {
            metal = null;
            productMetalValues = Array.Empty<string>();
        }

        var budgetMinimum = effectivePreviousContext?.BudgetMinimum;
        var budgetMaximum = effectivePreviousContext?.BudgetMaximum;
        var budgetType = effectivePreviousContext?.BudgetType;
        var budgetNeedsClarification = !IsValidBudget(
            budgetMinimum,
            budgetMaximum,
            budgetType);
        if (!IsValidBudget(budgetMinimum, budgetMaximum, budgetType))
        {
            budgetMinimum = null;
            budgetMaximum = null;
            budgetType = null;
        }

        if (extraction.BudgetMentioned)
        {
            (budgetMinimum, budgetMaximum, var budgetIsValid) = ResolveBudget(extraction);
            budgetNeedsClarification = !budgetIsValid || extraction.BudgetNeedsClarification;
            if (budgetNeedsClarification)
            {
                budgetMinimum = null;
                budgetMaximum = null;
                budgetType = null;
            }
            else
            {
                budgetType = extraction.BudgetType.Trim().ToLowerInvariant() switch
                {
                    "lower_limit" or "upper_limit" or "range" or "exact" or "approximate" =>
                        extraction.BudgetType.Trim().ToLowerInvariant(),
                    _ => null
                };

            }

        }

        var occasion = NormalizeContextValue(effectivePreviousContext?.Occasion);
        if (extraction.OccasionMentioned)
        {
            occasion = NormalizeContextValue(extraction.Occasion);
        }

        var style = NormalizeContextValue(effectivePreviousContext?.Style);
        if (extraction.StyleMentioned)
        {
            style = NormalizeContextValue(extraction.Style);
        }

        var catalogTextCriteria = (effectivePreviousContext?.CatalogTextCriteria ??
                Array.Empty<AssistantCatalogTextCriterion>())
            .Where(IsValidCatalogTextCriterion)
            .ToList();
        if (extraction.CatalogTextCriteriaMentioned)
        {
            var updatedAspects = extraction.CatalogTextCriteria
                .Select(criterion => criterion.Aspect.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            catalogTextCriteria.RemoveAll(existing =>
                updatedAspects.Contains(existing.Aspect, StringComparer.OrdinalIgnoreCase));

            foreach (var criterion in extraction.CatalogTextCriteria)
            {
                if (!criterion.Remove && !string.IsNullOrWhiteSpace(criterion.Value))
                {
                    catalogTextCriteria.Add(new AssistantCatalogTextCriterion(
                        criterion.Aspect.Trim(),
                        criterion.Value.Trim(),
                        criterion.Exclude));
                }
            }
        }

        if (extraction.SearchMode == AssistantSearchModes.Similar)
        {
            if (!extraction.GenderMentioned && gender is null)
            {
                var commonGender = GetCommonRecommendationValue(
                    previousRecommendations,
                    product => NormalizeRecommendationGender(product.Gender));
                if (commonGender is not null)
                {
                    gender = commonGender;
                    genderIds = metadata.Genders
                        .Where(x => CatalogGenderMatches(x.Name, gender))
                        .Select(x => x.Id)
                        .ToArray();
                }
            }

            if (!extraction.CategoryMentioned && category is null)
            {
                var commonCategory = GetCommonRecommendationValue(
                    previousRecommendations,
                    product => product.Category);
                var commonCategoryMatch = ResolveCategory(commonCategory, metadata);
                if (commonCategoryMatch is not null)
                {
                    category = commonCategoryMatch.Name;
                    categoryId = commonCategoryMatch.Id;
                }
            }

            if (!extraction.MetalMentioned && metal is null)
            {
                var commonMetal = GetCommonRecommendationValue(
                    previousRecommendations,
                    product => CanonicalMetal(product.MetalType));
                if (commonMetal is not null)
                {
                    metal = commonMetal;
                    productMetalValues = GetProductMetalValues(commonMetal, metadata);
                }
            }
        }

        var clarificationType = language is null
            ? "language"
            : genderNeedsClarification
                ? "gender"
                : categoryNeedsClarification
                    ? "category"
                    : metalNeedsClarification
                        ? "metal"
                        : budgetNeedsClarification
                            ? "budget"
                            : null;

        var context = new AssistantConversationContext
        {
            Language = language,
            Gender = gender,
            Category = category,
            Metal = metal,
            Occasion = occasion,
            Style = style,
            CatalogTextCriteria = catalogTextCriteria.ToArray(),
            BudgetType = budgetType,
            BudgetMinimum = budgetMinimum,
            BudgetMaximum = budgetMaximum,
            PreviousProductIds = effectivePreviousContext?.PreviousProductIds
                .Where(id => id > 0)
                .Distinct()
                .Take(20)
                .ToArray() ?? Array.Empty<int>()
        };

        return new AssistantSlotResolution(
            context,
            genderIds,
            categoryId,
            productMetalValues,
            clarificationType);
    }

    public static Expression<Func<Product, bool>> BuildBudgetPredicate(
        decimal? minimum,
        decimal? maximum) =>
        product =>
            (!minimum.HasValue && !maximum.HasValue) ||
            (product.Price.HasValue &&
             (!minimum.HasValue || product.Price.Value >= minimum.Value) &&
             (!maximum.HasValue || product.Price.Value <= maximum.Value));

    public static Expression<Func<Product, bool>> BuildCheaperThanPredicate(
        decimal referencePrice) =>
        product => product.Price.HasValue && product.Price.Value < referencePrice;

    public static Expression<Func<Product, bool>> BuildMoreExpensiveThanPredicate(
        decimal referencePrice) =>
        product => product.Price.HasValue && product.Price.Value > referencePrice;

    public static Expression<Func<Product, bool>> BuildProductExclusionPredicate(
        IReadOnlyList<int> excludedProductIds) =>
        product => !excludedProductIds.Contains(product.ProductId);

    public static Expression<Func<Product, bool>> BuildCatalogTextPredicate(
        AssistantCatalogTextCriterion criterion) =>
        criterion.Exclude
            ? product =>
                !product.ProductName.Contains(criterion.Value) &&
                (product.Description == null ||
                 !product.Description.Contains(criterion.Value))
            : product =>
                product.ProductName.Contains(criterion.Value) ||
                (product.Description != null &&
                 product.Description.Contains(criterion.Value));

    private static (decimal? Minimum, decimal? Maximum, bool IsValid) ResolveBudget(
        AssistantIntentExtraction extraction)
    {
        switch (extraction.BudgetType.Trim().ToLowerInvariant())
        {
            case "clear":
                return (null, null, true);
            case "upper_limit":
                return extraction.BudgetMaximum is >= 0
                    ? (null, extraction.BudgetMaximum, true)
                    : (null, null, false);
            case "lower_limit":
                return extraction.BudgetMinimum is >= 0
                    ? (extraction.BudgetMinimum, null, true)
                    : (null, null, false);
            case "exact":
                return extraction.BudgetAmount is >= 0
                    ? (
                        extraction.BudgetAmount,
                        extraction.BudgetAmount,
                        true)
                    : (null, null, false);
            case "range":
                return extraction.BudgetMinimum is >= 0 &&
                    extraction.BudgetMaximum is >= 0 &&
                    extraction.BudgetMinimum <= extraction.BudgetMaximum
                    ? (extraction.BudgetMinimum, extraction.BudgetMaximum, true)
                    : (null, null, false);
            case "approximate":
                return extraction.BudgetAmount is >= 0
                    ? (
                        extraction.BudgetAmount.Value * 0.8m,
                        extraction.BudgetAmount.Value * 1.2m,
                        true)
                    : (null, null, false);
            case "none":
                return extraction.BudgetMentioned
                    ? (null, null, false)
                    : (null, null, true);
            case "unclear":
                return (null, null, false);
            default:
                return (null, null, false);
        }
    }

    private static bool IsValidBudget(
        decimal? minimum,
        decimal? maximum,
        string? budgetType) =>
        (!minimum.HasValue || minimum.Value >= 0) &&
        (!maximum.HasValue || maximum.Value >= 0) &&
        (!minimum.HasValue || !maximum.HasValue || minimum.Value <= maximum.Value) &&
        (budgetType is null ||
         budgetType is "lower_limit" or "upper_limit" or "range" or "exact" or "approximate") &&
        (budgetType is not null || !minimum.HasValue && !maximum.HasValue) &&
        (budgetType != "lower_limit" || minimum.HasValue && !maximum.HasValue) &&
        (budgetType != "upper_limit" || maximum.HasValue && !minimum.HasValue) &&
        (budgetType != "range" || minimum.HasValue && maximum.HasValue) &&
        (budgetType != "exact" || minimum.HasValue && maximum.HasValue && minimum == maximum) &&
        (budgetType != "approximate" || minimum.HasValue && maximum.HasValue);

    private static string? NormalizeContextValue(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 120
            ? null
            : value.Trim();

    private static bool IsValidCatalogTextCriterion(
        AssistantCatalogTextCriterion? criterion) =>
        criterion is not null &&
        !string.IsNullOrWhiteSpace(criterion.Aspect) &&
        criterion.Aspect.Length <= 120 &&
        !criterion.Aspect.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(criterion.Value) &&
        criterion.Value.Length <= 120 &&
        !criterion.Value.Any(char.IsControl);

    private static AssistantCatalogCategory? ResolveCategory(
        string? category,
        AssistantCatalogMetadata metadata)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return null;
        }

        var exact = metadata.Categories.FirstOrDefault(x =>
            string.Equals(x.Name, category.Trim(), StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return exact;
        }

        var normalized = NormalizeCategory(category);
        return normalized is null
            ? null
            : metadata.Categories.FirstOrDefault(x =>
                NormalizeCategory(x.Name) == normalized);
    }

    private static string? NormalizeCategory(string? category)
    {
        var normalized = new string((category ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray());
        if (normalized.Length == 0)
        {
            return null;
        }

        if (normalized.Contains("jhumka", StringComparison.Ordinal) ||
            normalized.Contains("jhumki", StringComparison.Ordinal) ||
            normalized is "stud" or "studs" or "studearring" or "studearrings")
        {
            return "earring";
        }

        if (normalized is "earring" or "earrings")
        {
            return "earring";
        }

        if (normalized is "ring" or "rings")
        {
            return "ring";
        }

        if (normalized is "bangle" or "bangles")
        {
            return "bangle";
        }

        return normalized.EndsWith('s') && normalized.Length > 1
            ? normalized[..^1]
            : normalized;
    }

    private static T? GetCommonRecommendationValue<T>(
        IReadOnlyList<AssistantProductDto> products,
        Func<AssistantProductDto, T?> selector)
        where T : class
    {
        var values = products.Select(selector).ToArray();
        if (values.Length == 0 || values.Any(value => value is null))
        {
            return null;
        }

        var distinctValues = values.Distinct().Take(2).ToArray();
        return distinctValues.Length == 1 ? distinctValues[0] : null;
    }

    private static string[] GetProductMetalValues(
        string metal,
        AssistantCatalogMetadata metadata) =>
        metadata.ProductMetalValues
            .Where(value => CanonicalMetal(value) == metal)
            .ToArray();

    private static bool CatalogueHasMetal(
        string metal,
        AssistantCatalogMetadata metadata) =>
        metadata.MetalValues.Any(value => CanonicalMetal(value) == metal);

    private static string? NormalizeLanguage(string? language) =>
        language?.Trim().ToLowerInvariant() switch
        {
            "english" => "English",
            "tamil" => "Tamil",
            "hindi" => "Hindi",
            _ => null
        };

    private static string? NormalizeGender(string? gender) =>
        gender?.Trim().ToLowerInvariant() switch
        {
            "male" => "Male",
            "female" => "Female",
            _ => null
        };

    private static string? NormalizeRecommendationGender(string? gender) =>
        gender is not null && CatalogGenderMatches(gender, "Male")
            ? "Male"
            : gender is not null && CatalogGenderMatches(gender, "Female")
                ? "Female"
                : null;

    private static string? NormalizeMetal(string? metal) =>
        metal?.Trim().ToLowerInvariant() switch
        {
            "gold" => "Gold",
            "rose gold" => "Rose Gold",
            "diamond" => "Diamond",
            "silver" => "Silver",
            _ => null
        };

    private static bool CatalogGenderMatches(string catalogGender, string requestedGender)
    {
        var name = new string(catalogGender
            .Trim()
            .ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray());
        name = name.Replace("collection", string.Empty, StringComparison.Ordinal);

        return requestedGender == "Male"
            ? name is "male" or "men" or "mens" or "man" or "gents" or "gent" or "ஆண்" or "ஆண்கள்" or "पुरुष" or "पुरुषों"
            : name is "female" or "women" or "womens" or "woman" or "ladies" or "lady" or "பெண்" or "பெண்கள்" or "महिला" or "महिलाओं";
    }

    private static string? CanonicalMetal(string? metal)
    {
        var value = metal?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (value.Contains("rose gold", StringComparison.Ordinal) ||
            value.Contains("ரோஸ் கோல்ட்", StringComparison.Ordinal))
        {
            return "Rose Gold";
        }

        if (value.Contains("diamond", StringComparison.Ordinal) ||
            value.Contains("வைரம்", StringComparison.Ordinal) ||
            value.Contains("हीरा", StringComparison.Ordinal))
        {
            return "Diamond";
        }

        if (value.Contains("silver", StringComparison.Ordinal) ||
            value.Contains("velli", StringComparison.Ordinal) ||
            value.Contains("வெள்ளி", StringComparison.Ordinal) ||
            value.Contains("चांदी", StringComparison.Ordinal))
        {
            return "Silver";
        }

        if (value.Contains("gold", StringComparison.Ordinal) ||
            value.Contains("thangam", StringComparison.Ordinal) ||
            value.Contains("தங்கம்", StringComparison.Ordinal) ||
            value.Contains("सोना", StringComparison.Ordinal))
        {
            return "Gold";
        }

        return null;
    }

    public static string? CanonicalMetalForReference(string? metal) =>
        CanonicalMetal(metal);
}
