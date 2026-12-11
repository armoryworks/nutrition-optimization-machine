using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Recipe;
using Nom.Orch.UtilityInterfaces;

namespace Nom.Orch.Services.Support
{
    /// <summary>
    /// Builds a recipe's line rows from its source lines, for the import and for the rebuild alike,
    /// so a rule fix reaches both. Each line's amount is what NOM's own parser reads from the line's
    /// text (<see cref="IngredientLineParser"/>); the scraper's reading is used only when NOM's parser
    /// reads nothing. A can or jar of a food used drained counts cans or jars. A line with no amount
    /// gets the kind the deterministic pre-pass reads on its face (<see cref="RecipeLineClassifier"/>).
    /// The food is found in the import's order: the verified wording (when
    /// VerifiedWordings:ResolveOnImport is set), a live ingredient of that name, the one food a
    /// trusted alias gives the name to, the one curated food the wording names with a hyphen for a space
    /// or a space for a hyphen where those find none or an uncurated one, the food an applied link
    /// merged the retired ingredient of that name into, the curated food the first alternative of an "or"
    /// line names, and otherwise a new uncurated ingredient. A wording, an alias or an applied link never
    /// leads to a prepared food. A line that names no food, only an amount ("Grammi circa 100", "2 cups",
    /// "N. 6"), keeps the food the line is already on or a food under the line's own text, and otherwise is
    /// not built and is listed in <see cref="Dropped"/>: no food is ever created under an amount. A source
    /// entry with no letter and no digit once its entities and markup are read ("&amp;nbsp;", "&lt;br&gt;") is
    /// no line at all: it is never built and is listed in <see cref="Dropped"/> too. In an "or"
    /// line the amount is that of the alternative naming the food when that alternative states its own,
    /// while two bare numbers joined by "or" are a range; a clove counts garlic, never the spice.
    /// Given the method, a line with no amount that is the only line of its
    /// food takes the amount the method states next to the food's name, as the start-up repair does.
    /// Without <c>write</c> nothing is written and a food that would be created has no id.
    /// </summary>
    public sealed class RecipeLineBuilder
    {
        /// <summary>Raised whenever a rule this builder applies changes, so a rebuild can tell which recipes an older version built.</summary>
        public const string Version = "line-builder/17";

        /// <summary>Fallback unit for unparseable ingredient lines. Seeded "each"-style measurement.</summary>
        public const long DefaultMeasurementId = 1L;

        private readonly ApplicationDbContext _db;
        private readonly ILogger _logger;
        private readonly bool _resolveVerifiedWordings;
        private readonly Dictionary<string, long?> _measurements = new(StringComparer.Ordinal);
        private bool? _aliasesClassified;

        /// <summary>The source positions the last build left out, because their line names no food and no food is kept for it.</summary>
        public IReadOnlyList<int> Dropped { get; private set; } = Array.Empty<int>();

        public RecipeLineBuilder(ApplicationDbContext db, ILogger logger, bool resolveVerifiedWordings)
        {
            _db = db;
            _logger = logger;
            _resolveVerifiedWordings = resolveVerifiedWordings;
        }

        /// <summary>A link the import followed to find a line's food: undoing the link moves the line back.</summary>
        public sealed record FollowedLink(long ProposalId, long HolderId);

        /// <summary>One line as built: its place, text, food, amount and kind.</summary>
        public sealed class BuiltLine
        {
            public required int SortOrder { get; init; }
            public required string RawLine { get; init; }

            /// <summary>The name the food was looked up under.</summary>
            public required string Wording { get; init; }

            /// <summary>The food, or null for a food that would be created (only without write).</summary>
            public IngredientEntity? Food { get; set; }

            public FollowedLink? Link { get; set; }

            /// <summary>The verified wording the food was found by, in key form; a retract of that wording moves the line back.</summary>
            public string? ByWording { get; set; }

            public decimal Quantity { get; set; }
            public long MeasurementId { get; set; } = DefaultMeasurementId;
            public string? MeasurementName { get; set; }
            public string? LineKind { get; set; }

            /// <summary>Whether the amount came from the method rather than the line.</summary>
            public bool FilledFromMethod { get; set; }

            /// <summary>Whether this build created the food (only with write).</summary>
            public bool Created { get; init; }

            public string FoodName => Food?.Name ?? Wording;
        }

        /// <summary>
        /// Builds the lines in source order. <paramref name="choose"/> may put a line on another food
        /// than the one the import would find (the rebuild keeps a line's current food that way); it
        /// gets the line's index and the found food (null when none exists) and returns the food to
        /// use, or null to keep the found one. <paramref name="methodSteps"/> turns on the method fill.
        /// </summary>
        public async Task<List<BuiltLine>> BuildAsync(
            IReadOnlyList<ScraperIngredient> source, long? personId, bool write,
            IReadOnlyList<string>? methodSteps = null, Func<int, IngredientEntity?, IngredientEntity?>? choose = null)
        {
            var lines = new List<BuiltLine>(source.Count);
            var dropped = new List<int>();
            var created = new Dictionary<string, IngredientEntity?>(StringComparer.OrdinalIgnoreCase);
            var createdHere = new HashSet<IngredientEntity>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < source.Count; i++)
            {
                var ingredient = source[i];
                var rawLine = RecipeScrapingService.Clamp(ingredient.RawLine, 2047) ?? string.Empty;
                var name = RecipeScrapingService.Clamp(string.IsNullOrWhiteSpace(ingredient.Name) ? ingredient.RawLine : ingredient.Name, 2047) ?? string.Empty;
                if (Blank(rawLine) && Blank(name))
                {
                    _logger.LogInformation("Line builder: the source entry \"{Line}\" holds no text, so it is left out", rawLine);
                    dropped.Add(i);
                    continue;
                }
                var wording = IngredientNameNormalizer.Normalize(name);
                var namesNoFood = IngredientNameNormalizer.NamesOnlyAnAmount(name);
                if (namesNoFood && !IngredientNameNormalizer.NamesOnlyAnAmount(rawLine))
                {
                    wording = IngredientNameNormalizer.Normalize(rawLine);
                    namesNoFood = false;
                }
                if (namesNoFood)
                {
                    wording = OwnText(name);
                    if (IngredientNameNormalizer.NamesNoFood(wording)) wording = OwnText(rawLine);
                }

                var (found, link, byWording) = namesNoFood && IngredientNameNormalizer.NamesNoFood(wording) ? (null, null, null) : await FindAsync(wording);
                var chosen = choose?.Invoke(i, found);
                if (chosen != null)
                {
                    found = chosen;
                    link = null;
                    byWording = null;
                }

                if (found == null && namesNoFood)
                {
                    _logger.LogInformation("Line builder: the line \"{Line}\" names no food and no food is kept for it, so it is left out", rawLine);
                    dropped.Add(i);
                    continue;
                }
                if (found == null) found = await FirstAlternativeAsync(wording);
                if (found == null && !created.TryGetValue(wording, out found))
                {
                    found = write ? await CreateIngredientAsync(wording, personId) : null;
                    created[wording] = found;
                    if (found != null) createdHere.Add(found);
                }

                var line = new BuiltLine { SortOrder = i, RawLine = rawLine, Wording = wording, Food = found, Link = link, ByWording = byWording, Created = found != null && createdHere.Contains(found) };
                var amount = await AmountAsync(ingredient, PackageLineService.CountsDrained(line.FoodName, ingredient.RawLine));
                if (amount != null && AlternativeAmount(rawLine, line.FoodName) is { } own && await FindMeasurementIdAsync(own.MeasurementName) != null) amount = own;
                amount = IngredientLineParser.ForFood(ingredient.RawLine, amount, found?.GramsPerItem);
                if (amount != null)
                {
                    line.Quantity = amount.Quantity;
                    line.MeasurementName = SpiceCloves(amount.MeasurementName, line.FoodName);
                }
                lines.Add(line);
            }

            Dropped = dropped;
            if (methodSteps != null)
            {
                foreach (var line in lines.Where(l => l.MeasurementName == null))
                {
                    var others = lines.Where(other => !ReferenceEquals(other, line)).ToList();
                    if (others.Any(other => SameFood(other, line)) || RecipeLineClassifier.Classify(line.RawLine) != null) continue;
                    if (line.RawLine.Contains(FoldedLine.Separator, StringComparison.Ordinal)) continue;
                    if (!FoodNameMatcher.NamesFood(line.RawLine, line.FoodName)) continue;
                    var filled = await KnownMeasurementAsync(MethodAmountFinder.Find(line.RawLine, methodSteps, others.Select(o => o.RawLine), countedInPieces: line.Food?.GramsPerItem > 0), line.RawLine);
                    if (filled == null) continue;
                    line.Quantity = filled.Quantity;
                    line.MeasurementName = filled.MeasurementName;
                    line.FilledFromMethod = true;
                }
            }

            foreach (var line in lines)
            {
                if (line.MeasurementName == null)
                {
                    line.Quantity = 0m;
                    line.LineKind = RecipeLineClassifier.Classify(line.RawLine);
                    continue;
                }

                line.MeasurementId = await FindMeasurementIdAsync(line.MeasurementName) ?? DefaultMeasurementId;
            }

            return lines;
        }

        private static readonly System.Text.RegularExpressions.Regex Markup = new(
            @"<[^>]*>", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Whether a source entry holds no letter and no digit once its entities and markup are read ("&amp;nbsp;", "&lt;br /&gt;", "*").</summary>
        public static bool Blank(string? text) =>
            !System.Net.WebUtility.HtmlDecode(Markup.Replace(System.Net.WebUtility.HtmlDecode(text ?? string.Empty), " ")).Any(char.IsLetterOrDigit);

        private static bool SameFood(BuiltLine a, BuiltLine b) =>
            a.Food != null && b.Food != null ? a.Food.Id == b.Food.Id : string.Equals(a.FoodName, b.FoodName, StringComparison.OrdinalIgnoreCase);

        private static readonly System.Text.RegularExpressions.Regex Whitespace = new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static readonly System.Text.RegularExpressions.Regex Alternative = new(
            @"\s+or\s+", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex OpensWithAmount = new(
            @"^\s*(?:\d|[¼½¾⅓⅔⅛⅜⅝⅞])", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static readonly System.Text.RegularExpressions.Regex BareNumber = new(
            @"^\s*(?:about\s+|~\s*)?(?:\d+(?:[.,]\d+)?|\d+\s*/\s*\d+|\d+\s+\d+\s*/\s*\d+|[¼½¾⅓⅔⅛⅜⅝⅞]|\d+\s*[¼½¾⅓⅔⅛⅜⅝⅞]|a|an|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|hundred)\s*$",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// The text of a line as the name of the food it stands for, when normalizing leaves no food
        /// ("Grammi circa 100" normalizes to "circa 100"): lower case, single spaces, never a bare number.
        /// </summary>
        private static string OwnText(string text) => RecipeScrapingService.Clamp(Whitespace.Replace(text, " ").Trim().ToLowerInvariant(), 2047) ?? string.Empty;

        /// <summary>
        /// The amount of the one alternative of an "or" line that names the line's food, when that is
        /// not the first alternative and it states an amount of its own ("pinch stevia OR 2 tbsp maple
        /// syrup" on maple syrup is 2 tbsp, not a pinch); null when the line's own amount stands. Two bare
        /// numbers joined by "or" ("two or three nutmegs", "five or six quarts") are a range, never an
        /// alternative, so the line's own reading (the range's lower end) stands.
        /// </summary>
        private static ParsedQuantity? AlternativeAmount(string rawLine, string foodName)
        {
            var parts = Alternative.Split(rawLine);
            if (parts.Length < 2 || BareNumber.IsMatch(parts[0]) || FoodNameMatcher.NamesFood(parts[0], foodName)) return null;
            var naming = parts.Skip(1).Where(p => FoodNameMatcher.NamesFood(p, foodName)).ToList();
            return naming.Count == 1 ? IngredientLineParser.Normalize(null, null, naming[0], false) : null;
        }

        /// <summary>A clove counts garlic or shallot; on the spice cloves ("a couple of cloves") the cloves are the food, counted in pieces.</summary>
        private static string SpiceCloves(string measurementName, string foodName) =>
            measurementName == "Clove" && foodName.Contains("clove", StringComparison.OrdinalIgnoreCase)
                && !foodName.Contains("garlic", StringComparison.OrdinalIgnoreCase) && !foodName.Contains("shallot", StringComparison.OrdinalIgnoreCase)
                ? IngredientLineParser.Piece
                : measurementName;

        /// <summary>
        /// The amount of one line: what NOM's parser reads from its text, else the scraper's own
        /// reading, either only when its measurement has a row. A line stored without an amount is
        /// never counted in the fallback unit, where "2 packages yeast" would read as 2 grams.
        /// </summary>
        private async Task<ParsedQuantity?> AmountAsync(ScraperIngredient ingredient, bool drained)
        {
            var own = IngredientLineParser.Normalize(null, null, ingredient.RawLine, drained);
            if (own != null && await FindMeasurementIdAsync(own.MeasurementName) != null) return own;
            var scraped = ingredient.Quantity is > 0 ? IngredientLineParser.Normalize(ingredient.Quantity, ingredient.Unit, ingredient.RawLine, drained) : null;
            return await KnownMeasurementAsync(scraped ?? own, ingredient.RawLine);
        }

        private async Task<ParsedQuantity?> KnownMeasurementAsync(ParsedQuantity? parsed, string? rawLine)
        {
            if (parsed == null || await FindMeasurementIdAsync(parsed.MeasurementName) != null) return parsed;
            _logger.LogWarning("Line builder: measurement {Measurement} has no row, so the line \"{Line}\" is stored without an amount", parsed.MeasurementName, rawLine);
            return null;
        }

        private async Task<long?> FindMeasurementIdAsync(string unit)
        {
            var lowered = unit.Trim().ToLowerInvariant();
            if (_measurements.TryGetValue(lowered, out var known)) return known;
            var trimmedSingular = lowered.TrimEnd('s');
            var measurement = await _db.Measurements
                .FirstOrDefaultAsync(m =>
                    m.Name.ToLower() == lowered ||
                    m.Name.ToLower() == trimmedSingular ||
                    m.Symbol.ToLower() == lowered);
            return _measurements[lowered] = measurement?.Id;
        }

        private async Task<(IngredientEntity? Food, FollowedLink? Link, string? ByWording)> FindAsync(string wording)
        {
            var lowered = wording.ToLowerInvariant();
            if (await FindByVerifiedWordingAsync(lowered) is { } judged) return (judged, null, lowered);
            var found = await FindByNameAsync(lowered) ?? await FindByTrustedAliasAsync(lowered);
            if (found?.CurationStatusId != (long)CurationStatusEnum.Curated) found = await FindCuratedSpellingAsync(lowered) ?? found;
            if (found != null) return (found, null, null);
            if (await FindByAppliedLinkAsync(lowered) is { } linked) return (linked.Item1, linked.Item2, null);
            return (null, null, null);
        }

        /// <summary>
        /// The food the import finds for a wording with the verified wording table left out: a live
        /// ingredient of that name, the one food a trusted alias gives it to, or the food an applied
        /// link merged the retired ingredient of that name into; otherwise a new uncurated ingredient
        /// of that name (Created). A wording retract puts a line that landed through the wording there.
        /// </summary>
        public async Task<(IngredientEntity Food, FollowedLink? Link, bool Created)> FoodWithoutWordingAsync(string wording, long? personId)
        {
            if (await FindWithoutWordingAsync(wording) is { } found) return (found.Food, found.Link, false);
            return (await CreateIngredientAsync(wording, personId), null, true);
        }

        /// <summary>
        /// The food <see cref="FoodWithoutWordingAsync"/> finds without creating one, or null when it
        /// would create one.
        /// </summary>
        public async Task<(IngredientEntity Food, FollowedLink? Link)?> FindWithoutWordingAsync(string wording)
        {
            var lowered = wording.ToLowerInvariant();
            var found = await FindByNameAsync(lowered) ?? await FindByTrustedAliasAsync(lowered);
            if (found?.CurationStatusId != (long)CurationStatusEnum.Curated) found = await FindCuratedSpellingAsync(lowered) ?? found;
            if (found != null) return (found, null);
            if (await FindByAppliedLinkAsync(lowered) is { } linked) return linked;
            return null;
        }

        /// <summary>
        /// The live food an applied link merged the retired ingredient of this name into, while that
        /// link's journal can still take it back. A lane-applied link leaves only an untrusted alias,
        /// so without this every harvest would free the name and create the wording again.
        /// </summary>
        private async Task<(IngredientEntity, FollowedLink)?> FindByAppliedLinkAsync(string lowered)
        {
            var holders = await _db.Ingredients.IgnoreQueryFilters()
                .Where(i => i.IsDeleted && i.Name.ToLower() == lowered)
                .OrderByDescending(i => i.Id)
                .Select(i => i.Id)
                .ToListAsync();
            foreach (var holderId in holders)
            {
                var links = await _db.FoodCatalogProposals
                    .Where(p => p.IngredientId == holderId && p.Field == FoodCatalogReviewService.FdcLinkField && p.Status == Nom.Data.Curation.FoodProposalStatus.Applied)
                    .OrderByDescending(p => p.Id)
                    .Select(p => p.Id)
                    .ToListAsync();
                foreach (var proposalId in links)
                {
                    var header = (await _db.AuditLogEntries
                            .Where(a => a.EntityType == LinkApplyJournal.EntityType && a.ChangeType == LinkApplyJournal.ChangeType
                                && a.EntityId == proposalId && a.PropertyName == LinkApplyJournal.Header)
                            .OrderByDescending(a => a.Id)
                            .Select(a => a.OldValue)
                            .ToListAsync())
                        .Select(LinkApplyJournal.Read<LinkApplyJournal.HeaderValue>)
                        .FirstOrDefault();
                    if (header is not { Merged: true } || header.Food != holderId) continue;
                    var target = await _db.Ingredients.Where(Nom.Data.Nutrition.PreparedFoods.NotPrepared).FirstOrDefaultAsync(i => i.Id == header.Target && !i.IsDeleted);
                    if (target != null) return (target, new FollowedLink(proposalId, holderId));
                }
            }
            return null;
        }

        /// <summary>
        /// The food a reviewed verdict gives this wording to, while that food is live and curated.
        /// A wording judged to name no food, or no single food, falls through.
        /// </summary>
        private async Task<IngredientEntity?> FindByVerifiedWordingAsync(string lowered)
        {
            if (!_resolveVerifiedWordings) return null;
            var targetId = await _db.IngredientWordings
                .Where(w => w.Wording == lowered && w.Verdict == IngredientWordingVerdict.Food)
                .Select(w => w.IngredientId)
                .FirstOrDefaultAsync();
            return targetId == null
                ? null
                : await _db.Ingredients.Where(Nom.Data.Nutrition.PreparedFoods.NotPrepared)
                    .FirstOrDefaultAsync(i => i.Id == targetId && !i.IsDeleted && i.CurationStatusId == (long)CurationStatusEnum.Curated);
        }

        /// <summary>
        /// The one live curated food, never a prepared one, whose name is this wording with a hyphen for a
        /// space or a space for a hyphen ("sun dried tomatoes" is Sun-Dried Tomatoes), or with a hyphen inside a
        /// word joined up or put in ("semisweet chocolate chips" is Semi-Sweet Chocolate Chips); two words a
        /// space parts are never joined. Null when none or more than one is.
        /// </summary>
        private async Task<IngredientEntity?> FindCuratedSpellingAsync(string lowered)
        {
            var keys = new[] { Spelling(lowered), Joined(lowered) }.Where(k => k.Length >= 2).Distinct().ToList();
            if (keys.Count == 0) return null;
            var candidates = await _db.Ingredients.Where(Nom.Data.Nutrition.PreparedFoods.NotPrepared)
                .Where(i => !i.IsDeleted && i.CurationStatusId == (long)CurationStatusEnum.Curated)
                .Where(i => keys.Contains(i.Name.ToLower().Replace("-", " ")) || keys.Contains(i.Name.ToLower().Replace("-", " ").Replace("  ", " "))
                    || keys.Contains(i.Name.ToLower().Replace("-", "")))
                .OrderBy(i => i.Id)
                .Take(3)
                .ToListAsync();
            var spelt = candidates.Where(i => keys.Contains(Spelling(i.Name.ToLowerInvariant())) || keys.Contains(Joined(i.Name.ToLowerInvariant()))).ToList();
            return spelt.Count == 1 ? spelt[0] : null;
        }

        private static string Spelling(string name) => Whitespace.Replace(name.Replace('-', ' '), " ").Trim();

        private static string Joined(string name) => Whitespace.Replace(name.Replace("-", string.Empty), " ").Trim();

        /// <summary>
        /// For an "or" line that no food is found for, the live curated food its first alternative names,
        /// found as any wording is; null when there is none, so the line keeps its own wording. When the last
        /// alternative has words after its first and the first alternative is not closed off (by a comma, or by
        /// an amount opening the next one), the alternatives share those words, so the first is read with them:
        /// "lemon or lime juice" is lemon juice, never the fruit Lemon, and "chicken or vegetable broth" is
        /// chicken broth, never Chicken; "lemon or lime" is Lemon, and "1 teaspn. ground coriander, or ¼ level
        /// teaspn. ground anise seed" is ground coriander. A first alternative of more than one word that names no
        /// curated food with the shared words is read alone ("semisweet chocolate chips or chopped nuts" is
        /// semisweet chocolate chips), while one word alone never is ("lemon or lime juice" is never Lemon).
        /// </summary>
        private async Task<IngredientEntity?> FirstAlternativeAsync(string wording)
        {
            var parts = Alternative.Split(wording);
            if (parts.Length < 2) return null;
            var first = IngredientNameNormalizer.Normalize(parts[0]).ToLowerInvariant();
            if (first.Length < 2 || BareNumber.IsMatch(first)) return null;
            var closed = parts[0].TrimEnd().EndsWith(',') || OpensWithAmount.IsMatch(parts[1]);
            var shared = Whitespace.Split(IngredientNameNormalizer.Normalize(parts[^1]).ToLowerInvariant().Trim()).Skip(1).ToList();
            var alone = first;
            if (!closed && shared.Count > 0) first = $"{first} {string.Join(' ', shared)}";
            var found = await CuratedAlternativeAsync(first);
            if (found == null && first != alone && Whitespace.Split(alone.Trim()).Length > 1) found = await CuratedAlternativeAsync(alone);
            return found;
        }

        private async Task<IngredientEntity?> CuratedAlternativeAsync(string wording)
        {
            var found = await FindByNameAsync(wording) ?? await FindByTrustedAliasAsync(wording);
            if (found?.CurationStatusId != (long)CurationStatusEnum.Curated) found = await FindCuratedSpellingAsync(wording);
            return found is { CurationStatusId: (long)CurationStatusEnum.Curated } && !Nom.Data.Nutrition.PreparedFoods.IsPrepared(found) ? found : null;
        }

        /// <summary>The live ingredient of this name; a curated one before an uncurated one, then the oldest.</summary>
        private Task<IngredientEntity?> FindByNameAsync(string lowered) =>
            _db.Ingredients
                .Where(i => i.Name.ToLower() == lowered && !i.IsDeleted)
                .OrderByDescending(i => i.CurationStatusId == (long)CurationStatusEnum.Curated)
                .ThenBy(i => i.Id)
                .FirstOrDefaultAsync();

        /// <summary>
        /// The live food that a deterministic rule or a person gave this wording to (see
        /// <see cref="IngredientAliasTrust"/>). An alias from a model pick is not followed, and
        /// neither is a wording that two foods both claim. An alias of unknown origin is followed
        /// only until the alias classification has been applied on this database (its journal
        /// holds an entry), as imports did before; so an import that runs between the deploy and
        /// the classification lands where it always did instead of creating a row the
        /// classification cannot take back.
        /// </summary>
        private async Task<IngredientEntity?> FindByTrustedAliasAsync(string lowered)
        {
            var live = _db.IngredientAliases.Where(a => a.AliasName.ToLower() == lowered && !a.IsDeleted && !a.Ingredient.IsDeleted);
            var owners = await live
                .Where(IngredientAliasTrust.IsTrustedAlias)
                .Select(a => a.IngredientId)
                .Distinct()
                .Take(2)
                .ToListAsync();
            _aliasesClassified ??= await _db.AuditLogEntries.AnyAsync(e =>
                e.EntityType == IngredientLinkService.AliasEntityType && e.ChangeType == IngredientLinkService.AliasTrustChangeType);
            if (_aliasesClassified == false)
            {
                owners = owners
                    .Concat(await live.Where(a => a.SourceContext == null).Select(a => a.IngredientId).Distinct().Take(2).ToListAsync())
                    .Distinct()
                    .ToList();
            }
            if (owners.Count != 1) return null;

            var ownerId = owners[0];
            return await _db.Ingredients.Where(Nom.Data.Nutrition.PreparedFoods.NotPrepared).FirstOrDefaultAsync(i => i.Id == ownerId && !i.IsDeleted);
        }

        private async Task<IngredientEntity> CreateIngredientAsync(string name, long? personId)
        {
            await FreeNameAsync(name, personId);

            var ingredient = new IngredientEntity
            {
                Name = name,
                CurationStatusId = (long)CurationStatusEnum.NonCurated,
                CreatedDate = DateTime.UtcNow,
                CreatedByPersonId = personId,
            };
            _db.Ingredients.Add(ingredient);
            await _db.SaveChangesAsync();
            return ingredient;
        }

        /// <summary>
        /// A soft-deleted row still occupies its name in the unique index, so a retired ingredient
        /// that holds the name is renamed out of the way, and the rename journaled, before a new
        /// row takes it.
        /// </summary>
        private async Task FreeNameAsync(string name, long? personId)
        {
            var holders = await _db.Ingredients
                .IgnoreQueryFilters()
                .Where(i => i.IsDeleted && i.Name == name)
                .ToListAsync();
            if (holders.Count == 0) return;

            foreach (var holder in holders)
            {
                var freed = $"{holder.Name} (deleted #{holder.Id})";
                if (freed.Length > 2000) freed = freed[..2000];
                _db.AuditLogEntries.Add(new AuditLogEntryEntity
                {
                    EntityType = RecipeScrapingService.NameFreedEntityType,
                    EntityId = holder.Id,
                    ChangeType = RecipeScrapingService.NameFreedChangeType,
                    PropertyName = nameof(IngredientEntity.Name),
                    OldValue = holder.Name,
                    NewValue = freed,
                    Timestamp = DateTime.UtcNow,
                    ChangedByPersonId = personId ?? SystemConstants.SystemPersonId,
                });
                holder.Name = freed;
            }

            await _db.SaveChangesAsync();
        }
    }
}
