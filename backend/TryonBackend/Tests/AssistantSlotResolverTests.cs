using TryonBackend.DTOs;
using TryonBackend.Models;
using TryonBackend.Services;
using System.Text.Json;
using Xunit;

namespace TryonBackend.Tests;

public sealed class AssistantSlotResolverTests
{
    private static readonly AssistantCatalogMetadata Metadata = new(
        new[]
        {
            new AssistantCatalogGender(71, "Men's Collection"),
            new AssistantCatalogGender(93, "Women's Collection")
        },
        new[]
        {
            new AssistantCatalogCategory(16, "Necklace"),
            new AssistantCatalogCategory(28, "Rings"),
            new AssistantCatalogCategory(46, "Earrings"),
            new AssistantCatalogCategory(55, "Nose Pin")
        },
        new[] { "Gold", "Rose Gold", "Diamond", "Silver" },
        new[] { "Gold", "Rose Gold", "Diamond", "Silver" });

    [Fact]
    public void Resolve_PreservesUnmentionedSlotsAndMapsToActiveCatalogueIds()
    {
        var previous = new AssistantConversationContext
        {
            Language = "Tamil",
            Gender = "Female",
            Category = "Rings",
            Metal = "Silver",
            BudgetType = "range",
            BudgetMinimum = 5000,
            BudgetMaximum = 12000
        };

        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "Unknown",
                SearchMode = AssistantSearchModes.Refinement
            },
            previous,
            Metadata);

        Assert.Null(result.ClarificationType);
        Assert.Equal("Tamil", result.Context.Language);
        Assert.Equal("Female", result.Context.Gender);
        Assert.Equal(new[] { 93 }, result.GenderIds);
        Assert.Equal("Rings", result.Context.Category);
        Assert.Equal(28, result.CategoryId);
        Assert.Equal("Silver", result.Context.Metal);
        Assert.Equal(new[] { "Silver" }, result.ProductMetalValues);
        Assert.Equal(5000, result.Context.BudgetMinimum);
        Assert.Equal(12000, result.Context.BudgetMaximum);
    }

    [Fact]
    public void Resolve_AmbiguousExplicitGenderClearsPriorGenderWithoutClarification()
    {
        var previous = new AssistantConversationContext { Gender = "Male" };
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            SearchMode = AssistantSearchModes.Refinement,
            GenderMentioned = true,
            Gender = null
        };

        var result = AssistantSlotResolver.Resolve(extraction, previous, Metadata);

        Assert.Null(result.Context.Gender);
        Assert.Empty(result.GenderIds);
        Assert.Null(result.ClarificationType);
    }

    [Fact]
    public void Resolve_AmbiguousCategoryClearsPriorCategoryAndRequiresClarification()
    {
        var previous = new AssistantConversationContext { Category = "Rings" };
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            SearchMode = AssistantSearchModes.Refinement,
            CategoryMentioned = true,
            Category = null,
            CategoryNeedsClarification = true
        };

        var result = AssistantSlotResolver.Resolve(extraction, previous, Metadata);

        Assert.Null(result.Context.Category);
        Assert.Null(result.CategoryId);
        Assert.Equal("category", result.ClarificationType);
    }

    [Fact]
    public void Resolve_DoesNotRetainCategoryWhenModelMarksItAmbiguous()
    {
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                CategoryMentioned = true,
                Category = "Rings",
                CategoryNeedsClarification = true
            },
            null,
            Metadata);

        Assert.Null(result.Context.Category);
        Assert.Null(result.CategoryId);
        Assert.Equal("category", result.ClarificationType);
    }

    [Fact]
    public void Resolve_RejectsCategoryNotInActiveCatalogue()
    {
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                CategoryMentioned = true,
                Category = "Anklets"
            },
            null,
            Metadata);

        Assert.Null(result.Context.Category);
        Assert.Null(result.CategoryId);
        Assert.Equal("category", result.ClarificationType);
    }

    [Fact]
    public void Resolve_MapsMaleUsingTheActualActiveDatabaseId()
    {
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                GenderMentioned = true,
                Gender = "Male"
            },
            null,
            Metadata);

        Assert.Equal("Male", result.Context.Gender);
        Assert.Equal(new[] { 71 }, result.GenderIds);
    }

    [Fact]
    public void Resolve_RequiresClarificationForAmbiguousMetal()
    {
        var previous = new AssistantConversationContext { Metal = "Gold" };
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                SearchMode = AssistantSearchModes.Refinement,
                MetalMentioned = true,
                Metal = null,
                MetalNeedsClarification = true
            },
            previous,
            Metadata);

        Assert.Null(result.Context.Metal);
        Assert.Empty(result.ProductMetalValues);
        Assert.Equal("metal", result.ClarificationType);
    }

    [Fact]
    public void Resolve_UsesInclusiveBudgetBoundariesAndExcludesUnpricedProducts()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "upper_limit",
                BudgetMaximum = 25000
            },
            null,
            Metadata);
        var isWithinBudget = AssistantSlotResolver
            .BuildBudgetPredicate(
                resolution.Context.BudgetMinimum,
                resolution.Context.BudgetMaximum)
            .Compile();

        Assert.Null(resolution.ClarificationType);
        Assert.True(isWithinBudget(new Product { Price = 25000m }));
        Assert.False(isWithinBudget(new Product { Price = 25000.01m }));
        Assert.False(isWithinBudget(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_SearchesNewCategoryUpToTheStatedBudgetWithoutOldPreferences()
    {
        var previous = new AssistantConversationContext
        {
            Gender = "Female",
            Occasion = "birthday",
            Style = "elegant",
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("weight", "lightweight")
            ]
        };
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                SearchMode = AssistantSearchModes.NewSearch,
                CategoryMentioned = true,
                Category = "Earrings",
                BudgetMentioned = true,
                BudgetType = "upper_limit",
                BudgetMaximum = 20000m
            },
            previous,
            Metadata);
        var withinBudget = AssistantSlotResolver.BuildBudgetPredicate(
            resolution.Context.BudgetMinimum,
            resolution.Context.BudgetMaximum).Compile();

        Assert.Equal("Earrings", resolution.Context.Category);
        Assert.Equal(46, resolution.CategoryId);
        Assert.Equal(20000m, resolution.Context.BudgetMaximum);
        Assert.Null(resolution.Context.Gender);
        Assert.Null(resolution.Context.Occasion);
        Assert.Null(resolution.Context.Style);
        Assert.Empty(resolution.Context.CatalogTextCriteria);
        Assert.True(withinBudget(new Product { Price = 19999m }));
        Assert.True(withinBudget(new Product { Price = 20000m }));
        Assert.False(withinBudget(new Product { Price = 20000.01m }));
    }

    [Fact]
    public void Resolve_EnforcesInclusiveLowerLimitAndExcludesUnpricedProducts()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "lower_limit",
                BudgetMinimum = 5000
            },
            null,
            Metadata);
        var isWithinBudget = AssistantSlotResolver
            .BuildBudgetPredicate(
                resolution.Context.BudgetMinimum,
                resolution.Context.BudgetMaximum)
            .Compile();

        Assert.Null(resolution.ClarificationType);
        Assert.Equal(5000m, resolution.Context.BudgetMinimum);
        Assert.True(isWithinBudget(new Product { Price = 5000m }));
        Assert.False(isWithinBudget(new Product { Price = 4999.99m }));
        Assert.False(isWithinBudget(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_CombinesNosePinCategoryWithLowerBudgetBound()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                CategoryMentioned = true,
                Category = "Nose Pin",
                BudgetMentioned = true,
                BudgetType = "lower_limit",
                BudgetMinimum = 5000
            },
            null,
            Metadata);

        Assert.Equal("Nose Pin", resolution.Context.Category);
        Assert.Equal(55, resolution.CategoryId);
        Assert.Equal(5000m, resolution.Context.BudgetMinimum);
        Assert.Null(resolution.Context.BudgetMaximum);
    }

    [Fact]
    public void Resolve_MapsExactAmountToEqualInclusiveBounds()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "exact",
                BudgetAmount = 8000
            },
            null,
            Metadata);

        Assert.Equal(8000m, resolution.Context.BudgetMinimum);
        Assert.Equal(8000m, resolution.Context.BudgetMaximum);
        Assert.Equal("exact", resolution.Context.BudgetType);
        var exactMatch = AssistantSlotResolver
            .BuildBudgetPredicate(
                resolution.Context.BudgetMinimum,
                resolution.Context.BudgetMaximum)
            .Compile();
        Assert.True(exactMatch(new Product { Price = 8000m }));
        Assert.False(exactMatch(new Product { Price = 7999.99m }));
        Assert.False(exactMatch(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_NoBudgetIncludesUnpricedProducts()
    {
        var isUnrestricted = AssistantSlotResolver
            .BuildBudgetPredicate(null, null)
            .Compile();

        Assert.True(isUnrestricted(new Product { Price = null }));
    }

    [Theory]
    [InlineData(20000)]
    [InlineData(200000)]
    public void Resolve_EnforcesMaximumBudgetAndExcludesUnpricedProducts(decimal maximum)
    {
        var withinBudget = AssistantSlotResolver
            .BuildBudgetPredicate(null, maximum)
            .Compile();

        Assert.True(withinBudget(new Product { Price = maximum }));
        Assert.False(withinBudget(new Product { Price = maximum + 0.01m }));
        Assert.False(withinBudget(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_CheaperUsesStrictVerifiedPriceBoundary()
    {
        var cheaper = AssistantSlotResolver.BuildCheaperThanPredicate(16500m).Compile();

        Assert.True(cheaper(new Product { Price = 16499.99m }));
        Assert.False(cheaper(new Product { Price = 16500m }));
        Assert.False(cheaper(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_MoreExpensiveUsesStrictVerifiedPriceBoundary()
    {
        var moreExpensive = AssistantSlotResolver
            .BuildMoreExpensiveThanPredicate(16500m)
            .Compile();

        Assert.True(moreExpensive(new Product { Price = 16500.01m }));
        Assert.False(moreExpensive(new Product { Price = 16500m }));
        Assert.False(moreExpensive(new Product { Price = null }));
    }

    [Fact]
    public void Resolve_DoesNotAskForGenderWhenTheActiveCatalogueHasNoMatchingCollection()
    {
        var emptyMetadata = new AssistantCatalogMetadata(
            Array.Empty<AssistantCatalogGender>(),
            Array.Empty<AssistantCatalogCategory>(),
            Array.Empty<string>(),
            Array.Empty<string>());
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                GenderMentioned = true,
                Gender = "Male"
            },
            null,
            emptyMetadata);

        Assert.Equal("Male", result.Context.Gender);
        Assert.Empty(result.GenderIds);
        Assert.Null(result.ClarificationType);
    }

    [Fact]
    public void Resolve_AlternativeExcludesPreviouslyShownProductIds()
    {
        var excludePrevious = AssistantSlotResolver
            .BuildProductExclusionPredicate(new[] { 20, 87 })
            .Compile();

        Assert.False(excludePrevious(new Product { ProductId = 20 }));
        Assert.False(excludePrevious(new Product { ProductId = 87 }));
        Assert.True(excludePrevious(new Product { ProductId = 88 }));
    }

    public static IEnumerable<object[]> IndependentSearchMatrix =>
    [
        new object[] { 1, "Female", null!, null! },
        new object[] { 2, "Male", null!, null! },
        new object[] { 3, null!, null!, "Gold" },
        new object[] { 4, null!, null!, "Silver" },
        new object[] { 5, null!, null!, "Diamond" },
        new object[] { 6, null!, "Necklace", null! },
        new object[] { 7, null!, "Earrings", null! },
        new object[] { 8, "Male", "Studs", null! },
        new object[] { 9, "Female", "Jhumka", null! },
        new object[] { 10, "Female", null!, "Gold" },
        new object[] { 11, "Male", "Ring", "Silver" },
        new object[] { 12, null!, null!, null! },
        new object[] { 18, "Female", null!, null! },
        new object[] { 19, null!, null!, "Gold" },
        new object[] { 20, "Male", null!, null! }
    ];

    [Theory]
    [MemberData(nameof(IndependentSearchMatrix))]
    public void Resolve_IndependentSearchUsesOnlyCurrentExplicitSlots(
        int scenario,
        string? gender,
        string? category,
        string? metal)
    {
        var extraction = new AssistantIntentExtraction
        {
            Intent = "product_search",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = "English",
            GenderMentioned = gender is not null,
            Gender = gender,
            CategoryMentioned = category is not null,
            Category = category,
            MetalMentioned = metal is not null,
            Metal = metal
        };
        var previous = new AssistantConversationContext
        {
            Gender = "Female",
            Category = "Necklace",
            Metal = "Silver",
            BudgetType = "upper_limit",
            BudgetMaximum = 20000,
            PreviousProductIds = new[] { 20, 87 }
        };

        var result = AssistantSlotResolver.Resolve(extraction, previous, Metadata);

        Assert.True(
            result.ClarificationType is null,
            $"Scenario {scenario} unexpectedly required clarification.");
        Assert.Equal(gender, result.Context.Gender);
        Assert.Equal(metal, result.Context.Metal);
        Assert.Empty(result.Context.PreviousProductIds);
        Assert.Null(result.Context.BudgetMaximum);
        if (category is "Studs" or "Jhumka")
        {
            Assert.Equal("Earrings", result.Context.Category);
            Assert.Equal(46, result.CategoryId);
        }
        else if (category == "Ring")
        {
            Assert.Equal("Rings", result.Context.Category);
            Assert.Equal(28, result.CategoryId);
        }
        else
        {
            Assert.Equal(category, result.Context.Category);
        }
    }

    [Fact]
    public void Resolve_CheaperPreservesPreviousFiltersAndProductReferences()
    {
        var previous = new AssistantConversationContext
        {
            Gender = "Female",
            Category = "Necklace",
            Metal = "Gold",
            BudgetType = "upper_limit",
            BudgetMaximum = 200000,
            PreviousProductIds = new[] { 27 }
        };
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                SearchMode = AssistantSearchModes.Cheaper,
                Language = "English"
            },
            previous,
            Metadata,
            new[]
            {
                new AssistantProductDto(
                    27, "Gold Necklace", "N-27", "Gold", 150000m, null, 1,
                    "Female", "Necklace", null, Array.Empty<AssistantProductImageDto>())
            });

        Assert.Equal("Female", result.Context.Gender);
        Assert.Equal("Necklace", result.Context.Category);
        Assert.Equal("Gold", result.Context.Metal);
        Assert.Equal(200000m, result.Context.BudgetMaximum);
        Assert.Equal(new[] { 27 }, result.Context.PreviousProductIds);
    }

    [Fact]
    public void Resolve_SimilarInheritsCommonVerifiedProductAttributes()
    {
        var result = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                SearchMode = AssistantSearchModes.Similar,
                Language = "English"
            },
            new AssistantConversationContext
            {
                PreviousProductIds = new[] { 27 }
            },
            Metadata,
            new[]
            {
                new AssistantProductDto(
                    27, "Gold Necklace", "N-27", "Gold", 150000m, null, 1,
                    "Female", "Necklace", null, Array.Empty<AssistantProductImageDto>())
            });

        Assert.Equal("Female", result.Context.Gender);
        Assert.Equal("Necklace", result.Context.Category);
        Assert.Equal("Gold", result.Context.Metal);
    }

    [Fact]
    public void Resolve_UsesExactInclusiveExplicitRange()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "range",
                BudgetMinimum = 10000,
                BudgetMaximum = 20000
            },
            null,
            Metadata);
        var isWithinBudget = AssistantSlotResolver
            .BuildBudgetPredicate(
                resolution.Context.BudgetMinimum,
                resolution.Context.BudgetMaximum)
            .Compile();

        Assert.True(isWithinBudget(new Product { Price = 10000m }));
        Assert.True(isWithinBudget(new Product { Price = 20000m }));
        Assert.False(isWithinBudget(new Product { Price = 9999.99m }));
        Assert.False(isWithinBudget(new Product { Price = 20000.01m }));
    }

    [Fact]
    public void Resolve_UsesTwentyPercentForApproximateBudget()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "approximate",
                BudgetAmount = 25000
            },
            null,
            Metadata);

        Assert.Equal(20000m, resolution.Context.BudgetMinimum);
        Assert.Equal(30000m, resolution.Context.BudgetMaximum);
        Assert.Equal("approximate", resolution.Context.BudgetType);
    }

    [Fact]
    public void Resolve_CarriesOccasionAndStyleOnRefinementButClearsThemForNewSearch()
    {
        var previous = new AssistantConversationContext
        {
            Occasion = "wedding",
            Style = "traditional",
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("colour", "blue")
            ]
        };
        var refinement = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                SearchMode = AssistantSearchModes.Refinement
            },
            previous,
            Metadata);
        var independentSearch = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                SearchMode = AssistantSearchModes.NewSearch
            },
            previous,
            Metadata);

        Assert.Equal("wedding", refinement.Context.Occasion);
        Assert.Equal("traditional", refinement.Context.Style);
        Assert.Null(independentSearch.Context.Occasion);
        Assert.Null(independentSearch.Context.Style);
        Assert.Empty(independentSearch.Context.CatalogTextCriteria);
    }

    [Fact]
    public void Resolve_ReplacesAndRemovesOnlyTheExplicitlyUpdatedTextCriteria()
    {
        var previous = new AssistantConversationContext
        {
            CatalogTextCriteria = new[]
            {
                new AssistantCatalogTextCriterion("colour", "blue"),
                new AssistantCatalogTextCriterion("comfort", "lightweight")
            }
        };
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            SearchMode = AssistantSearchModes.Refinement,
            CatalogTextCriteriaMentioned = true,
            CatalogTextCriteria =
            [
                new AssistantCatalogTextCriterion("colour", "silver"),
                new AssistantCatalogTextCriterion("comfort", "", Remove: true)
            ]
        };

        var result = AssistantSlotResolver.Resolve(extraction, previous, Metadata);

        Assert.Equal(
            new[] { new AssistantCatalogTextCriterion("colour", "silver") },
            result.Context.CatalogTextCriteria);
    }

    [Fact]
    public void BuildCatalogTextPredicateMatchesActualProductTextAndSupportsExclusion()
    {
        var product = new Product
        {
            ProductName = "Silver Filigree Earrings",
            Description = "Lightweight floral design"
        };

        var include = AssistantSlotResolver.BuildCatalogTextPredicate(
            new AssistantCatalogTextCriterion("comfort", "Lightweight")).Compile();
        var exclude = AssistantSlotResolver.BuildCatalogTextPredicate(
            new AssistantCatalogTextCriterion("comfort", "Lightweight", Exclude: true)).Compile();

        Assert.True(include(product));
        Assert.False(exclude(product));
    }

    [Fact]
    public void Resolve_RejectsReversedBudgetRange()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "range",
                BudgetMinimum = 20000,
                BudgetMaximum = 10000
            },
            null,
            Metadata);

        Assert.Equal("budget", resolution.ClarificationType);
        Assert.Null(resolution.Context.BudgetMinimum);
        Assert.Null(resolution.Context.BudgetMaximum);
    }

    [Fact]
    public void Resolve_DoesNotRetainBudgetValuesWhenModelRequestsClarification()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "upper_limit",
                BudgetAmount = 25000,
                BudgetNeedsClarification = true
            },
            null,
            Metadata);

        Assert.Equal("budget", resolution.ClarificationType);
        Assert.Null(resolution.Context.BudgetMinimum);
        Assert.Null(resolution.Context.BudgetMaximum);
        Assert.Null(resolution.Context.BudgetType);
    }

    [Fact]
    public void Resolve_RequestsClarificationForAnAmbiguousBudgetWithoutApplyingBounds()
    {
        var resolution = AssistantSlotResolver.Resolve(
            new AssistantIntentExtraction
            {
                Language = "English",
                BudgetMentioned = true,
                BudgetType = "unclear",
                BudgetNeedsClarification = true
            },
            null,
            Metadata);

        Assert.Equal("budget", resolution.ClarificationType);
        Assert.Null(resolution.Context.BudgetMinimum);
        Assert.Null(resolution.Context.BudgetMaximum);
    }

    [Fact]
    public void Validate_RejectsGenderOutsideCanonicalSlots()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            GenderMentioned = true,
            Gender = "Gents"
        };

        Assert.Throws<AssistantProviderException>(
            () => AssistantIntentValidator.Validate(extraction));
    }

    [Fact]
    public void Validate_RejectsUnsupportedMetal()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            MetalMentioned = true,
            Metal = "Platinum"
        };

        Assert.Throws<AssistantProviderException>(
            () => AssistantIntentValidator.Validate(extraction));
    }

    [Fact]
    public void Validate_RequiresSearchModeToMatchIntent()
    {
        var extraction = new AssistantIntentExtraction
        {
            Intent = "conversation",
            SearchMode = AssistantSearchModes.NewSearch,
            Language = "English"
        };

        Assert.Equal(
            "inconsistent_search_mode",
            AssistantIntentValidator.GetFailureCategory(extraction));
    }

    [Fact]
    public void Validate_AllowsConversationWithoutSearchMode()
    {
        AssistantIntentValidator.Validate(new AssistantIntentExtraction
        {
            Intent = "conversation",
            SearchMode = AssistantSearchModes.None,
            Language = "English"
        });
    }

    [Fact]
    public void Validate_RejectsNegativeBudget()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetAmount = -1
        };

        Assert.Throws<AssistantProviderException>(
            () => AssistantIntentValidator.Validate(extraction));
    }

    [Fact]
    public void Validate_ClassifiesConflictingBudgetShapesSeparatelyFromFilterErrors()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            BudgetMentioned = true,
            BudgetType = "upper_limit",
            BudgetAmount = 5000,
            BudgetMaximum = 6000
        };
        var failureCategory = AssistantIntentValidator.GetFailureCategory(extraction);

        Assert.Equal("upper_limit_has_conflicting_values", failureCategory);
        Assert.Equal(
            "invalid_budget",
            AssistantIntentValidator.GetProviderErrorCode(failureCategory!));
    }

    [Fact]
    public void Validate_RejectsClarificationFlagAlongsideConcreteBudgetBounds()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            BudgetMentioned = true,
            BudgetType = "lower_limit",
            BudgetMinimum = 5000,
            BudgetNeedsClarification = true
        };

        Assert.Equal(
            "budget_clarification_conflicts_with_values",
            AssistantIntentValidator.GetFailureCategory(extraction));
    }

    [Fact]
    public void Validate_AllowsExplicitlyAmbiguousGenderToClearTheSlot()
    {
        var extraction = new AssistantIntentExtraction
        {
            Language = "English",
            GenderMentioned = true,
            Gender = null
        };

        AssistantIntentValidator.Validate(extraction);
    }

    [Fact]
    public void Extraction_RequiresAllStructuredFields()
    {
        Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize<AssistantIntentExtraction>(
                "{}",
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }
}
