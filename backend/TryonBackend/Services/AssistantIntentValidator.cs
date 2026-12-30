namespace TryonBackend.Services;

public static class AssistantIntentValidator
{
    public static string? GetFailureCategory(AssistantIntentExtraction extraction)
    {
        var languageValid = extraction.Language is "English" or "Tamil" or "Hindi" or "Unknown";
        var intentValid = extraction.Intent is "product_search" or "conversation";
        var searchModeValid = extraction.SearchMode is
            AssistantSearchModes.NewSearch or
            AssistantSearchModes.Refinement or
            AssistantSearchModes.Cheaper or
            AssistantSearchModes.MoreExpensive or
            AssistantSearchModes.More or
            AssistantSearchModes.Similar or
            AssistantSearchModes.Alternative or
            AssistantSearchModes.None;
        var genderValid = extraction.Gender is null or "Male" or "Female";
        var metalValid = extraction.Metal is null or "Gold" or "Rose Gold" or "Diamond" or "Silver";
        var occasionValid = IsValidContextValue(extraction.Occasion);
        var styleValid = IsValidContextValue(extraction.Style);
        var catalogTextCriteria = extraction.CatalogTextCriteria;
        var catalogTextCriteriaValid =
            catalogTextCriteria is not null &&
            catalogTextCriteria.Count <= 8 &&
            catalogTextCriteria.All(criterion =>
                criterion is not null &&
                criterion.Aspect is not null &&
                IsValidContextValue(criterion.Aspect) &&
                criterion.Value is not null &&
                criterion.Value.Length <= 120 &&
                !criterion.Value.Any(char.IsControl) &&
                (criterion.Remove || criterion.Value.Trim().Length > 0));
        var budgetTypeValid = extraction.BudgetType is
            "none" or "lower_limit" or "upper_limit" or "range" or
            "exact" or "approximate" or "clear" or "unclear";

        if (!languageValid)
        {
            return "unsupported_language";
        }

        if (!intentValid)
        {
            return "unsupported_intent";
        }

        if (!searchModeValid)
        {
            return "unsupported_search_mode";
        }

        if ((extraction.Intent == "conversation") !=
            (extraction.SearchMode == AssistantSearchModes.None))
        {
            return "inconsistent_search_mode";
        }

        if (!genderValid)
        {
            return "unsupported_gender";
        }

        if (!metalValid)
        {
            return "unsupported_metal";
        }

        if (!occasionValid || (!extraction.OccasionMentioned && extraction.Occasion is not null))
        {
            return "invalid_occasion";
        }

        if (!styleValid || (!extraction.StyleMentioned && extraction.Style is not null))
        {
            return "invalid_style";
        }

        if (!catalogTextCriteriaValid ||
            (!extraction.CatalogTextCriteriaMentioned &&
             (catalogTextCriteria?.Count ?? 0) > 0))
        {
            return "invalid_catalog_text_criteria";
        }

        if (!budgetTypeValid)
        {
            return "unsupported_budget_type";
        }

        if (!extraction.GenderMentioned && extraction.Gender is not null)
        {
            return "gender_without_mention";
        }

        if (!extraction.CategoryMentioned &&
            (extraction.Category is not null || extraction.CategoryNeedsClarification))
        {
            return "category_without_mention";
        }

        if (!extraction.MetalMentioned &&
            (extraction.Metal is not null || extraction.MetalNeedsClarification))
        {
            return "metal_without_mention";
        }

        if (extraction.MetalMentioned &&
            extraction.Metal is null &&
            !extraction.MetalNeedsClarification)
        {
            return "ambiguous_metal_without_clarification";
        }

        if (!extraction.BudgetMentioned &&
            (extraction.BudgetType != "none" ||
             extraction.BudgetAmount.HasValue ||
             extraction.BudgetMinimum.HasValue ||
             extraction.BudgetMaximum.HasValue ||
             extraction.BudgetNeedsClarification))
        {
            return "budget_without_mention";
        }

        if (!HasNonNegativeBudgetValues(extraction))
        {
            return "negative_budget_value";
        }

        return GetBudgetShapeFailureCategory(extraction);
    }

    public static void Validate(AssistantIntentExtraction extraction)
    {
        var failureCategory = GetFailureCategory(extraction);
        if (failureCategory is not null)
        {
            throw new AssistantProviderException(
                "Gemini",
                GetProviderErrorCode(failureCategory));
        }
    }

    public static string GetProviderErrorCode(string failureCategory)
    {
        if (failureCategory.Contains("budget", StringComparison.Ordinal) ||
            failureCategory.StartsWith("range_", StringComparison.Ordinal) ||
            failureCategory.StartsWith("upper_limit_", StringComparison.Ordinal) ||
            failureCategory.StartsWith("lower_limit_", StringComparison.Ordinal) ||
            failureCategory.StartsWith("approximate_", StringComparison.Ordinal) ||
            failureCategory.StartsWith("exact_", StringComparison.Ordinal) ||
            failureCategory == "negative_budget_value")
        {
            return "invalid_budget";
        }

        if (failureCategory.Contains("gender", StringComparison.Ordinal) ||
            failureCategory.Contains("metal", StringComparison.Ordinal) ||
            failureCategory.Contains("category", StringComparison.Ordinal))
        {
            return "invalid_filter";
        }

        return "invalid_slots";
    }

    private static string? GetBudgetShapeFailureCategory(
        AssistantIntentExtraction extraction)
    {
        var amountAbsent = !extraction.BudgetAmount.HasValue;
        var rangeAbsent = !extraction.BudgetMinimum.HasValue &&
            !extraction.BudgetMaximum.HasValue;
        if (extraction.BudgetNeedsClarification &&
            extraction.BudgetType is
                "lower_limit" or "upper_limit" or "range" or "exact" or "approximate")
        {
            return "budget_clarification_conflicts_with_values";
        }

        switch (extraction.BudgetType)
        {
            case "none":
                return !extraction.BudgetMentioned && amountAbsent && rangeAbsent
                    ? null
                    : "none_budget_has_values_or_mention";
            case "clear":
                return extraction.BudgetMentioned &&
                    amountAbsent &&
                    rangeAbsent &&
                    !extraction.BudgetNeedsClarification
                        ? null
                        : "clear_budget_shape";
            case "unclear":
                return extraction.BudgetMentioned &&
                    amountAbsent &&
                    rangeAbsent &&
                    extraction.BudgetNeedsClarification
                        ? null
                        : "unclear_budget_shape";
            case "upper_limit":
                if (!extraction.BudgetMentioned)
                {
                    return "budget_without_mention";
                }

                if (!extraction.BudgetMaximum.HasValue)
                {
                    return "upper_limit_maximum_missing";
                }

                return amountAbsent && !extraction.BudgetMinimum.HasValue
                    ? null
                    : "upper_limit_has_conflicting_values";
            case "lower_limit":
                if (!extraction.BudgetMentioned)
                {
                    return "budget_without_mention";
                }

                if (!extraction.BudgetMinimum.HasValue)
                {
                    return "lower_limit_minimum_missing";
                }

                return amountAbsent && !extraction.BudgetMaximum.HasValue
                    ? null
                    : "lower_limit_has_conflicting_values";
            case "exact":
                if (!extraction.BudgetMentioned)
                {
                    return "budget_without_mention";
                }

                if (!extraction.BudgetAmount.HasValue)
                {
                    return "exact_amount_missing";
                }

                return rangeAbsent ? null : "exact_has_range_values";
            case "approximate":
                if (!extraction.BudgetMentioned)
                {
                    return "budget_without_mention";
                }

                if (!extraction.BudgetAmount.HasValue)
                {
                    return "approximate_amount_missing";
                }

                return rangeAbsent ? null : "approximate_has_range_values";
            case "range":
                if (!extraction.BudgetMentioned)
                {
                    return "budget_without_mention";
                }

                if (!amountAbsent)
                {
                    return "range_has_single_amount";
                }

                if (!extraction.BudgetMinimum.HasValue)
                {
                    return "range_minimum_missing";
                }

                if (!extraction.BudgetMaximum.HasValue)
                {
                    return "range_maximum_missing";
                }

                return extraction.BudgetMinimum.Value <= extraction.BudgetMaximum.Value
                    ? null
                    : "range_bounds_reversed";
            default:
                return "invalid_budget_shape";
        }
    }

    private static bool HasNonNegativeBudgetValues(AssistantIntentExtraction extraction) =>
        (!extraction.BudgetAmount.HasValue || extraction.BudgetAmount.Value >= 0) &&
        (!extraction.BudgetMinimum.HasValue || extraction.BudgetMinimum.Value >= 0) &&
        (!extraction.BudgetMaximum.HasValue || extraction.BudgetMaximum.Value >= 0) &&
        (extraction.BudgetType != "approximate" ||
         !extraction.BudgetAmount.HasValue ||
         extraction.BudgetAmount.Value <= decimal.MaxValue / 1.2m);

    private static bool IsValidContextValue(string? value) =>
        value is null ||
        (value.Length <= 120 &&
         !value.Any(char.IsControl) &&
         value.Trim().Length > 0);
}
