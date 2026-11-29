using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nom.Data;
using Nom.Data.Plan;
using Nom.Data.Shopping;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services
{
    public class HouseholdContainerDeleteTests
    {
        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseInMemoryDatabase(Guid.NewGuid().ToString())
                    .Options,
                new HttpContextAccessor { HttpContext = new DefaultHttpContext() });

        [Fact]
        public async Task Deleting_a_cookbook_deletes_its_entries_too()
        {
            using var db = NewContext();
            db.HouseholdCookbooks.Add(new HouseholdCookbookEntity { Id = 3, HouseholdId = 1, Name = "Ours" });
            db.HouseholdCookbooks.Add(new HouseholdCookbookEntity { Id = 4, HouseholdId = 1, Name = "Kept" });
            db.HouseholdCookbookRecipes.AddRange(
                new HouseholdCookbookRecipeEntity { HouseholdCookbookId = 3, RecipeId = 10 },
                new HouseholdCookbookRecipeEntity { HouseholdCookbookId = 3, RecipeId = 11 },
                new HouseholdCookbookRecipeEntity { HouseholdCookbookId = 3, RecipeId = 12 },
                new HouseholdCookbookRecipeEntity { HouseholdCookbookId = 4, RecipeId = 10 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var service = new CookbookOrchestrationService(db, NullLogger<CookbookOrchestrationService>.Instance);
            (await service.DeleteCookbookAsync(3)).Should().BeTrue();
            db.ChangeTracker.Clear();

            var entries = await db.HouseholdCookbookRecipes.IgnoreQueryFilters().ToListAsync();
            entries.Where(e => e.HouseholdCookbookId == 3).Should().HaveCount(3).And.OnlyContain(e => e.IsDeleted && e.DeletedAt != null);
            entries.Single(e => e.HouseholdCookbookId == 4).IsDeleted.Should().BeFalse();
            (await db.HouseholdCookbooks.IgnoreQueryFilters().SingleAsync(c => c.Id == 3)).IsDeleted.Should().BeTrue();
        }

        [Fact]
        public async Task Deleting_a_shopping_list_deletes_its_items_and_labels_too()
        {
            using var db = NewContext();
            db.HouseholdMembers.Add(new HouseholdMemberEntity { PersonId = 10, HouseholdId = 1 });
            db.ShoppingLists.Add(new ShoppingListEntity { Id = 1, Name = "Week", AuthorId = 10, HouseholdId = 1 });
            db.ShoppingLists.Add(new ShoppingListEntity { Id = 2, Name = "Other", AuthorId = 10, HouseholdId = 1 });
            db.ShoppingListItems.AddRange(
                new ShoppingListItemEntity { ShoppingListId = 1, Name = "Milk" },
                new ShoppingListItemEntity { ShoppingListId = 1, Name = "Eggs" },
                new ShoppingListItemEntity { ShoppingListId = 2, Name = "Flour" });
            db.ShoppingListLabels.Add(new ShoppingListLabelEntity { ShoppingListId = 1, LabelId = 5 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var service = new ShoppingListOrchestrationService(db);
            (await service.DeleteShoppingListAsync(1, 10)).Should().BeTrue();
            db.ChangeTracker.Clear();

            var items = await db.ShoppingListItems.IgnoreQueryFilters().ToListAsync();
            items.Where(i => i.ShoppingListId == 1).Should().HaveCount(2).And.OnlyContain(i => i.IsDeleted);
            items.Single(i => i.ShoppingListId == 2).IsDeleted.Should().BeFalse();
            (await db.ShoppingListLabels.IgnoreQueryFilters().SingleAsync()).IsDeleted.Should().BeTrue();
            (await db.ShoppingListItems.CountAsync()).Should().Be(1);
        }
    }
}
