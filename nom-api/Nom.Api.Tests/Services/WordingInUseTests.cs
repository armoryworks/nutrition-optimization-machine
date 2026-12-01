using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Recipe;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The one definition of a wording still in use that the purge and its scan share (staging checkpoint 13, Y7 and Y8): a
    /// text stands in a value as a run of whole words, each mark that is no letter or digit a word of its own; a line not taken
    /// holds it (live, then retired), or a catalog food's name; a food named from lines never does.
    /// </summary>
    public class WordingInUseTests
    {
        [Theory]
        [InlineData("mix-ins*", "½ to 1½ cups mix-ins* (such as berries)", true)]
        [InlineData("red wine vinegar or white wine vinegar, to taste", "¼ cup red wine vinegar or white wine vinegar", false)]
        [InlineData("baby bella mushrooms", "8 oz Baby Bella mushrooms, sliced", true)]
        [InlineData("bella mushrooms", "8 oz baby bellamushrooms", false)]
        [InlineData("mixed berries, fresh or frozen*", "2 cups (325g) mixed berries, fresh or frozen (do not thaw)*", false)]
        public void A_text_stands_in_a_value_only_as_a_run_of_whole_words(string text, string value, bool found)
        {
            new WordingFinder(new[] { text }).Find(value).Any().Should().Be(found);
        }

        [Fact]
        public void A_redaction_replaces_only_where_a_picked_text_stands_and_keeps_json_readable()
        {
            var finder = new WordingFinder(new[] { "for garnish: drizzle of honey", "honey" });
            string Hash(string span) => $"(gone:{span.Length})";
            finder.Redact("→ For garnish: Drizzle of honey · used in 20 recipes", i => i == 0, Hash).Should().Be("→ (gone:29) · used in 20 recipes");
            finder.Redact("2 tbsp honey", i => i == 0, Hash).Should().Be("2 tbsp honey");
            var json = finder.RedactJson("{\"wording\":\"honey\",\"examples\":[\"For garnish: drizzle of honey\",\"2 tbsp honey\"],\"lines\":2}", i => i == 0, Hash);
            json.Should().Be("{\"wording\":\"honey\",\"examples\":[\"(gone:29)\",\"2 tbsp honey\"],\"lines\":2}");
            WordingFinder.JsonStrings(json).Should().BeEquivalentTo("honey", "(gone:29)", "2 tbsp honey");
            finder.RedactJson("not json: for garnish: drizzle of honey", i => i == 0, Hash).Should().Be("not json: (gone:29)");
        }

        [Fact]
        public async Task A_line_not_taken_holds_a_text_live_before_retired_and_a_catalog_name_holds_it_but_a_food_named_from_lines_never_does()
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var catalog = new IngredientEntity { Name = "Snacks, kale chips", CurationStatusId = (long)CurationStatusEnum.Curated };
            var named = new IngredientEntity { Name = "kate's tahini dressing", CurationStatusId = (long)CurationStatusEnum.NonCurated };
            db.Ingredients.AddRange(catalog, named);
            db.Recipes.AddRange(
                new RecipeEntity { Id = 1, Name = "Taken", RecipeIngredients = new System.Collections.Generic.List<RecipeIngredientEntity> { new RecipeIngredientEntity { IngredientId = 2, RawLine = "1 cup sweet relish, homemade", SortOrder = 0 } } },
                new RecipeEntity { Id = 2, Name = "Live", RecipeIngredients = new System.Collections.Generic.List<RecipeIngredientEntity> { new RecipeIngredientEntity { IngredientId = 2, RawLine = "2 tbsp sweet relish", SortOrder = 0 } } },
                new RecipeEntity { Id = 3, Name = "Retired", IsDeleted = true, RecipeIngredients = new System.Collections.Generic.List<RecipeIngredientEntity> { new RecipeIngredientEntity { IngredientId = 2, RawLine = "3 tbsp sweet relish, homemade", SortOrder = 0, IsDeleted = true } } });
            await db.SaveChangesAsync();

            var use = await WordingInUse.LoadAsync(db, new long[] { 1 }, new[] { "sweet relish", "sweet relish, homemade", "kale chips", "kate's tahini dressing", "1 cup sweet relish, homemade" });

            use.Use(WordingFinder.Key("sweet relish")!).Should().Be(WordingUse.LiveLine);
            use.Use(WordingFinder.Key("sweet relish, homemade")!).Should().Be(WordingUse.RetainedLine);
            use.Use(WordingFinder.Key("kale chips")!).Should().Be(WordingUse.CatalogName);
            use.IsFree(WordingFinder.Key("kate's tahini dressing")!).Should().BeTrue("a food named from a line is no use of its wording");
            use.IsFree(WordingFinder.Key("1 cup sweet relish, homemade")!).Should().BeTrue("only the recipe being purged holds it");
        }

        [Fact]
        public async Task A_line_not_taken_holds_a_text_in_its_normalized_wording_too()
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            db.Ingredients.Add(new IngredientEntity { Id = 2, Name = "unsalted butter, softened", CurationStatusId = (long)CurationStatusEnum.NonCurated });
            db.Recipes.AddRange(
                new RecipeEntity { Id = 1, Name = "Taken", RecipeIngredients = new System.Collections.Generic.List<RecipeIngredientEntity> { new RecipeIngredientEntity { IngredientId = 2, RawLine = "1 cup unsalted butter, softened", SortOrder = 0 } } },
                new RecipeEntity { Id = 2, Name = "Live", RecipeIngredients = new System.Collections.Generic.List<RecipeIngredientEntity>
                {
                    new RecipeIngredientEntity { IngredientId = 2, RawLine = "1 cup unsalted butter (2 sticks), softened", SortOrder = 0 },
                    new RecipeIngredientEntity { IngredientId = 2, RawLine = "juice of 1 lemon", SortOrder = 1 },
                } });
            await db.SaveChangesAsync();

            var use = await WordingInUse.LoadAsync(db, new long[] { 1 }, new[] { "unsalted butter, softened", "lemon juice", "1 cup unsalted butter, softened" });

            use.Use(WordingFinder.Key("unsalted butter, softened")!).Should().Be(WordingUse.LiveLine, "food names, keys and aliases are formed from a line's normalized wording, which drops a parenthetical anywhere");
            use.Use(WordingFinder.Key("lemon juice")!).Should().Be(WordingUse.LiveLine);
            use.IsFree(WordingFinder.Key("1 cup unsalted butter, softened")!).Should().BeTrue();
        }
    }
}
