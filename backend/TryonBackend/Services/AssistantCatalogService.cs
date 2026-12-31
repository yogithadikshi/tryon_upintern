using Microsoft.EntityFrameworkCore;
using TryonBackend.Data;
using TryonBackend.DTOs;
using TryonBackend.Models;

namespace TryonBackend.Services;

public interface IAssistantCatalogService
{
    Task<AssistantCatalogMetadata> GetMetadataAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<AssistantProductDto>> GetProductsByIdsAsync(
        IReadOnlyList<int>? productIds,
        CancellationToken cancellationToken);

    Task<AssistantCatalogResult> ResolveAndSearchAsync(
        AssistantIntentExtraction extraction,
        AssistantConversationContext? previousContext,
        AssistantCatalogMetadata metadata,
        CancellationToken cancellationToken,
        IReadOnlyList<AssistantProductDto>? previousRecommendations = null);
}

public sealed record AssistantCatalogGender(int Id, string Name);
public sealed record AssistantCatalogCategory(int Id, string Name);

public sealed record AssistantCatalogMetadata(
    IReadOnlyList<AssistantCatalogGender> Genders,
    IReadOnlyList<AssistantCatalogCategory> Categories,
    IReadOnlyList<string> MetalValues,
    IReadOnlyList<string> ProductMetalValues
);

public sealed record AssistantCatalogResult(
    AssistantConversationContext Context,
    IReadOnlyList<AssistantProductDto> Products,
    int TotalMatches,
    bool ClarificationRequired,
    string? ClarificationType,
    bool IsProductSearch
);

public sealed class AssistantCatalogService(ApplicationDbContext db) : IAssistantCatalogService
{
    private const int MaximumProducts = 20;
    private const int MaximumCatalogueCandidates = 100;
    private const int CandidatesPerPriceExtreme = MaximumCatalogueCandidates / 2;

    internal sealed record CatalogueCandidate(
        int ProductId,
        string ProductName,
        string ItemCode,
        string MetalType,
        decimal? Price,
        string? Description,
        int GenderCategoryId,
        string Gender,
        string Category,
        IReadOnlyList<AssistantProductImageDto> Images);

    public async Task<AssistantCatalogMetadata> GetMetadataAsync(
        CancellationToken cancellationToken)
    {
        var genders = await db.Genders
            .AsNoTracking()
            .Where(x => x.IsActive && x.GenderCategories.Any(mapping =>
                mapping.IsActive && mapping.Category!.IsActive))
            .OrderBy(x => x.GenderId)
            .Select(x => new AssistantCatalogGender(x.GenderId, x.GenderName))
            .ToListAsync(cancellationToken);

        var categories = await db.Categories
            .AsNoTracking()
            .Where(x => x.IsActive && x.GenderCategories.Any(mapping =>
                mapping.IsActive && mapping.Gender!.IsActive))
            .OrderBy(x => x.CategoryId)
            .Select(x => new AssistantCatalogCategory(x.CategoryId, x.CategoryName))
            .ToListAsync(cancellationToken);

        var productMetalValues = await db.Products
            .AsNoTracking()
            .Where(x =>
                x.IsActive &&
                x.GenderCategory!.IsActive &&
                x.GenderCategory.Gender!.IsActive &&
                x.GenderCategory.Category!.IsActive)
            .Select(x => x.MetalType)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        var configuredMetalValues = await db.MetalTypes
            .AsNoTracking()
            .Where(x => x.IsActive)
            .Select(x => x.MetalName)
            .ToListAsync(cancellationToken);

        var metalValues = configuredMetalValues
            .Concat(productMetalValues)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new AssistantCatalogMetadata(
            genders,
            categories,
            metalValues,
            productMetalValues);
    }

    public async Task<IReadOnlyList<AssistantProductDto>> GetProductsByIdsAsync(
        IReadOnlyList<int>? productIds,
        CancellationToken cancellationToken)
    {
        var requestedIds = (productIds ?? Array.Empty<int>())
            .Where(id => id > 0)
            .Distinct()
            .Take(MaximumProducts)
            .ToArray();
        if (requestedIds.Length == 0)
        {
            return Array.Empty<AssistantProductDto>();
        }

        var rows = await db.Products
            .AsNoTracking()
            .Where(x =>
                requestedIds.Contains(x.ProductId) &&
                x.IsActive &&
                x.GenderCategory!.IsActive &&
                x.GenderCategory.Gender!.IsActive &&
                x.GenderCategory.Category!.IsActive)
            .Select(x => new
            {
                x.ProductId,
                x.ProductName,
                x.ItemCode,
                x.MetalType,
                x.Price,
                x.Description,
                x.GenderCategoryId,
                Gender = x.GenderCategory!.Gender!.GenderName,
                Category = x.GenderCategory!.Category!.CategoryName,
                Images = x.Images
                    .OrderBy(image => image.DisplayOrder)
                    .Select(image => new AssistantProductImageDto(
                        image.ImageId,
                        image.ImagePath,
                        image.IsPrimary,
                        image.DisplayOrder))
                    .ToList()
            })
            .ToListAsync(cancellationToken);

        var productsById = rows.ToDictionary(
            x => x.ProductId,
            x => new AssistantProductDto(
                x.ProductId,
                x.ProductName,
                x.ItemCode,
                x.MetalType,
                x.Price,
                x.Description,
                x.GenderCategoryId,
                x.Gender,
                x.Category,
                x.Images.FirstOrDefault(image => image.IsPrimary)?.ImagePath,
                x.Images));

        return requestedIds
            .Where(productsById.ContainsKey)
            .Select(id => productsById[id])
            .ToArray();
    }

    public async Task<AssistantCatalogResult> ResolveAndSearchAsync(
        AssistantIntentExtraction extraction,
        AssistantConversationContext? previousContext,
        AssistantCatalogMetadata metadata,
        CancellationToken cancellationToken,
        IReadOnlyList<AssistantProductDto>? previousRecommendations = null)
    {
        previousRecommendations ??= Array.Empty<AssistantProductDto>();
        var slots = AssistantSlotResolver.Resolve(
            extraction,
            previousContext,
            metadata,
            previousRecommendations);
        var context = slots.Context;
        var isProductSearch = string.Equals(
            extraction.Intent,
            "product_search",
            StringComparison.OrdinalIgnoreCase);

        if (!isProductSearch)
        {
            return new AssistantCatalogResult(
                context,
                Array.Empty<AssistantProductDto>(),
                0,
                slots.ClarificationType is not null,
                slots.ClarificationType,
                false);
        }

        if ((extraction.SearchMode is
                AssistantSearchModes.Cheaper or
                AssistantSearchModes.MoreExpensive or
                AssistantSearchModes.More or
                AssistantSearchModes.Similar or
                AssistantSearchModes.Alternative) &&
            previousRecommendations.Count == 0)
        {
            return CreateReferenceClarification(context, true);
        }

        if (extraction.SearchMode == AssistantSearchModes.Similar &&
            HasAmbiguousSimilarityReference(previousRecommendations, context))
        {
            return CreateReferenceClarification(context, true);
        }

        decimal? cheaperThanPrice = null;
        decimal? moreExpensiveThanPrice = null;
        if (extraction.SearchMode == AssistantSearchModes.Cheaper)
        {
            var priorPrices = previousRecommendations
                .Where(product => product.Price.HasValue)
                .Select(product => product.Price!.Value)
                .ToArray();
            if (priorPrices.Length == 0)
            {
                return CreateReferenceClarification(context, true);
            }

            cheaperThanPrice = priorPrices.Min();
        }
        else if (extraction.SearchMode == AssistantSearchModes.MoreExpensive)
        {
            var priorPrices = previousRecommendations
                .Where(product => product.Price.HasValue)
                .Select(product => product.Price!.Value)
                .ToArray();
            if (priorPrices.Length == 0)
            {
                return CreateReferenceClarification(context, true);
            }

            moreExpensiveThanPrice = priorPrices.Max();
        }

        if (slots.ClarificationType is not null)
        {
            return new AssistantCatalogResult(
                context,
                Array.Empty<AssistantProductDto>(),
                0,
                true,
                slots.ClarificationType,
                true);
        }

        var query = db.Products
            .AsNoTracking()
            .Where(x =>
                x.IsActive &&
                x.GenderCategory!.IsActive &&
                x.GenderCategory.Gender!.IsActive &&
                x.GenderCategory.Category!.IsActive);

        if (context.Gender is not null)
        {
            query = query.Where(x =>
                slots.GenderIds.Contains(x.GenderCategory!.GenderId));
        }

        if (context.Category is not null)
        {
            query = slots.CategoryId.HasValue
                ? query.Where(x => x.GenderCategory!.CategoryId == slots.CategoryId.Value)
                : query.Where(_ => false);
        }

        if (context.Metal is not null)
        {
            query = slots.ProductMetalValues.Count > 0
                ? query.Where(x => slots.ProductMetalValues.Contains(x.MetalType))
                : query.Where(_ => false);
        }

        if (cheaperThanPrice.HasValue)
        {
            query = query.Where(AssistantSlotResolver.BuildCheaperThanPredicate(
                cheaperThanPrice.Value));
        }

        if (moreExpensiveThanPrice.HasValue)
        {
            query = query.Where(AssistantSlotResolver.BuildMoreExpensiveThanPredicate(
                moreExpensiveThanPrice.Value));
        }

        if (extraction.SearchMode is
            AssistantSearchModes.More or
            AssistantSearchModes.Similar or AssistantSearchModes.Alternative)
        {
            var excludedProductIds = previousRecommendations
                .Select(product => product.ProductId)
                .Distinct()
                .ToArray();
            query = query.Where(AssistantSlotResolver.BuildProductExclusionPredicate(
                excludedProductIds));
        }

        query = query.Where(AssistantSlotResolver.BuildBudgetPredicate(
            context.BudgetMinimum,
            context.BudgetMaximum));

        var totalMatches = await query.CountAsync(cancellationToken);
        List<CatalogueCandidate> rows;
        if (totalMatches <= MaximumProducts)
        {
            rows = await BuildCandidateQuery(
                    query,
                    highestPriced: false,
                    take: MaximumProducts)
                .ToListAsync(cancellationToken);
        }
        else
        {
            var lowestPriced = await BuildCandidateQuery(
                    query,
                    highestPriced: false,
                    take: CandidatesPerPriceExtreme)
                .ToListAsync(cancellationToken);
            var highestPriced = await BuildCandidateQuery(
                    query,
                    highestPriced: true,
                    take: CandidatesPerPriceExtreme)
                .ToListAsync(cancellationToken);
            rows = InterleavePriceExtremes(lowestPriced, highestPriced);
        }

        var products = rows.Select(x => new AssistantProductDto(
            x.ProductId,
            x.ProductName,
            x.ItemCode,
            x.MetalType,
            x.Price,
            x.Description,
            x.GenderCategoryId,
            x.Gender,
            x.Category,
            x.Images.FirstOrDefault(image => image.IsPrimary)?.ImagePath,
            x.Images)).ToList();

        return new AssistantCatalogResult(
            context,
            products,
            totalMatches,
            false,
            null,
            true);
    }

    internal static IQueryable<CatalogueCandidate> BuildCandidateQuery(
        IQueryable<Product> filteredProducts,
        bool highestPriced,
        int take)
    {
        var orderedProducts = highestPriced
            ? filteredProducts
                .OrderBy(product => product.Price == null)
                .ThenByDescending(product => product.Price)
                .ThenByDescending(product => product.ProductId)
            : filteredProducts
                .OrderBy(product => product.Price == null)
                .ThenBy(product => product.Price)
                .ThenBy(product => product.ProductId);

        return orderedProducts
            .Take(take)
            .Select(product => new CatalogueCandidate(
                product.ProductId,
                product.ProductName,
                product.ItemCode,
                product.MetalType,
                product.Price,
                product.Description,
                product.GenderCategoryId,
                product.GenderCategory!.Gender!.GenderName,
                product.GenderCategory!.Category!.CategoryName,
                product.Images
                    .OrderBy(image => image.DisplayOrder)
                    .Select(image => new AssistantProductImageDto(
                        image.ImageId,
                        image.ImagePath,
                        image.IsPrimary,
                        image.DisplayOrder))
                    .ToList()));
    }

    private static List<CatalogueCandidate> InterleavePriceExtremes(
        IReadOnlyList<CatalogueCandidate> lowestPriced,
        IReadOnlyList<CatalogueCandidate> highestPriced)
    {
        var candidates = new List<CatalogueCandidate>(
            Math.Min(
                MaximumCatalogueCandidates,
                lowestPriced.Count + highestPriced.Count));
        var seenProductIds = new HashSet<int>();
        for (var index = 0;
             index < Math.Max(lowestPriced.Count, highestPriced.Count);
             index++)
        {
            if (index < lowestPriced.Count &&
                seenProductIds.Add(lowestPriced[index].ProductId))
            {
                candidates.Add(lowestPriced[index]);
            }

            if (index < highestPriced.Count &&
                seenProductIds.Add(highestPriced[index].ProductId))
            {
                candidates.Add(highestPriced[index]);
            }

            if (candidates.Count == MaximumCatalogueCandidates)
            {
                break;
            }
        }

        return candidates;
    }

    private static AssistantCatalogResult CreateReferenceClarification(
        AssistantConversationContext context,
        bool isProductSearch) =>
        new(
            context,
            Array.Empty<AssistantProductDto>(),
            0,
            true,
            "reference",
            isProductSearch);

    private static bool HasAmbiguousSimilarityReference(
        IReadOnlyList<AssistantProductDto> recommendations,
        AssistantConversationContext context)
    {
        if (recommendations.Count < 2)
        {
            return false;
        }

        return (context.Category is null &&
                recommendations.Select(x => x.Category)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Skip(1)
                    .Any()) ||
            (context.Metal is null &&
             recommendations.Select(x => AssistantSlotResolver.CanonicalMetalForReference(x.MetalType))
                 .Distinct(StringComparer.OrdinalIgnoreCase)
                 .Skip(1)
                 .Any());
    }
}
