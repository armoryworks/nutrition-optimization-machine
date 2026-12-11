using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Nom.Orch.Services.Support;
using Xunit;

namespace Nom.Api.Tests.Services.Theory
{
    /// <summary>
    /// The learning mode's glossary files (<see cref="LearningGlossary"/>, docs/architecture/cooking-theory.md, use 3): every
    /// row with its source, roles and classes only of the knowledge base, no food-safety figure and no health, nutrition or
    /// allergy advice, and the files part of the answer's version.
    /// </summary>
    public class LearningGlossaryTests
    {
        private const string IngredientsHeader = "term\ttitle\twords\trole\tdefinition\tpurpose\tsource\n";
        private const string PurposesHeader = "role\tclass\tpurpose\tsource\n";
        private const string NotesHeader = "kind\tterm\ttitle\twords\treading\tlow_f\thigh_f\tdefinition\tpurpose\tsource\n";

        private static LearningGlossary Parse(string ingredients = "", string purposes = "", string notes = "") =>
            LearningGlossary.Parse(IngredientsHeader + ingredients, PurposesHeader + purposes, NotesHeader + notes, CookingTheory.Current);

        private static string Resource(string name)
        {
            using var stream = typeof(LearningGlossary).Assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        [Fact]
        public void The_committed_files_read_with_a_source_on_every_row()
        {
            var glossary = LearningGlossary.Current;

            glossary.Ingredients.Should().HaveCountGreaterThan(100);
            glossary.Purposes.Should().HaveCountGreaterThan(40);
            glossary.Notes.Count(n => n.Kind == LearningGlossary.TechniqueKind).Should().BeGreaterThan(50);
            glossary.Notes.Count(n => n.Kind == LearningGlossary.ToolKind).Should().BeGreaterThan(40);
            glossary.Notes.Count(n => n.Kind == LearningGlossary.TemperatureKind).Should().BeGreaterThan(10);
            glossary.Ingredients.Should().OnlyContain(i => i.Source.Length > 0);
            glossary.Purposes.Should().OnlyContain(p => p.Source.Length > 0);
            glossary.Notes.Should().OnlyContain(n => n.Source.Length > 0);
        }

        [Fact]
        public void Every_dish_class_of_the_knowledge_base_has_a_purpose_for_each_role_it_must_have()
        {
            var glossary = LearningGlossary.Current;
            foreach (var dish in CookingTheory.Current.Classes)
                foreach (var role in dish.Must)
                    glossary.PurposeOf(role, dish.Key).Should().NotBeNull($"{dish.Key} must have {role}, so the learning mode says what it does there");
        }

        [Fact]
        public void No_text_states_a_food_safety_figure_or_a_time_to_hold_food()
        {
            var figure = new Regex(@"\d+\s*(?:°|degrees|F\b|C\b)|\b\d+\s*(?:minutes?|hours?|days?)\b", RegexOptions.IgnoreCase);
            var glossary = LearningGlossary.Current;
            var texts = glossary.Ingredients.SelectMany(i => new[] { (i.Term, i.Definition), (i.Term, i.Purpose) })
                .Concat(glossary.Purposes.Select(p => (p.Role + " " + p.ClassKey, p.Text)))
                .Concat(glossary.Notes.Where(n => n.Term != "boiling point").SelectMany(n => new[] { (n.Term, n.Definition), (n.Term, n.Purpose) }));

            foreach (var (term, text) in texts)
            {
                figure.IsMatch(text).Should().BeFalse($"{term} states a figure: {text}");
                LearningGlossary.Forbidden.IsMatch(text).Should().BeFalse($"{term} gives advice the learning mode never gives: {text}");
            }
            glossary.Notes.Single(n => n.Term == "boiling point").Definition.Should().Contain("212 F", "the boiling point of water is plain physics, the one figure the glossary states");
        }

        [Fact]
        public void A_row_that_gives_safety_health_or_allergy_advice_is_refused()
        {
            var act = () => Parse(ingredients: "chicken\tChicken\tchicken\t-\tThe meat of the hen.\tCook it to a safe internal temperature.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*never says*");

            act = () => Parse(ingredients: "oats\tOats\toats\toats\tRolled oats.\tThey are good for your heart.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*never says*");

            act = () => Parse(notes: "technique\tsear\tSearing\tsear\tverb\t-\t-\tTo sear.\tIt avoids allergens.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*never says*");
        }

        [Fact]
        public void A_row_without_a_source_or_with_a_role_or_class_the_knowledge_base_does_not_define_is_refused()
        {
            var act = () => Parse(ingredients: "flour\tFlour\tflour\tflour\tGround grain.\tIt gives body.\t-\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*cites no source*");

            act = () => Parse(ingredients: "flour\tFlour\tflour\tbinder\tGround grain.\tIt gives body.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*no food role*");

            act = () => Parse(purposes: "flour\tsponge-cake\tIn a sponge cake.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*no class*");

            act = () => Parse(notes: "temperature\toven\tOven\toven\trange\t-\t-\tAn oven.\tIt bakes.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*ordered range*");

            act = () => Parse(notes: "technique\tsear\tSearing\tsear\tverb\t-\t-\tTo sear.\tIt browns.\tCOMMON\ntechnique\tsear\tSearing\tsear\tverb\t-\t-\tTo sear.\tIt browns.\tCOMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*stands twice*");
        }

        [Fact]
        public void A_citation_of_a_place_the_register_does_not_record_as_read_is_refused()
        {
            const string row = "flour\tFlour\tflour\tflour\tGround grain.\tIt gives body.\t";

            Parse(ingredients: row + "CB-ING 1.9 \"Flour in Baking\"; COMMON; THEORY flour\n").Ingredients.Single().Source
                .Should().Be("CB-ING 1.9 \"Flour in Baking\"; COMMON; THEORY flour");

            var act = () => Parse(ingredients: row + "CB-ING \"Wheat Flour\"; THEORY flour\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*does not record as read*");

            act = () => Parse(ingredients: row + "CB-ING 1.9 \"Wheat Flour\"\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*does not record as read*");

            act = () => Parse(ingredients: row + "ESCOFFIER\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*does not record as read*");

            act = () => Parse(ingredients: row + "COMMON; THEORY binder\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*no role or class*");

            act = () => Parse(ingredients: row + "COMMON; COMMON\n");
            act.Should().Throw<InvalidDataException>().WithMessage("*one place twice*");
        }

        [Fact]
        public void A_source_reads_as_the_work_s_title_and_section_or_common_knowledge_never_as_a_code()
        {
            var glossary = LearningGlossary.Current;

            glossary.Readable("CB-ING 2.5 \"The Application of Sugar\"; COMMON; THEORY butter-cake")
                .Should().Be("Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 2.5 \"The Application of Sugar\"; Common knowledge");
            glossary.Readable("FARMER II \"Ways of Cooking\"")
                .Should().Be("The Boston Cooking-School Cook Book (1906 revision), public domain in the US, section II \"Ways of Cooking\"");
            glossary.Readable("COMMON").Should().Be("Common knowledge");
            glossary.Readable("COMMON; THEORY flour").Should().Be("Common knowledge");
            glossary.Readable("THEORY flour").Should().Be("Common knowledge", "the knowledge base's own row is no work a reader can look up");
            glossary.Readable("CB-ING 3.4 \"Functions of Fat in Baking\"; COMMON; THEORY fat; CB-ING 3.4 \"Functions of Fat in Baking\"; COMMON; THEORY butter-cake")
                .Should().Be("Understanding Ingredients for the Canadian Baker, CC BY 4.0, section 3.4 \"Functions of Fat in Baking\"; Common knowledge",
                    "an ingredient's source and its purpose's in the dish class each name a place once");

            var code = new Regex(@"\b(?:COMMON|THEORY|CB-ING|MPPD|FARMER|ESCOFFIER)\b");
            foreach (var source in glossary.Ingredients.Select(i => i.Source).Concat(glossary.Purposes.Select(p => p.Source))
                         .Concat(glossary.Notes.Where(n => n.Kind != LearningGlossary.NoneKind).Select(n => n.Source)))
                code.IsMatch(glossary.Readable(source)).Should().BeFalse($"\"{source}\" reads without its codes");
        }

        [Fact]
        public void A_register_row_without_its_address_or_the_date_it_was_read_is_refused()
        {
            const string header = "code\tplace\ttitle\twork\turl\tread\n";
            var act = () => LearningGlossary.Parse(IngredientsHeader, PurposesHeader, NotesHeader,
                header + "FARMER\tII\tWays of Cooking\tThe Boston Cooking-School Cook Book\t-\t2026-12-10\n", CookingTheory.Current);
            act.Should().Throw<InvalidDataException>().WithMessage("*empty cell*");

            act = () => LearningGlossary.Parse(IngredientsHeader, PurposesHeader, NotesHeader,
                header + "FARMER\tII\tWays of Cooking\tThe Boston Cooking-School Cook Book\thttps://www.gutenberg.org/ebooks/65061\tlater\n", CookingTheory.Current);
            act.Should().Throw<InvalidDataException>().WithMessage("*no date read*");
        }

        [Fact]
        public void Every_place_the_register_records_is_cited_and_every_cited_row_names_one()
        {
            var glossary = LearningGlossary.Current;
            var sources = glossary.Ingredients.Select(i => i.Source).Concat(glossary.Purposes.Select(p => p.Source)).Concat(glossary.Notes.Select(n => n.Source)).ToList();

            glossary.Places.Should().HaveCountGreaterThan(30);
            foreach (var place in glossary.Places)
                sources.Should().Contain(s => s.Split(';').Select(p => p.Trim()).Contains(place.Citation), $"{place.Citation} is recorded as read, so a row cites it");
            sources.Should().NotContain(s => s.Contains("CB-ING \"") || s.Contains("MPPD \"") || s == "ESCOFFIER; COMMON" || s.StartsWith("FARMER ways"),
                "a citation names the passage read, not a chapter guessed from a contents page");
        }

        [Fact]
        public void The_rows_read_against_their_sources_say_what_the_sources_say()
        {
            var glossary = LearningGlossary.Current;
            string Purpose(string term) => glossary.Ingredients.Single(i => i.Term == term).Purpose;
            LearningGlossary.Note Note(string kind, string term) => glossary.Notes.Single(n => n.Kind == kind && n.Term == term);

            Purpose("cornstarch").Should().Contain("translucent", "CB-ING 9.1: regular cornstarch makes a cloudy solution, not a clear one");
            Purpose("rye flour").Should().NotContain("sour", "CB-ING 1.10: the sourness of rye bread is the sourdough's, not the flour's");
            Purpose("rye flour").Should().NotContain("little gluten", "CB-ING 1.10: rye lacks glutenin, the protein that makes dough stretch");
            Purpose("cocoa").Should().Contain("Dutch-process", "CB-ING 7.6: Dutch-process cocoa is no acid for baking soda");
            glossary.Ingredients.Single(i => i.Term == "gelatin").Source.Should().StartWith("CB-ING 9.1");
            Note("temperature", "hot fat").Definition.Should().Contain("about a minute", "FARMER II: the bread cube browns in forty seconds to a minute");
            Note("temperature", "thread stage").Source.Should().Contain("FARMER XXXIII \"Boiled Sugar for Confections\"");
            Note("temperature", "hard ball").Purpose.Should().NotContain("marshmallow", "FARMER XXXIII boils caramels to the firm ball, and no source read puts marshmallows there");
            Note("technique", "braise").Definition.Should().NotContain("a little liquid", "ESCOFFIER 247 covers the meat with stock");
            Note("technique", "caramelize").Source.Should().NotContain("MPPD", "MPPD 1.3 is on crystals, not on browning sugar");
            Purpose("arrowroot").Should().NotContain("delicate soups", "CB-ING 9.1 is cited, not copied: every row is in NOM's own words");
        }

        [Fact]
        public void The_answer_s_version_is_the_hash_of_the_glossary_files_and_the_knowledge_base()
        {
            var assembly = typeof(LearningGlossary).Assembly;
            var expected = DietTextSignature.Of(Encoding.UTF8.GetBytes(string.Join(":",
                LearningGlossary.Version,
                DietTextSignature.Of(assembly, LearningGlossary.IngredientsResource),
                DietTextSignature.Of(assembly, LearningGlossary.PurposesResource),
                DietTextSignature.Of(assembly, LearningGlossary.NotesResource),
                DietTextSignature.Of(assembly, LearningGlossary.SourcesResource),
                CookingTheory.Signature)));

            LearningGlossary.Signature.Should().Be(expected);
            LearningGlossary.AnswerVersion.Should().Be("learning/1:" + expected);
            Resource(LearningGlossary.NotesResource).Should().Contain("\nnone\t", "the notes file hides the food names that hold a technique's word");
        }
    }
}
