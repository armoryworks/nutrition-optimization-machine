using System;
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
    /// <summary>Staging checkpoint 12, X9: the pending link groups are listed a page at a time, so a group past the first 500 can be reached.</summary>
    public class LinkGroupsPagingTests
    {
        [Fact]
        public async Task The_link_groups_are_listed_page_by_page_in_one_order_and_every_group_is_reached()
        {
            using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var targets = Enumerable.Range(0, 5).Select(i => new IngredientEntity { Name = "Target " + i, FdcId = (170000 + i).ToString(), CurationStatusId = 9003 }).ToList();
            var wordings = Enumerable.Range(0, 5).Select(i => new IngredientEntity { Name = "wording " + i, CurationStatusId = 9000 }).ToList();
            db.Ingredients.AddRange(targets.Concat(wordings));
            await db.SaveChangesAsync();
            for (var i = 0; i < 5; i++)
            {
                db.FoodCatalogProposals.Add(new FoodCatalogProposalEntity
                {
                    Action = FoodProposalAction.Update, Batch = IngredientLinkService.Batch, IngredientId = wordings[i].Id, Field = FoodCatalogReviewService.FdcLinkField,
                    CurrentValue = wordings[i].Name, ProposedValue = targets[i].Id.ToString(), FdcId = targets[i].FdcId, Source = "ai:fake", Status = FoodProposalStatus.Pending,
                });
            }
            await db.SaveChangesAsync();
            var review = new FoodCatalogReviewService(db, Mock.Of<IFoodCatalogAuditService>(), Mock.Of<ICatalogCleanupService>());

            var all = await review.GetLinkGroupsAsync("ai", null, 500);
            var paged = new System.Collections.Generic.List<long>();
            for (var skip = 0; ; skip += 2)
            {
                var page = await review.GetLinkGroupsAsync("ai", null, 2, skip);
                if (page.Count == 0) break;
                paged.AddRange(page.Select(g => g.TargetIngredientId));
            }

            all.Should().HaveCount(5);
            paged.Should().Equal(all.Select(g => g.TargetIngredientId), "the pages follow the listing's one order with no group left out or repeated");
            (await review.GetLinkGroupsAsync("ai", null, 500, 4)).Select(g => g.TargetIngredientId).Should().Equal(all[4].TargetIngredientId);
            (await review.GetLinkGroupsAsync("ai", null, 500, -3)).Should().HaveCount(5);
        }
    }
}
