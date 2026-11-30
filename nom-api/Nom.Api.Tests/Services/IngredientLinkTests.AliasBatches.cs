using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data.Recipe;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services
{
    public partial class IngredientLinkTests
    {
        private static async Task<(IngredientEntity Onion, IngredientEntity Carrots, IngredientEntity Wide)> SeedBatchFoodsAsync(Nom.Data.ApplicationDbContext db)
        {
            var (_, _, _, carrots, yellowOnion) = await SeedAliasedFoodsAsync(db);
            var wide = new IngredientEntity { Name = "Sweet Potato", CurationStatusId = 9003 };
            db.Ingredients.Add(wide);
            await db.SaveChangesAsync();
            await AliasAsync(db, yellowOnion, "yellow onions");
            await AliasAsync(db, yellowOnion, "diced yellow onion");
            await AliasAsync(db, carrots, "chopped carrots");
            db.IngredientAliases.AddRange(Enumerable.Range(1, IngredientLinkService.AliasBatchSize + 1)
                .Select(i => new IngredientAliasEntity { IngredientId = wide.Id, AliasName = $"{i} sweet potatoes" }));
            await db.SaveChangesAsync();
            return (yellowOnion, carrots, wide);
        }

        [Fact]
        public async Task Classification_writes_whole_foods_in_batches_each_with_its_own_stamp_and_its_dry_run_gives_the_applys_figures()
        {
            using var db = NewContext();
            var (onion, carrots, wide) = await SeedBatchFoodsAsync(db);
            var linker = Linker(db, new FakeMatcher());

            var dry = await linker.ClassifyAliasesAsync(apply: false, Reviewer);
            var applied = await linker.ClassifyAliasesAsync(apply: true, Reviewer);

            dry.Should().BeEquivalentTo(applied, o => o.Excluding(r => r.Applied).Excluding(r => r.Stamps));
            applied.Should().BeEquivalentTo(new { Applied = true, NameKey = IngredientLinkService.AliasBatchSize + 3, NameMatch = 1, Batches = 2, Skipped = 0 });
            applied.Stamps.Should().HaveCount(2).And.BeInAscendingOrder().And.OnlyHaveUniqueItems();
            var journal = await db.AuditLogEntries.AsNoTracking().ToListAsync();
            journal.GroupBy(e => e.Timestamp).Select(g => g.Select(e => e.EntityId).Distinct().Order().ToList()).Should().BeEquivalentTo(new[]
            {
                new[] { carrots.Id, onion.Id }.Order().ToList(),
                new[] { wide.Id }.ToList(),
            }, "a food's marks are never split between two statements, and a food with more than a batch's worth stands alone");
            journal.Select(e => e.Timestamp).Distinct().Should().BeEquivalentTo(applied.Stamps);
        }

        [Fact]
        public async Task Classification_undo_by_stamp_takes_back_exactly_that_batch_and_its_dry_run_changes_nothing()
        {
            using var db = NewContext();
            var (onion, carrots, wide) = await SeedBatchFoodsAsync(db);
            var linker = Linker(db, new FakeMatcher());
            var applied = await linker.ClassifyAliasesAsync(apply: true, Reviewer);
            var wideStamp = (await db.AuditLogEntries.AsNoTracking().FirstAsync(e => e.EntityId == wide.Id)).Timestamp;

            var dry = await linker.UndoAliasClassificationAsync(DateTime.MinValue, Reviewer, apply: false, stamp: wideStamp);
            (await db.IngredientAliases.CountAsync(a => a.SourceContext == null)).Should().Be(0, "a dry run writes nothing");
            var undone = await linker.UndoAliasClassificationAsync(DateTime.MinValue, Reviewer, apply: true, stamp: wideStamp);

            dry.Should().BeEquivalentTo(undone, o => o.Excluding(r => r.Applied));
            undone.Should().BeEquivalentTo(new { Applied = true, Restored = IngredientLinkService.AliasBatchSize + 1, Skipped = 0, Batches = 1 });
            undone.Stamps.Should().Equal(wideStamp);
            (await db.IngredientAliases.CountAsync(a => a.IngredientId == wide.Id && a.SourceContext == null)).Should().Be(IngredientLinkService.AliasBatchSize + 1);
            (await ContextOfAsync(db, onion, "yellow onions")).Should().Be("deterministic:recheck:name-key");
            (await ContextOfAsync(db, carrots, "chopped carrots")).Should().Be("deterministic:recheck:name-match");
            (await db.AuditLogEntries.CountAsync()).Should().Be(3);

            var resumed = await linker.ClassifyAliasesAsync(apply: true, Reviewer);
            resumed.Should().BeEquivalentTo(new { NameKey = IngredientLinkService.AliasBatchSize + 1, Batches = 1 }, "a run that did not finish is finished by running it again");
            applied.Stamps.Should().NotContain(resumed.Stamps);
        }
    }
}
