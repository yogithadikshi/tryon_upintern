using Microsoft.EntityFrameworkCore;
using TryonBackend.Data;
using TryonBackend.Services;
using Xunit;

namespace TryonBackend.Tests;

public sealed class AssistantCatalogQueryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BuildCandidateQuery_TranslatesFilteredEntityOrderingBeforeProjection(
        bool highestPriced)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(
                "Server=(local);Database=tryon;Integrated Security=True;TrustServerCertificate=True")
            .Options;
        using var db = new ApplicationDbContext(options);

        var filteredProducts = db.Products
            .AsNoTracking()
            .Where(product =>
                product.IsActive &&
                product.GenderCategory!.IsActive &&
                product.GenderCategory.Gender!.IsActive &&
                product.GenderCategory.Category!.IsActive)
            .Where(product => product.GenderCategory!.GenderId == 93)
            .Where(product => product.GenderCategory!.CategoryId == 28)
            .Where(product => product.MetalType == "Gold")
            .Where(AssistantSlotResolver.BuildBudgetPredicate(20000m, 70000m));

        var sql = AssistantCatalogService.BuildCandidateQuery(
                filteredProducts,
                highestPriced,
                take: 50)
            .ToQueryString();

        Assert.Contains("TOP(", sql);
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("[IsActive]", sql);
        Assert.Contains("[GenderId]", sql);
        Assert.Contains("[CategoryId]", sql);
        Assert.Contains("[MetalType]", sql);
        Assert.Contains("[Price]", sql);
        Assert.Contains("20000", sql);
        Assert.Contains("70000", sql);
        if (highestPriced)
        {
            Assert.Contains("DESC", sql);
        }
    }
}
