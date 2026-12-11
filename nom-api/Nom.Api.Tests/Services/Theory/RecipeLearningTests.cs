using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using Nom.Data.Recipe;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.Theory
{
    /// <summary>
    /// The learning mode's reading of a recipe (<see cref="RecipeLearning"/>, docs/architecture/cooking-theory.md, use 3): the
    /// answer's shape as the contract of GET api/Recipe/{id}/learning names it, an ingredient's purpose in the recipe's dish
    /// class only where the line plays the role there, offsets that mark the step's own words, notes without offsets and
    /// without quotes for a withheld recipe, tools read from the words and not from tags, and silence where it is unsure.
    /// </summary>
    public class RecipeLearningTests
    {
        private static RecipeLearning.Line Line(int at, string wording, string food, string? kind = null) => new(at, at, kind, wording, food);

        private static RecipeLearning.Input ButterCake(bool withheld = false) => new(7, "Butter Cake", withheld,
            new[]
            {
                new RecipeLearning.Step(1, "Cream the butter and sugar until light."),
                new RecipeLearning.Step(2, "Beat in the eggs, then fold in the flour and baking powder alternately with the milk."),
                new RecipeLearning.Step(3, "Bake in a moderate oven for forty minutes."),
                new RecipeLearning.Step(4, "Serve plain."),
                new RecipeLearning.Step(5, "For the icing, beat the butter with the powdered sugar and beat again; spread over the cold cake."),
            },
            new[]
            {
                Line(0, "1/2 cup butter", "Butter"),
                Line(1, "1 cup sugar", "Sugar"),
                Line(2, "2 eggs", "Eggs"),
                Line(3, "2 cups flour", "Flour"),
                Line(4, "2 teaspoons baking powder", "Baking Powder"),
                Line(5, "3/4 cup milk", "Milk"),
                Line(6, "Icing:", "Icing", RecipeIngredientLineKind.Note),
                Line(7, "2 tablespoons butter", "Butter"),
                Line(8, "1 cup powdered sugar", "Powdered Sugar"),
            });

        [Fact]
        public void A_line_in_a_dish_class_gets_its_role_s_purpose_there_and_one_in_a_split_off_part_the_general_purpose()
        {
            var answer = RecipeLearning.Read(ButterCake());

            var flour = answer.Ingredients.Single(i => i.LineId == 3);
            flour.Term.Should().Be("flour");
            flour.InContext.Should().BeTrue("a butter cake is a class of the knowledge base and flour plays its flour role there");
            flour.Purpose.Should().StartWith("In a butter cake");
            flour.Source.Should().Be("Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 1.9 \"Flour in Baking\"; "
                + "Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 1.5 \"Flour Streams and Types of Wheat Flour\"; Common knowledge",
                "the answer's source is the works read and common knowledge, as a person reads them, never the raw codes");
            answer.Steps.SelectMany(s => s.Notes).Select(n => n.Source).Concat(answer.Tools.Select(t => t.Source)).Concat(answer.Ingredients.Select(i => i.Source))
                .Should().NotBeEmpty().And.OnlyContain(s => s.Length > 0 && !s.Contains("COMMON") && !s.Contains("THEORY") && !s.Contains("CB-ING"));
            answer.Steps.SelectMany(s => s.Notes).Single(n => n.Term == "cream").Source
                .Should().Be("Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 3.4 \"Functions of Fat in Baking\"; Common knowledge");

            var icingButter = answer.Ingredients.Single(i => i.LineId == 7);
            icingButter.Term.Should().Be("butter");
            icingButter.InContext.Should().BeFalse("the icing is a part the class's section words split off");
            icingButter.Purpose.Should().Be(LearningGlossary.Current.Ingredients.Single(i => i.Term == "butter").Purpose);

            answer.Ingredients.Should().NotContain(i => i.LineId == 6, "a heading is no ingredient line");
            answer.Coverage.Lines.Should().Be(8);
            answer.Coverage.LinesExplained.Should().Be(8);
        }

        [Fact]
        public void A_recipe_in_no_dish_class_gets_the_general_purpose_only()
        {
            var answer = RecipeLearning.Read(new RecipeLearning.Input(8, "Eggs Goldenrod", false,
                new[] { new RecipeLearning.Step(1, "Melt the butter, add the flour and the milk.") },
                new[] { Line(0, "1 tablespoon butter", "Butter"), Line(1, "1 tablespoon flour", "Flour"), Line(2, "1 cup milk", "Milk") }));

            answer.Ingredients.Should().HaveCount(3).And.OnlyContain(i => !i.InContext);
            answer.Ingredients.Select(i => i.Term).Should().Equal("butter", "flour", "milk");
        }

        [Fact]
        public void A_note_marks_the_step_s_own_words_by_offset()
        {
            var input = ButterCake();
            var answer = RecipeLearning.Read(input);

            string Marked(int step, RecipeLearningNoteModel note) =>
                input.Steps.Single(s => s.StepNumber == step).Text!.Substring(note.Start!.Value, note.Length!.Value);

            var first = answer.Steps.Single(s => s.StepNumber == 1).Notes;
            first.Select(n => (n.Kind, n.Term, Marked(1, n))).Should().Equal(("technique", "cream", "Cream"));

            var second = answer.Steps.Single(s => s.StepNumber == 2).Notes;
            second.Select(n => (n.Term, Marked(2, n))).Should().Equal(("beat", "Beat"), ("fold", "fold"));

            var third = answer.Steps.Single(s => s.StepNumber == 3).Notes;
            third.Select(n => (n.Kind, n.Term, Marked(3, n))).Should().Equal(("technique", "bake", "Bake"), ("temperature", "moderate oven", "moderate oven"));

            answer.Steps.Should().NotContain(s => s.StepNumber == 4, "a step with nothing to say is absent");
            answer.Coverage.Steps.Should().Be(5);
            answer.Coverage.StepsWithNotes.Should().Be(4);
        }

        [Fact]
        public void A_stated_oven_heat_is_read_by_its_range_and_marked_as_written()
        {
            const string text = "Preheat the oven to 350°F. Bake 30 minutes, then raise it to 220°C and bake 10 minutes more.";
            var notes = RecipeLearning.NotesIn(text).Where(n => n.Note.Kind == LearningGlossary.TemperatureKind).ToList();

            notes.Select(n => (n.Note.Term, text.Substring(n.Start, n.Length))).Should().Equal(("moderate oven", "350°F"), ("hot oven", "220°C"));
            RecipeLearning.NotesIn("Heat the oil to 350 degrees and fry the fritters.").Should().NotContain(n => n.Note.Kind == LearningGlossary.TemperatureKind,
                "a number of degrees is read as an oven heat only in a sentence that names the oven or baking");
        }

        [Fact]
        public void A_figure_the_food_itself_reaches_is_no_oven_heat()
        {
            RecipeLearning.NotesIn("Bake the loaf until the inside reaches 205 degrees Fahrenheit, about 50 minutes.")
                .Should().NotContain(n => n.Note.Kind == LearningGlossary.TemperatureKind);
            RecipeLearning.NotesIn("Bake until a thermometer in the center registers 200°F.").Should().NotContain(n => n.Note.Kind == LearningGlossary.TemperatureKind);

            const string text = "Roast at 425°F until a thermometer reads 210°F.";
            RecipeLearning.NotesIn(text).Where(n => n.Note.Kind == LearningGlossary.TemperatureKind)
                .Select(n => (n.Note.Term, text.Substring(n.Start, n.Length))).Should().Equal(("hot oven", "425°F"));
        }

        [Fact]
        public void A_celsius_figure_that_converts_the_fahrenheit_one_beside_it_is_not_read_again()
        {
            const string text = "Preheat oven to 350°F (175°C). Bake for 22-25 minutes.";
            RecipeLearning.NotesIn(text).Where(n => n.Note.Kind == LearningGlossary.TemperatureKind)
                .Select(n => (n.Note.Term, text.Substring(n.Start, n.Length))).Should().Equal(("moderate oven", "350°F"));

            const string roast = "Roast at 200°C until a thermometer reads 145°F.";
            RecipeLearning.NotesIn(roast).Where(n => n.Note.Kind == LearningGlossary.TemperatureKind)
                .Select(n => roast.Substring(n.Start, n.Length)).Should().Equal(new[] { "200°C" }, "a figure the food reaches states no oven heat, so it does not set the sentence's unit");
        }

        [Fact]
        public void A_step_word_the_sentence_uses_as_a_noun_or_negates_gets_no_note()
        {
            IEnumerable<string> Terms(string text) => RecipeLearning.NotesIn(text).Select(n => n.Note.Term);

            Terms("Stir until the sugar is melted and of a rich brown color.").Should().NotContain("brown");
            Terms("Wash hands with soap and water.").Should().NotContain("wash");
            Terms("Split and wash the shad.").Should().Contain("wash");
            Terms("Beat two egg yolks and four tablespoonfuls of rich cream together.").Should().Equal("beat");
            Terms("Pass the knife round the egg, the eggs then remaining on the flat slice.").Should().NotContain("slice");
            Terms("Don't strain.").Should().BeEmpty();
            Terms("Mix well, and allow the whole to boil, but not to brown.").Should().Equal("mix", "boil");
            Terms("Add the espresso and pumpkin purée.").Should().NotContain("mash");
            Terms("Stir until it thickens, and serve on buttered toast.").Should().NotContain("toast");
            Terms("If it should prove too acid, cold water may be added.").Should().NotContain("proof");
            Terms("Line a buttered mould with the raisins.").Should().Equal("line", "mould");
        }

        [Fact]
        public void A_rise_or_a_rest_is_marked_at_its_own_word_not_at_let()
        {
            const string text = "Mix all ingredients, let rise, then let it stand ten minutes.";
            RecipeLearning.NotesIn(text).Where(n => n.Note.Term is "rise" or "rest")
                .Select(n => (n.Note.Term, text.Substring(n.Start, n.Length))).Should().Equal(("rise", "rise"), ("rest", "stand"));
        }

        [Fact]
        public void A_withheld_recipe_gets_its_notes_without_offsets_and_its_answer_quotes_nothing()
        {
            var input = ButterCake(withheld: true);
            var answer = RecipeLearning.Read(input);

            answer.Steps.SelectMany(s => s.Notes).Should().NotBeEmpty().And.OnlyContain(n => n.Start == null && n.Length == null);
            answer.Steps.Single(s => s.StepNumber == 5).Notes.Count(n => n.Term == "beat").Should().Be(1);
            answer.Ingredients.Should().HaveCount(8);

            var json = JsonSerializer.Serialize(answer);
            foreach (var step in input.Steps) json.Should().NotContain(step.Text!);
            foreach (var line in input.Lines) json.Should().NotContain(line.Wording!);
        }

        [Fact]
        public void A_tool_is_read_from_the_words_as_a_noun_and_from_an_equipment_line()
        {
            var answer = RecipeLearning.Read(new RecipeLearning.Input(9, "Custard Sauce", false,
                new[]
                {
                    new RecipeLearning.Step(1, "Whisk the yolks with the sugar."),
                    new RecipeLearning.Step(2, "Cook in a double boiler, stirring with a whisk, until it coats the spoon."),
                },
                new[] { Line(0, "4 egg yolks", "Egg Yolks"), Line(1, "1 (9-inch) springform pan", "springform pan", RecipeIngredientLineKind.Equipment) }));

            answer.Steps.Single(s => s.StepNumber == 1).Notes.Select(n => (n.Kind, n.Term)).Should().Equal(("technique", "whisk"));
            answer.Steps.Single(s => s.StepNumber == 2).Notes.Select(n => (n.Kind, n.Term)).Should().Contain(new[] { ("tool", "double boiler"), ("tool", "whisk") });
            answer.Tools.Select(t => t.Term).Should().Equal("double boiler", "whisk", "cake pan");
        }

        [Fact]
        public void A_line_whose_wording_and_food_name_other_families_is_absent()
        {
            LearningGlossary.Ingredient? Family(string wording, string food) => RecipeLearning.FamilyOf(wording, food);

            Family("2 cups grated cheese", "Parmesan Cheese").Should().BeNull("the wording names cheese and the food parmesan: say less when unsure");
            Family("juice of 2 lemons", "Lemon Juice")!.Term.Should().Be("lemon juice", "the wording holds every word of the food's family");
            Family("1/2 cup ice cream", "Vanilla Ice Cream")!.Term.Should().Be("ice cream");
            Family("salt and pepper to taste", "Salt")!.Term.Should().Be("salt");
            Family("a sprig of something", "Mystery")!.Should().BeNull();
            Family("1 cup cream cheese", "Cheese, cream")!.Term.Should().Be("fresh cheese", "a catalog name is read with its first two parts turned round too");
        }

        [Fact]
        public void A_food_named_by_two_families_side_by_side_is_a_food_of_its_own_and_gets_none()
        {
            LearningGlossary.Ingredient? Family(string wording, string food) => RecipeLearning.FamilyOf(wording, food);

            Family("2 slices whole wheat bread", "Whole Wheat Bread")!.Term.Should().Be("bread", "a phrase of its own names whole wheat bread a bread, not whole wheat flour");
            Family("2 slices bread", "Whole Wheat Bread")!.Term.Should().Be("bread");
            Family("8 whole wheat tortillas", "Tortillas")!.Term.Should().Be("tortilla", "the food name says which of the two the wording names");
            Family("2 tablespoons rice wine", "Rice Wine").Should().BeNull("rice wine is neither rice nor a grape wine");
            Family("2 tablespoons Shaoxing rice wine", "Wine, rice").Should().BeNull();
            Family("1 cup graham cracker crumbs", "Graham Cracker Crumbs")!.Term.Should().Be("bread crumbs");
            Family("2 tablespoons cherry brandy", "Cherry Brandy").Should().BeNull("a compound with no phrase of its own still says nothing");
            Family("1 cup whole wheat pastry flour", "Whole Wheat Pastry Flour")!.Term.Should().Be("whole wheat flour", "two families of one role name one kind of food");
            Family("1/2 cup butter, sugar", "Butter")!.Term.Should().Be("butter", "a comma parts two foods");
            Family("2 tablespoons olive oil", "Oil, olive")!.Term.Should().Be("olive oil");
            Family("1 cup sherry or rice wine", "Sherry")!.Term.Should().Be("sherry");
            Family("1 cup sugar (or coconut sugar)", "Sugar")!.Term.Should().Be("sugar", "the sugar that stands alone is still sugar");
            Family("3 cloves garlic, minced", "Garlic")!.Term.Should().Be("garlic", "cloves of garlic are no spice");
        }

        [Fact]
        public void A_compound_food_name_with_a_phrase_of_its_own_gets_its_family()
        {
            LearningGlossary.Ingredient? Family(string wording, string food) => RecipeLearning.FamilyOf(wording, food);

            Family("1 pound liver", "Beef Liver")!.Term.Should().Be("offal");
            Family("1 pound calf's liver, sliced", "Veal Liver")!.Term.Should().Be("offal");
            Family("giblets of 1 chicken", "Chicken Giblets")!.Term.Should().Be("offal");
            Family("2 calf's brains", "Veal Brains")!.Term.Should().Be("offal");
            Family("2 beef kidneys", "Beef Kidneys")!.Term.Should().Be("offal");
            Family("1 can consomme", "Beef Consomme")!.Term.Should().Be("consomme");
            Family("1 cup apple butter", "Apple Butter")!.Term.Should().Be("jam");
            Family("1/2 cup apricot jam", "Apricot Jam")!.Term.Should().Be("jam");
            Family("1/2 pound almond paste", "Almond Paste")!.Term.Should().Be("almond paste");
            Family("1 teaspoon onion juice", "Onion Juice")!.Term.Should().Be("onion");
            Family("1 salt mackerel", "Salt Mackerel")!.Term.Should().Be("fish");
            Family("1/2 cup pomegranate juice", "Pomegranate Juice")!.Term.Should().Be("juice");
            Family("1 spaghetti squash", "Spaghetti Squash")!.Term.Should().Be("squash");
            Family("1 teaspoon peppermint extract", "Peppermint Extract")!.Term.Should().Be("extract");
            Family("2 cups beef gravy", "Beef Gravy")!.Term.Should().Be("gravy");
            Family("4 slices thick-cut bacon", "Turkey Bacon").Should().BeNull("turkey bacon is neither turkey nor pork, and it has no phrase");
            Family("1 cup plain whole milk yogurt", "Whole Milk Yogurt")!.Term.Should().Be("yogurt");
            Family("a teaspoonful of scraped horse-radish", "Radishes").Should().BeNull("the wording names horseradish, the linked food a radish: say nothing rather than the wrong one");
            Family("1 cup powdered sugar", "Sugar")!.Term.Should().Be("sugar", "a compound of the same role as the linked food still lets the food speak");
            Family("a few slices of sponge cake", "Sponge Cake")!.Term.Should().Be("sponge cake");
            Family("1 cup cake crumbs", null)!.Term.Should().Be("cake crumbs", "crumbs of any cake are no sponge cake");
            Family("2 cups stale cake, crumbled", "Pound Cake")!.Term.Should().Be("cake crumbs");
            Family("2 cups stale cake, crumbled", "Pound Cake")!.Definition.Should().NotContainAny("egg", "sponge");
            Family("2 lbs. of currants", "Currants").Should().BeNull("bare currants are dried in a cake and fresh in a jelly, and the line does not say which");
        }

        [Fact]
        public void A_verb_word_after_an_article_or_a_number_is_no_technique()
        {
            RecipeLearning.NotesIn("Bring to a boil, then add 1 pound of sugar and the rest of the cream.")
                .Select(n => n.Note.Term).Should().NotContain(new[] { "boil", "pound", "rest", "cream" });
            RecipeLearning.NotesIn("Add the brown sugar and the baking powder.").Should().BeEmpty();
        }

        [Fact]
        public void The_answer_serialises_to_the_contract_s_names()
        {
            var answer = RecipeLearning.Read(ButterCake(withheld: true));
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(answer, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var root = json.RootElement;

            root.EnumerateObject().Select(p => p.Name).Should().Equal("recipeId", "version", "ingredients", "steps", "tools", "coverage");
            root.GetProperty("version").GetString().Should().StartWith("learning/1:");
            root.GetProperty("ingredients")[0].EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("lineId", "term", "title", "definition", "purpose", "inContext", "source");
            var step = root.GetProperty("steps")[0];
            step.EnumerateObject().Select(p => p.Name).Should().Equal("stepNumber", "notes");
            var note = step.GetProperty("notes")[0];
            note.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("kind", "term", "start", "length", "title", "definition", "purpose", "source");
            note.GetProperty("start").ValueKind.Should().Be(JsonValueKind.Null);
            root.GetProperty("coverage").EnumerateObject().Select(p => p.Name).Should().Equal("lines", "linesExplained", "steps", "stepsWithNotes");
        }
    }
}
