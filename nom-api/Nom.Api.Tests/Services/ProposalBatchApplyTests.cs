using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Nom.Data;
using Nom.Data.Curation;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>Review CK27P1-1: proposals are applied in batches, and the caller (the link lane) is told each proposal's outcome once, across batches.</summary>
    public class ProposalBatchApplyTests
    {
        [Fact]
        public async Task Proposals_are_applied_in_batches_and_each_outcome_is_reported_once()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var foods = Enumerable.Range(0, 250).Select(i => new IngredientEntity { Name = "food " + i, CurationStatusId = 9001 }).ToList();
            db.Ingredients.AddRange(foods);
            await db.SaveChangesAsync();
            var proposals = foods.Select((f, i) => new FoodCatalogProposalEntity
            {
                Action = FoodProposalAction.Update, IngredientId = i % 50 == 7 ? 999_999 : f.Id, Field = "name", ProposedValue = "Food " + i, Source = "admin:test", Status = FoodProposalStatus.Pending,
            }).ToList();
            db.FoodCatalogProposals.AddRange(proposals);
            await db.SaveChangesAsync();
            var review = new FoodCatalogReviewService(db, Mock.Of<IFoodCatalogAuditService>(), Mock.Of<ICatalogCleanupService>());

            var told = new List<(long Id, bool Applied)>();
            var ids = proposals.Select(p => p.Id).ToList();
            var result = await review.ApplyProposalsAsync(ids.Concat(ids.Take(3)), 1, (id, ok) => told.Add((id, ok)));

            FoodCatalogReviewService.ApplyBatchSize.Should().BeLessThan(ids.Count, "the case crosses batches");
            result.Applied.Should().Be(245);
            result.Skipped.Should().Be(5, "a proposal whose food is gone is skipped, not failed");
            told.Select(t => t.Id).Should().Equal(ids, "each proposal is told once, in order");
            told.Where(t => !t.Applied).Select(t => t.Id).Should().Equal(proposals.Where((p, i) => i % 50 == 7).Select(p => p.Id));
            (await db.Ingredients.AsNoTracking().CountAsync(i => i.Name.StartsWith("Food "))).Should().Be(245);
        }
    }
}
