using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Nom.Data;
using Nom.Data.Recipe;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// The one list of places that can hold a line's wording, which the purge's plan, its scan and the sweep all read
    /// (staging checkpoint 15, A7), so a new place is added here once. A whole place holds a wording as its whole value (a
    /// food named from a line, an alias, a proposal keyed by a wording, a wording lane's subject, the name a purge gave a
    /// food); a quoting place holds one anywhere in its value (a reason, a lane decision's JSON, a journal value, a
    /// description, a frozen reading). The texts of the whole places are where a wording a purge left behind is found again
    /// after its lines are gone: the next purge reads those that stand in its batch's lines, the sweep reads them all.
    /// </summary>
    public static class WordingPlaces
    {
        public const string FoodName = "recipe.Ingredient.Name";
        public const string FoodNameNormalized = "recipe.Ingredient.NameNormalized";
        public const string FoodPluralName = "recipe.Ingredient.PluralName";
        public const string FoodPluralNameNormalized = "recipe.Ingredient.PluralNameNormalized";
        public const string FoodDescription = "recipe.Ingredient.Description";
        public const string AliasName = "recipe.IngredientAlias.AliasName";
        public const string ProposalCurrentValue = "curation.FoodCatalogProposal.CurrentValue";
        public const string ProposalProposedValue = "curation.FoodCatalogProposal.ProposedValue";
        public const string ProposalReason = "curation.FoodCatalogProposal.Reason";
        public const string DecisionSubject = "curation.LaneDecision.Subject";
        public const string DecisionSignals = "curation.LaneDecision.SignalsJson";
        public const string DecisionVerdicts = "curation.LaneDecision.VerdictsJson";
        public const string DecisionAudit = "curation.LaneDecision.AuditJson";
        public const string FreezeAsName = "recipe.IngredientDietFreeze.AsName";
        public const string FreezeReading = "recipe.IngredientDietFreeze.Reading";
        public const string Wording = "recipe.IngredientWording.Wording";
        public const string JournalPrefix = "audit.AuditLogEntry (";

        /// <summary>One place: its name as the scan reports it, and whether its whole value can be a wording.</summary>
        public sealed record Place(string Name, bool Whole);

        /// <summary>Every place, whole ones first. The journal's places are one per entity it reads (<see cref="Journal"/>).</summary>
        public static readonly IReadOnlyList<Place> All = new[]
        {
            new Place(FoodName, true), new Place(FoodNameNormalized, true), new Place(FoodPluralName, true), new Place(FoodPluralNameNormalized, true),
            new Place(AliasName, true), new Place(ProposalCurrentValue, true), new Place(DecisionSubject, true),
            new Place(DecisionSignals, true), new Place(FreezeAsName, true),
            new Place(FoodDescription, false), new Place(ProposalProposedValue, false), new Place(ProposalReason, false), new Place(DecisionVerdicts, false),
            new Place(DecisionAudit, false), new Place(FreezeReading, false), new Place(Wording, false),
        };

        /// <summary>The journal's place for the rows of one entity.</summary>
        public static string Journal(string entityType) => JournalPrefix + entityType + ")";

        /// <summary>Whether <paramref name="place"/> is one of <see cref="All"/> or a journal place.</summary>
        public static bool Known(string place) => All.Any(p => p.Name == place) || place.StartsWith(JournalPrefix, StringComparison.Ordinal);

        private static readonly Regex OwnId = new(@"\s*\((\d+)\)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// The text a whole value holds, lower case and trimmed: a food's or a purge-given name without the " (id)" its own id
        /// added and without the " (deleted #id)" or " (merged into #id)" a merge added; null for no text or one a purge already
        /// replaced.
        /// </summary>
        public static string? TextOf(string? value, long? ownId = null)
        {
            if (string.IsNullOrWhiteSpace(value) || value.StartsWith(RecipeRemovalService.PurgedValuePrefix, StringComparison.Ordinal)) return null;
            var text = value.Trim();
            foreach (var mark in new[] { RecipeRemovalService.TombstoneMark, RecipeRemovalService.MergedMark })
            {
                var at = text.IndexOf(mark, StringComparison.Ordinal);
                if (at > 0) text = text[..at];
            }

            if (ownId is { } id && OwnId.Match(text) is { Success: true } m && m.Groups[1].Value == id.ToString(CultureInfo.InvariantCulture)) text = text[..m.Index];
            text = text.Trim().ToLowerInvariant();
            return text.Length == 0 ? null : text;
        }

        /// <summary>The text of a wording lane's subject ("wording:" and its key); null for any other subject.</summary>
        public static string? SubjectText(string? subject) =>
            subject != null && subject.StartsWith(WordingSubject, StringComparison.Ordinal) ? TextOf(subject[WordingSubject.Length..]) : null;

        private const string WordingSubject = "wording:";

        /// <summary>
        /// Every text a whole place holds, with its place: the names, stored names and plurals of the foods named from lines
        /// (no FDC id, not curated, live or deleted), every alias but the USDA description, the wording every link proposal is
        /// keyed by, the keys of the wording lanes' subjects, the wording and the example lines of the
        /// link re-check's decisions (its subject is the food and that wording), and the names a purge gave foods; deleted rows
        /// included. A value a purge already replaced is none.
        /// </summary>
        public static async IAsyncEnumerable<(string Place, string Text)> WholeTextsAsync(ApplicationDbContext db, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var f in FoodNamesOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                foreach (var (place, value) in new[] { (FoodName, f.Name), (FoodNameNormalized, f.NameNormalized), (FoodPluralName, f.PluralName), (FoodPluralNameNormalized, f.PluralNameNormalized) })
                    if (TextOf(value, f.Id) is { } text) yield return (place, text);
            }

            await foreach (var a in AliasNamesOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
                if (TextOf(a) is { } text) yield return (AliasName, text);

            await foreach (var value in LinkWordingsOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
                if (!Numeric(value) && TextOf(value) is { } text) yield return (ProposalCurrentValue, text);

            await foreach (var d in DecisionsOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                if (SubjectText(d.Subject) is { } text) yield return (DecisionSubject, text);
                if (d.Lane != LinkRecheckService.Lane || d.Signals == null || LaneJournal.Read<LinkRecheckService.LinkRecheckSignals>(d.Signals) is not { } signals) continue;
                if (TextOf(signals.Wording) is { } wording) yield return (DecisionSubject, wording);
                foreach (var example in signals.Examples ?? Array.Empty<string>())
                    if (TextOf(example) is { } line) yield return (DecisionSignals, line);
            }

            await foreach (var f in FrozenNamesOf(db).AsAsyncEnumerable().WithCancellation(cancellationToken))
                if (TextOf(f.Name, f.Id) is { } text) yield return (FreezeAsName, text);
        }

        /// <summary>A food's names as the whole places read them.</summary>
        public sealed record FoodNames(long Id, string Name, string? NameNormalized, string? PluralName, string? PluralNameNormalized);

        /// <summary>A lane decision's subject, and its signals where the lane is the link re-check.</summary>
        public sealed record Decision(string Lane, string Subject, string? Signals);

        /// <summary>A name a purge gave a food, with the food.</summary>
        public sealed record FrozenName(long Id, string? Name);

        /// <summary>The names of the foods named from lines (no FDC id, not curated), live or deleted.</summary>
        internal static IQueryable<FoodNames> FoodNamesOf(ApplicationDbContext db) =>
            db.Ingredients.IgnoreQueryFilters().AsNoTracking()
                .Where(i => (i.FdcId == null || i.FdcId == "") && i.CurationStatusId != (long)CurationStatusEnum.Curated)
                .Select(i => new FoodNames(i.Id, i.Name, i.NameNormalized, i.PluralName, i.PluralNameNormalized));

        /// <summary>Every alias name, live or deleted, but catalog text: the USDA description's, and the one a catalog merge kept of a catalog food it merged away (<see cref="CatalogRetiredContextsOf"/>).</summary>
        internal static IQueryable<string> AliasNamesOf(ApplicationDbContext db) =>
            db.IngredientAliases.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.SourceContext == null || (a.SourceContext != IngredientLinkService.UsdaDescriptionContext && !CatalogRetiredContextsOf(db).Contains(a.SourceContext)))
                .Select(a => a.AliasName);

        /// <summary>
        /// The source contexts ("retired:" and the food's id) under which a merge keeps the name of a catalog food it merged away
        /// (a USDA food or a curated one, live or deleted) as an alias of the food it kept: catalog text, never a line's wording
        /// (staging checkpoint 16, B7: 61 USDA descriptions kept so on 2026-11-13 and 11-17).
        /// </summary>
        internal static IQueryable<string> CatalogRetiredContextsOf(ApplicationDbContext db) =>
            db.Ingredients.IgnoreQueryFilters()
                .Where(i => (i.FdcId != null && i.FdcId != "") || i.CurationStatusId == (long)CurationStatusEnum.Curated)
                .Select(i => LineRelinkService.RetiredContextPrefix + i.Id.ToString());

        /// <summary>The wording every link proposal is keyed by (its current value), deleted proposals included; the other fields hold catalog values, never a line's wording.</summary>
        internal static IQueryable<string?> LinkWordingsOf(ApplicationDbContext db) =>
            db.FoodCatalogProposals.IgnoreQueryFilters().AsNoTracking().Where(p => p.Field == FoodCatalogReviewService.FdcLinkField).Select(p => p.CurrentValue);

        /// <summary>Every lane decision's subject, deleted ones included, with the link re-check's signals.</summary>
        internal static IQueryable<Decision> DecisionsOf(ApplicationDbContext db) =>
            db.LaneDecisions.IgnoreQueryFilters().AsNoTracking().Select(d => new Decision(d.Lane, d.Subject, d.Lane == LinkRecheckService.Lane ? d.SignalsJson : null));

        /// <summary>The names a purge gave foods, as its frozen readings record them.</summary>
        internal static IQueryable<FrozenName> FrozenNamesOf(ApplicationDbContext db) =>
            db.IngredientDietFreezes.AsNoTracking().Where(f => f.AsName != null).Select(f => new FrozenName(f.IngredientId, f.AsName));

        private static bool Numeric(string? value) =>
            value != null && (bool.TryParse(value.Trim(), out _) || decimal.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out _));
    }
}
