using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nom.Data;
using Nom.Data.Audit;
using Nom.Data.Recipe;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Recipe;
using Nom.Orch.Services.Support;
using Nom.Orch.Settings;
using Nom.Orch.UtilityInterfaces;

namespace Nom.Orch.Services
{
    /// <summary>
    /// The source rights engine (see <see cref="ISourceRightsService"/>). The class and the AI flag are
    /// pure functions of the stored report (<see cref="SourceRightsRule"/>); the source's recipes carry
    /// them as stamps (<see cref="RecipeEntity.SourceRights"/>, <see cref="RecipeEntity.SourceAiReserved"/>)
    /// that follow the source mechanically. A facts-only recipe whose shown method is not the clean-room
    /// lane's has its prose withheld (journaled <see cref="FactsOnlyWithholdChangeType"/>), so readers get
    /// facts and the link, and the rewrite lane takes it up; the withhold ends by itself when the source becomes
    /// clear (a licence or a recorded permission), and stands while it is forbidden or needs permission. Each
    /// withhold of a source's recipes is also one source journal entry (<see cref="SourceJournal.FactsOnlyProseField"/>)
    /// whose undo takes back the facts-only class with the withhold (<see cref="UndoFactsOnlyAsync"/>).
    /// </summary>
    public class SourceRightsService : ISourceRightsService
    {
        public const string FactsOnlyWithholdChangeType = "ProseWithholdFactsOnly";
        public const string FactsOnlyReleaseChangeType = "ProseWithholdFactsOnlyEnd";
        public const string TitleChangeType = "RecipeTitleRule";
        public const string TitleUndoChangeType = "RecipeTitleRuleUndo";
        public const string CreditChangeType = "RecipeSourceCredit";
        public const string CreditUndoChangeType = "RecipeSourceCreditUndo";
        public const string RetentionChangeType = "RecipeProseRetention";
        public const string RetentionUndoChangeType = "RecipeProseRetentionUndo";
        public const string RetentionPurgeChangeType = "RecipeProseRetentionPurge";
        public const string DocumentsProperty = "SourceDocuments";
        public const string TitlesStep = "titles";
        public const string CreditsStep = "credits";
        public const string RetentionStep = "retention";
        public const string PurgeStep = "retention-purge";
        public const string FactsOnlyStep = "facts-only";
        public const string Recorded = "recorded";
        public const string Approved = "approved";
        public const string Reserved = "reserved";

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        private readonly ApplicationDbContext _db;
        private readonly SourceRightsSettings _settings;
        private readonly ILogger<SourceRightsService> _logger;

        public SourceRightsService(ApplicationDbContext db, IOptions<SourceRightsSettings> settings, ILogger<SourceRightsService> logger)
        {
            _db = db;
            _settings = settings.Value;
            _logger = logger;
        }

        internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

        /// <summary>The class the source's recipes take: its derived class, lifted to clear by a recorded permission.</summary>
        public static string? EffectiveClass(ScrapingSourceEntity source) =>
            SourceRightsRule.Effective(source.RightsClass, source.PermissionRecordedAtUtc != null);

        /// <summary>
        /// Whether the source may be fetched (harvest, URL import, discovery seed, staged import): an approved
        /// web source that is clear, holds a recorded permission, or is facts-only with facts-only use approved.
        /// Forbidden, permission-needed and unclassed sources are never fetched.
        /// </summary>
        public static bool MayFetch(ScrapingSourceEntity source) =>
            source.Status == ScrapingSourceStatusEnum.Approved && source.Kind == ScrapingSourceEntity.WebKind
            && (EffectiveClass(source) == SourceRightsRule.Clear
                || (source.RightsClass == SourceRightsRule.FactsOnly && source.FactsOnlyApprovedAt != null));

        /// <summary>
        /// Whether an admin may start a terms-only check of the source: it is barred (forbidden or permission-needed, so no
        /// automatic check fetches it) or has no class yet (its first check is terms-only in any case).
        /// </summary>
        public static bool TermsCheckAllowed(ScrapingSourceEntity source) =>
            source.RightsRecordId == null && (RecheckBarred(source) || source.RightsClass == null);

        /// <summary>
        /// Whether the source's class was recorded by hand and bars it (forbidden or permission-needed, no written permission): no
        /// check, harvest, import or discovery fetches it, with the rights gate on or off.
        /// </summary>
        public static bool HeldByHand(ScrapingSourceEntity source) =>
            source.RightsRecordId != null && RecheckBarred(source);

        /// <summary>Why a source may not be fetched, or null when it may.</summary>
        public static string? FetchRefusal(ScrapingSourceEntity source)
        {
            if (MayFetch(source)) return null;
            return source.RightsClass switch
            {
                null => $"{source.Domain} has no rights class yet (its source check has not been read); nothing is fetched from it until it has one.",
                SourceRightsRule.FactsOnly => $"{source.Domain} is facts-only and no admin has approved facts-only use of it.",
                _ => $"{source.Domain} is {source.RightsClass}{(source.RightsRecordId != null ? " (recorded by hand)" : string.Empty)}: \"{source.RightsQuote}\" ({source.RightsQuoteUrl}); nothing is fetched from it without a recorded written permission.",
            };
        }

        /// <summary>
        /// Whether no automatic check may fetch the source: its effective class is forbidden or permission-needed, so the
        /// weekly re-check skips it. An admin may start a terms-only check of it by hand. Sources of the other classes keep
        /// the weekly re-check.
        /// </summary>
        public static bool RecheckBarred(ScrapingSourceEntity source) =>
            EffectiveClass(source) is SourceRightsRule.Forbidden or SourceRightsRule.PermissionNeeded;

        /// <summary>Why the weekly re-check skips the source, or null when it does not.</summary>
        public static string? RecheckSkip(ScrapingSourceEntity source) =>
            source.Kind == ScrapingSourceEntity.WebKind && RecheckBarred(source)
                ? source.RightsRecordId != null
                    ? $"The weekly re-check skips {source.Domain}: it is {EffectiveClass(source)} by a class recorded by hand, so no check of any kind fetches it. Undo the record's journal entry to have it checked again."
                    : $"The weekly re-check skips {source.Domain}: it is {EffectiveClass(source)}, so no automatic check fetches it. An admin may start a terms-only check (robots.txt, the homepage and the terms pages, no recipe page)."
                : null;

        /// <summary>Whether a recipe's shown method is the clean-room lane's own (a live rewrite stands) and its prose is shown.</summary>
        public static bool OwnMethod(RecipeEntity recipe) =>
            recipe.ProseLaneVersion != null && recipe.ProseAttempts == 0 && !recipe.ProseWithheld && !recipe.ContainsSourceProse;

        public async Task<SourceRightsRunModel> DeriveAsync(bool apply, long? sourceId = null, bool staleOnly = false, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var run = new SourceRightsRunModel { Applied = apply, RuleVersion = SourceRightsRule.Version, Stamp = now };
            var sources = await _db.ScrapingSources
                .Where(s => s.Kind == ScrapingSourceEntity.WebKind && (sourceId == null || s.Id == sourceId))
                .OrderBy(s => s.Domain)
                .ToListAsync(cancellationToken);
            foreach (var source in sources)
            {
                var check = await ReportCheckAsync(source, cancellationToken);
                if (check == null) continue;
                if (staleOnly && source.RightsRuleVersion == SourceRightsRule.Version && source.RightsCheckId == check.Id) continue;
                run.Sources++;
                var report = Read<ScraperSourceCheckReport>(check.ReportJson);
                var verdict = await VerdictAsync(_db, source, report, check.Id, cancellationToken);
                var change = Describe(source, verdict, check.Id);
                if (change.NewClass == SourceRightsRule.FactsOnly && SourceRightsRule.Effective(change.NewClass, source.PermissionRecordedAtUtc != null) == SourceRightsRule.FactsOnly)
                {
                    var prose = (await ProseFiguresAsync(_db, new[] { source }, cancellationToken))[source.Id];
                    change.TermsOnly = SourceRightsRule.IsTermsOnly(report);
                    change.WouldWithhold = prose.WouldWithhold;
                    change.WouldWithholdApproved = prose.WouldWithholdApproved;
                }

                if (!verdict.Conclusive) run.Inconclusive++;
                if (change.Changed) run.Changed++;
                if (apply)
                {
                    ApplyVerdict(_db, source, verdict, check.Id, now, SystemConstants.SystemPersonId);
                    await _db.SaveChangesAsync(cancellationToken);
                    var sync = await SyncRecipesAsync(_db, source, now, SystemConstants.SystemPersonId, cancellationToken);
                    change.RecipesRestamped = sync.Restamped;
                    change.RecipesWithheld = sync.Withheld;
                    change.RecipesReleased = sync.Released;
                }

                run.Results.Add(change);
            }

            if (apply && run.Changed > 0)
                _logger.LogInformation("Source rights ({Version}): {Changed} of {Sources} sources changed class or AI flag", SourceRightsRule.Version, run.Changed, run.Sources);
            return run;
        }

        private async Task<SourceCheckEntity?> ReportCheckAsync(ScrapingSourceEntity source, CancellationToken cancellationToken)
        {
            if (source.LastCheckId is { } last && await _db.SourceChecks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == last && c.ReportJson != null, cancellationToken) is { } check)
                return check;
            return await _db.SourceChecks.AsNoTracking()
                .Where(c => c.ScrapingSourceId == source.Id && c.ReportJson != null)
                .OrderByDescending(c => c.StartedUtc).ThenByDescending(c => c.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        private static SourceRightsChangeModel Describe(ScrapingSourceEntity source, SourceRightsVerdict verdict, long checkId)
        {
            var newClass = verdict.Conclusive && source.RightsRecordId == null ? verdict.Class : source.RightsClass;
            return new SourceRightsChangeModel
            {
                SourceId = source.Id,
                Domain = source.Domain,
                CheckId = checkId,
                OldClass = source.RightsClass,
                NewClass = newClass,
                OldAiReserved = source.AiReserved,
                NewAiReserved = AiReservedAfter(source, verdict),
                Reason = verdict.Reason,
                Quote = verdict.Quote,
                QuoteUrl = verdict.QuoteUrl,
                AiQuote = verdict.AiQuote,
                AiQuoteUrl = verdict.AiQuoteUrl,
                Conclusive = verdict.Conclusive,
                Changed = newClass != source.RightsClass || AiReservedAfter(source, verdict) != source.AiReserved,
            };
        }

        private sealed record RightsFacts(string? Quote, string? Url, long? CheckId, string? RuleVersion,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? RecordId = null,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Refusal = null,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? RefusalUrl = null,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? RefusalCheckId = null,
            [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTime? RefusalAt = null);

        private sealed record AiFacts(string? Quote, string? Url);

        private sealed record PermissionFacts(string? GrantedBy, DateTime? GrantedOn, string? Text, long? RecordedBy, DateTime? RecordedAt);

        internal static string RightsValue(ScrapingSourceEntity source) =>
            SourceJournal.Value(source.RightsClass ?? SourceJournal.None,
                JsonSerializer.Serialize(new RightsFacts(Clip(source.RightsQuote, 1200), Clip(source.RightsQuoteUrl, 600), source.RightsCheckId, source.RightsRuleVersion, source.RightsRecordId,
                    Clip(source.RightsRefusal, 600), Clip(source.RightsRefusalUrl, 600), source.RightsRefusalCheckId, source.RightsRefusalAtUtc), JsonOptions));

        internal static string AiValue(ScrapingSourceEntity source) =>
            SourceJournal.Value(source.AiReserved ? Reserved : SourceJournal.None,
                JsonSerializer.Serialize(new AiFacts(Clip(source.AiReservedQuote, 1200), Clip(source.AiReservedQuoteUrl, 600)), JsonOptions));

        internal static string PermissionValue(ScrapingSourceEntity source) =>
            SourceJournal.Value(source.PermissionRecordedAtUtc != null ? Recorded : SourceJournal.None,
                JsonSerializer.Serialize(new PermissionFacts(source.PermissionGrantedBy, source.PermissionGrantedOn, source.PermissionText, source.PermissionRecordedByPersonId, source.PermissionRecordedAtUtc), JsonOptions));

        internal static string FactsOnlyValue(ScrapingSourceEntity source) =>
            SourceJournal.Value(source.FactsOnlyApprovedAt != null ? Approved : SourceJournal.None,
                source.FactsOnlyApprovedAt == null ? null : string.Create(CultureInfo.InvariantCulture, $"{source.FactsOnlyApprovedAt:O} by {source.FactsOnlyApprovedByPersonId}"));

        /// <summary>The state of one rights field of the source as the journal writes it.</summary>
        internal static string CurrentState(ScrapingSourceEntity source, string field) => field switch
        {
            SourceJournal.RightsField => SourceJournal.State(RightsValue(source)),
            SourceJournal.AiReservedField => SourceJournal.State(AiValue(source)),
            SourceJournal.PermissionField => SourceJournal.State(PermissionValue(source)),
            SourceJournal.FactsOnlyField => SourceJournal.State(FactsOnlyValue(source)),
            SourceJournal.FactsOnlyProseField => ProseState(source),
            _ => SourceJournal.None,
        };

        /// <summary>The state of the source's facts-only withhold as the journal writes it: withheld while its effective class is facts-only.</summary>
        internal static string ProseState(ScrapingSourceEntity source) =>
            EffectiveClass(source) == SourceRightsRule.FactsOnly ? SourceJournal.Withheld : SourceJournal.Shown;

        /// <summary>
        /// Sets one rights field of the source back to a journal value (an undo): the class with its
        /// quote, the AI flag with its quote, the permission's facts, or the facts-only approval. The class
        /// keeps the check and rule it was last derived from, so the source lane's re-derive of stale
        /// sources does not take the undone class back from the same report; the next new check derives
        /// it again. A source set back to no class keeps no derived time (staging checkpoint 6, R21: a withdrawn
        /// record left one on the unclassed source). Returns false when the value does not hold the old facts whole.
        /// </summary>
        internal static bool Restore(ScrapingSourceEntity source, string field, string? value, DateTime now, long personId)
        {
            var state = SourceJournal.State(value);
            var detail = SourceJournal.Detail(value);
            switch (field)
            {
                case SourceJournal.RightsField:
                    {
                        var facts = Read<RightsFacts>(detail);
                        if (facts == null) return false;
                        source.RightsClass = state == SourceJournal.None ? null : state;
                        source.RightsQuote = facts.Quote;
                        source.RightsQuoteUrl = facts.Url;
                        source.RightsRecordId = facts.RecordId;
                        source.RightsDerivedAtUtc = source.RightsClass == null ? null : now;
                        source.RightsRefusal = facts.Refusal;
                        source.RightsRefusalUrl = facts.RefusalUrl;
                        source.RightsRefusalCheckId = facts.RefusalCheckId;
                        source.RightsRefusalAtUtc = facts.RefusalAt;
                        return true;
                    }

                case SourceJournal.AiReservedField:
                    {
                        var facts = Read<AiFacts>(detail);
                        if (facts == null) return false;
                        source.AiReserved = state == Reserved;
                        source.AiReservedQuote = facts.Quote;
                        source.AiReservedQuoteUrl = facts.Url;
                        return true;
                    }

                case SourceJournal.PermissionField:
                    {
                        var facts = Read<PermissionFacts>(detail);
                        if (facts == null) return false;
                        source.PermissionGrantedBy = facts.GrantedBy;
                        source.PermissionGrantedOn = facts.GrantedOn;
                        source.PermissionText = facts.Text;
                        source.PermissionRecordedByPersonId = facts.RecordedBy;
                        source.PermissionRecordedAtUtc = state == Recorded ? facts.RecordedAt ?? now : null;
                        return true;
                    }

                case SourceJournal.FactsOnlyField:
                    source.FactsOnlyApprovedAt = state == Approved ? now : null;
                    source.FactsOnlyApprovedByPersonId = state == Approved ? personId : null;
                    return true;
            }

            return false;
        }

        /// <summary>The journal value of one rights field of the source now.</summary>
        internal static string ValueOf(ScrapingSourceEntity source, string field) => field switch
        {
            SourceJournal.RightsField => RightsValue(source),
            SourceJournal.AiReservedField => AiValue(source),
            SourceJournal.PermissionField => PermissionValue(source),
            _ => FactsOnlyValue(source),
        };

        public static bool IsRightsField(string field) =>
            field is SourceJournal.RightsField or SourceJournal.AiReservedField or SourceJournal.PermissionField or SourceJournal.FactsOnlyField;

        /// <summary>
        /// The AI flag a verdict leaves on the source: a conclusive verdict sets it; an inconclusive one (a check that
        /// did not finish, or a report under another rule version) or one from a terms-only check (which reads no recipe
        /// page) can only raise it, never clear it, because a reservation it did not reach is not a reservation it found absent.
        /// </summary>
        public static bool AiReservedAfter(ScrapingSourceEntity source, SourceRightsVerdict verdict) =>
            verdict.Conclusive && !verdict.TermsOnly ? verdict.AiReserved : source.AiReserved || verdict.AiReserved;

        /// <summary>
        /// Stores a verdict on the source and journals what changed (<see cref="SourceJournal.RightsField"/>,
        /// <see cref="SourceJournal.AiReservedField"/>). An inconclusive verdict keeps the stored class and
        /// can only raise the AI flag (<see cref="AiReservedAfter"/>); a class recorded by hand is never changed by a verdict.
        /// A refusal the check met (<see cref="SourceRightsVerdict.Refusal"/>) is recorded beside the class, whether the class stands,
        /// was recorded by hand or rests on the refusal itself; a later check that met none, and so read the site, clears it.
        /// Returns whether the class or the flag changed.
        /// </summary>
        public static bool ApplyVerdict(ApplicationDbContext db, ScrapingSourceEntity source, SourceRightsVerdict verdict, long checkId, DateTime now, long by)
        {
            var oldRights = RightsValue(source);
            var oldAi = AiValue(source);
            var byHand = source.RightsRecordId != null;
            var classChanged = verdict.Conclusive && !byHand && verdict.Class != source.RightsClass;
            var refusalChanged = false;
            if (verdict.Refusal != null && (verdict.Refusal != source.RightsRefusal || verdict.RefusalUrl != source.RightsRefusalUrl))
            {
                source.RightsRefusal = Clip(verdict.Refusal, 2047);
                source.RightsRefusalUrl = Clip(verdict.RefusalUrl, 2047);
                source.RightsRefusalCheckId = checkId;
                source.RightsRefusalAtUtc = now;
                refusalChanged = true;
            }
            else if (verdict.Refusal == null && !verdict.Refused && verdict.Conclusive && source.RightsRefusal != null)
            {
                source.RightsRefusal = null;
                source.RightsRefusalUrl = null;
                source.RightsRefusalCheckId = null;
                source.RightsRefusalAtUtc = null;
                refusalChanged = true;
            }

            var aiReserved = AiReservedAfter(source, verdict);
            var aiChanged = aiReserved != source.AiReserved;
            if (verdict.Conclusive && !byHand)
            {
                source.RightsClass = verdict.Class;
                source.RightsQuote = Clip(verdict.Quote, 2047);
                source.RightsQuoteUrl = Clip(verdict.QuoteUrl, 2047);
                source.RightsCheckId = checkId;
                source.RightsRuleVersion = SourceRightsRule.Version;
                source.RightsDerivedAtUtc = now;
            }

            if ((verdict.Conclusive || verdict.AiReserved) && !(aiReserved && !verdict.AiReserved))
            {
                source.AiReserved = aiReserved;
                source.AiReservedQuote = Clip(verdict.AiQuote, 2047);
                source.AiReservedQuoteUrl = Clip(verdict.AiQuoteUrl, 2047);
            }

            if (classChanged || refusalChanged)
                db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Rights, SourceJournal.RightsField, oldRights, RightsValue(source), now, by));
            if (aiChanged)
                db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Rights, SourceJournal.AiReservedField, oldAi, AiValue(source), now, by));
            return classChanged || aiChanged;
        }

        /// <summary>
        /// The verdict a check's report gives the source, read as the lane and the re-derive read it: against its held class and quote, the
        /// report of its last full check when this one is terms-only, and, when the check met a refusal and the source has no class, the
        /// verdict of its last earlier check that the site's own words decided (<see cref="EarlierWordsVerdictAsync"/>).
        /// </summary>
        public static async Task<SourceRightsVerdict> VerdictAsync(ApplicationDbContext db, ScrapingSourceEntity source, ScraperSourceCheckReport? report, long checkId, CancellationToken cancellationToken = default)
        {
            var lastFull = SourceRightsRule.IsTermsOnly(report) ? await LastFullReportAsync(db, source.Id, cancellationToken) : null;
            var earlier = source.RightsClass == null && SourceRightsRule.Derive(report).Refused ? await EarlierWordsVerdictAsync(db, source.Id, checkId, cancellationToken) : null;
            return SourceRightsRule.Derive(report, source.RightsClass, source.RightsQuoteUrl, lastFull, earlier);
        }

        /// <summary>
        /// The verdict of the source's latest check before <paramref name="checkId"/> whose report the site's own words decided (a conclusive
        /// verdict that no refusal decided), or null: what a refusal on a later check of an unclassed source never changes.
        /// </summary>
        public static async Task<SourceRightsVerdict?> EarlierWordsVerdictAsync(ApplicationDbContext db, long sourceId, long checkId, CancellationToken cancellationToken = default)
        {
            var ids = await db.SourceChecks.AsNoTracking()
                .Where(c => c.ScrapingSourceId == sourceId && c.Id != checkId && c.ReportJson != null)
                .OrderByDescending(c => c.StartedUtc).ThenByDescending(c => c.Id)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);
            foreach (var id in ids)
            {
                var json = await db.SourceChecks.AsNoTracking().Where(c => c.Id == id).Select(c => c.ReportJson).FirstOrDefaultAsync(cancellationToken);
                var verdict = SourceRightsRule.Derive(Read<ScraperSourceCheckReport>(json));
                if (verdict.Conclusive && !verdict.Refused) return verdict;
            }

            return null;
        }

        /// <summary>
        /// The report of the source's last full check, whose bars a terms-only check must read again before it lifts a class: the
        /// latest check asked as a full one (<see cref="SourceRightsRule.FullMode"/>), whatever mode its report names, or a check
        /// from before the mode was recorded whose report is not terms-only. Terms-only checks, the lane's and an admin's, are
        /// passed over, not taken as the end of the search.
        /// </summary>
        public static async Task<ScraperSourceCheckReport?> LastFullReportAsync(ApplicationDbContext db, long sourceId, CancellationToken cancellationToken = default)
        {
            var rows = await db.SourceChecks.AsNoTracking()
                .Where(c => c.ScrapingSourceId == sourceId && c.ReportJson != null && c.Purpose != SourceAdmissionService.TermsOnlyPurpose
                    && (c.Mode == null || c.Mode == SourceRightsRule.FullMode))
                .OrderByDescending(c => c.StartedUtc).ThenByDescending(c => c.Id)
                .Select(c => new { c.Id, c.Mode })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                var json = await db.SourceChecks.AsNoTracking().Where(c => c.Id == row.Id).Select(c => c.ReportJson).FirstOrDefaultAsync(cancellationToken);
                var report = Read<ScraperSourceCheckReport>(json);
                if (report == null) continue;
                if (row.Mode == SourceRightsRule.FullMode || !SourceRightsRule.IsTermsOnly(report)) return report;
            }

            return null;
        }

        /// <summary>
        /// Sets every recipe of the source to its effective class and AI flag, and withholds or releases facts-only prose to match; journaled per recipe,
        /// and a withhold also as one source journal entry with the count of recipes and approved recipes (<see cref="SourceJournal.FactsOnlyProseField"/>).
        /// A facts-only recipe is withheld whenever its shown method is not the clean-room lane's own, a quarantined import and a recipe with a step a
        /// person edited included, so no reader (author, household or curator) is served the publisher's description or untouched steps.
        /// With <paramref name="keepModified"/> the recipes keep their LastModifiedDate and LastModifiedByPersonId, as the undo of a retire leaves them.
        /// </summary>
        public static async Task<(int Restamped, int Withheld, int Released)> SyncRecipesAsync(ApplicationDbContext db, ScrapingSourceEntity source, DateTime now, long by, CancellationToken cancellationToken = default, bool keepModified = false)
        {
            var effective = EffectiveClass(source);
            var recipes = await SourceAdmissionService.RecipesFrom(db.Recipes, source.Domain).ToListAsync(cancellationToken);
            if (recipes.Count == 0) return (0, 0, 0);
            var restamped = 0;
            var withheld = 0;
            var withheldApproved = 0;
            foreach (var recipe in recipes)
            {
                if (recipe.SourceRights != effective || recipe.SourceAiReserved != source.AiReserved)
                {
                    recipe.SourceRights = effective;
                    recipe.SourceAiReserved = source.AiReserved;
                    restamped++;
                }

                if (effective == SourceRightsRule.FactsOnly && !recipe.ProseWithheld && !OwnMethod(recipe))
                {
                    recipe.ProseWithheld = true;
                    db.AuditLogEntries.Add(RecipeEntry(recipe.Id, FactsOnlyWithholdChangeType, nameof(RecipeEntity.ProseWithheld), "false", $"true | facts-only source {source.Domain}", now, by));
                    withheld++;
                    if (recipe.CurationStatusId == (long)CurationStatusEnum.Curated) withheldApproved++;
                }
            }

            if (withheld > 0)
            {
                var kind = await ClassCheckKindAsync(db, source, cancellationToken);
                db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.FactsOnlyWithhold, SourceJournal.FactsOnlyProseField,
                    SourceJournal.Value(SourceJournal.Shown), SourceJournal.Value(SourceJournal.Withheld,
                        $"{withheld} recipes ({withheldApproved} approved) withheld by the facts-only class of {kind} check {source.RightsCheckId?.ToString(CultureInfo.InvariantCulture) ?? "(none)"}"), now, by));
            }

            var released = 0;
            if (effective == SourceRightsRule.Clear)
            {
                foreach (var recipe in recipes.Where(r => r.ProseWithheld))
                {
                    if (!await StillHeldByFactsOnlyAsync(db, recipe.Id, cancellationToken)) continue;
                    recipe.ProseWithheld = false;
                    db.AuditLogEntries.Add(RecipeEntry(recipe.Id, FactsOnlyReleaseChangeType, nameof(RecipeEntity.ProseWithheld), "true", $"false | {source.Domain} is {effective ?? "unclassed"}", now, by));
                    released++;
                }
            }

            if (keepModified) await db.SaveKeepingModifiedAsync(cancellationToken);
            else await db.SaveChangesAsync(cancellationToken);
            return (restamped, withheld, released);
        }

        /// <summary>The kind of check the source's class came from: <c>terms-only</c> or <c>full</c>.</summary>
        private static async Task<string> ClassCheckKindAsync(ApplicationDbContext db, ScrapingSourceEntity source, CancellationToken cancellationToken)
        {
            if (source.RightsCheckId is not { } id) return SourceRightsRule.FullMode;
            var check = await db.SourceChecks.AsNoTracking().Where(c => c.Id == id).Select(c => new { c.Mode, c.Purpose }).FirstOrDefaultAsync(cancellationToken);
            return check != null && (check.Mode == SourceRightsRule.TermsOnlyMode || check.Purpose == SourceAdmissionService.TermsOnlyPurpose)
                ? SourceRightsRule.TermsOnlyMode : SourceRightsRule.FullMode;
        }

        /// <summary>
        /// The prose each source's class withholds, before and after (<see cref="SourceProseFiguresModel"/>): its recipes and approved
        /// recipes, those withheld now, and those a facts-only class withholds when it comes, by the same test as <see cref="SyncRecipesAsync"/>.
        /// </summary>
        public static async Task<Dictionary<long, SourceProseFiguresModel>> ProseFiguresAsync(ApplicationDbContext db, IEnumerable<ScrapingSourceEntity> sources, CancellationToken cancellationToken = default)
        {
            var list = sources.ToList();
            var checkIds = list.Where(s => s.RightsCheckId != null).Select(s => s.RightsCheckId!.Value).Distinct().ToList();
            var termsChecks = (await db.SourceChecks.AsNoTracking()
                    .Where(c => checkIds.Contains(c.Id) && (c.Mode == SourceRightsRule.TermsOnlyMode || c.Purpose == SourceAdmissionService.TermsOnlyPurpose))
                    .Select(c => c.Id).ToListAsync(cancellationToken))
                .ToHashSet();
            var figures = new Dictionary<long, SourceProseFiguresModel>();
            foreach (var source in list)
            {
                var rows = await SourceAdmissionService.RecipesFrom(db.Recipes.AsNoTracking(), source.Domain)
                    .Select(r => new
                    {
                        Approved = r.CurationStatusId == (long)CurationStatusEnum.Curated,
                        r.ProseWithheld,
                        Own = r.ProseLaneVersion != null && r.ProseAttempts == 0 && !r.ContainsSourceProse,
                    })
                    .ToListAsync(cancellationToken);
                figures[source.Id] = new SourceProseFiguresModel
                {
                    SourceId = source.Id,
                    Domain = source.Domain,
                    RightsClass = EffectiveClass(source),
                    ClassCheckId = source.RightsCheckId,
                    ClassFromTermsOnly = source.RightsCheckId is { } id && termsChecks.Contains(id),
                    Recipes = rows.Count,
                    Approved = rows.Count(r => r.Approved),
                    Withheld = rows.Count(r => r.ProseWithheld),
                    WithheldApproved = rows.Count(r => r.ProseWithheld && r.Approved),
                    WouldWithhold = rows.Count(r => !r.ProseWithheld && !r.Own),
                    WouldWithholdApproved = rows.Count(r => !r.ProseWithheld && !r.Own && r.Approved),
                };
            }

            return figures;
        }

        /// <summary>
        /// Undoes a facts-only withhold of the source (its <see cref="SourceJournal.FactsOnlyProseField"/> entry, or the class entry that made it
        /// facts-only). The withhold follows the class by rule, so the class goes back to what it was before its latest change to facts-only
        /// (kept on the check it was derived from, so the lane's re-derive of stale classes does not bring it back from the same report), and
        /// every recipe of the source whose latest prose change is a facts-only withhold is shown again. Both are journaled, each as an undo
        /// that can itself be undone. Returns why it cannot be done, or null.
        /// </summary>
        public static async Task<string?> UndoFactsOnlyAsync(ApplicationDbContext db, ScrapingSourceEntity source, AuditLogEntryEntity entry, DateTime now, long personId, CancellationToken cancellationToken = default)
        {
            var classEntry = entry.PropertyName == SourceJournal.RightsField
                ? entry
                : await db.AuditLogEntries.AsNoTracking()
                    .Where(e => e.EntityType == SourceJournal.EntityType && e.EntityId == source.Id && e.PropertyName == SourceJournal.RightsField)
                    .OrderByDescending(e => e.Id)
                    .FirstOrDefaultAsync(cancellationToken);
            if (classEntry == null || SourceJournal.State(classEntry.NewValue) != SourceRightsRule.FactsOnly)
                return "No journal entry of the facts-only class is left to take back.";
            if (classEntry.ChangeType == SourceJournal.RightsByHand || source.RightsRecordId != null)
                return "This facts-only class was recorded by hand; undo the record's own journal entry to take it back with its withhold.";

            var oldRights = RightsValue(source);
            if (!Restore(source, SourceJournal.RightsField, classEntry.OldValue, now, personId))
                return "This entry does not hold the old facts whole, so it cannot be undone.";
            source.LastModifiedDate = now;
            source.LastModifiedByPersonId = personId;
            var note = $"undo of entry {entry.Id}";
            var restored = RightsValue(source);
            db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Undo, SourceJournal.RightsField, oldRights,
                SourceJournal.Value(SourceJournal.State(restored), $"{SourceJournal.Detail(restored)}; {note}".TrimStart(';', ' ')), now, personId));

            var released = 0;
            var releasedApproved = 0;
            foreach (var recipe in await SourceAdmissionService.RecipesFrom(db.Recipes, source.Domain).Where(r => r.ProseWithheld).ToListAsync(cancellationToken))
            {
                if (!await StillHeldByFactsOnlyAsync(db, recipe.Id, cancellationToken)) continue;
                recipe.ProseWithheld = false;
                db.AuditLogEntries.Add(RecipeEntry(recipe.Id, FactsOnlyReleaseChangeType, nameof(RecipeEntity.ProseWithheld), "true", $"false | {note} of source {source.Domain}", now, personId));
                released++;
                if (recipe.CurationStatusId == (long)CurationStatusEnum.Curated) releasedApproved++;
            }

            db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Undo, SourceJournal.FactsOnlyProseField, SourceJournal.Value(SourceJournal.Withheld),
                SourceJournal.Value(SourceJournal.Shown, $"{released} recipes ({releasedApproved} approved) shown again; class {SourceRightsRule.FactsOnly} -> {source.RightsClass ?? SourceJournal.None}; {note}"), now, personId));
            await db.SaveChangesAsync(cancellationToken);
            await SyncRecipesAsync(db, source, now, personId, cancellationToken);
            return null;
        }

        /// <summary>Whether the recipe's latest prose change is a facts-only withhold, so ending it shows exactly what was shown before.</summary>
        internal static async Task<bool> StillHeldByFactsOnlyAsync(ApplicationDbContext db, long recipeId, CancellationToken cancellationToken)
        {
            var rows = await db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.EntityId == recipeId)
                .OrderByDescending(a => a.Timestamp).ThenByDescending(a => a.Id)
                .Take(200)
                .ToListAsync(cancellationToken);
            var latest = rows.FirstOrDefault(ProseLaneJournal.TouchesProse);
            return latest?.ChangeType == FactsOnlyWithholdChangeType;
        }

        /// <summary>How strict a class is: clear, facts-only, permission-needed, forbidden.</summary>
        internal static int Strictness(string? rightsClass) => rightsClass == null ? -1 : SourceRightsRule.Classes.ToList().IndexOf(rightsClass);

        /// <summary>The classes recorded by hand that stand now, by host.</summary>
        public static async Task<Dictionary<string, SourceRightsRecordEntity>> ActiveRecordsAsync(ApplicationDbContext db, CancellationToken cancellationToken = default) =>
            (await db.SourceRightsRecords.AsNoTracking().Where(r => r.WithdrawnAtUtc == null).OrderBy(r => r.Id).ToListAsync(cancellationToken))
                .GroupBy(r => r.Host, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

        /// <summary>Whether a class recorded by hand bars the host (forbidden or permission-needed).</summary>
        public static bool Bars(SourceRightsRecordEntity? record) =>
            record?.RightsClass is SourceRightsRule.Forbidden or SourceRightsRule.PermissionNeeded;

        /// <summary>The web sources of a host (its bare and www. rows).</summary>
        private static async Task<List<ScrapingSourceEntity>> SourcesOfHostAsync(ApplicationDbContext db, string host, CancellationToken cancellationToken)
        {
            var www = "www." + host;
            return (await db.ScrapingSources.Where(s => s.Kind == ScrapingSourceEntity.WebKind && (s.Domain == host || s.Domain == www)).OrderBy(s => s.Id).ToListAsync(cancellationToken))
                .Where(s => SourceAdmissionPolicy.NormalizeDomain(s.Domain) == host).ToList();
        }

        public async Task<SourceRightsByHandResultModel> RecordByHandAsync(SourceRightsByHandRequestModel request, bool apply, long personId, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var host = SourceAdmissionPolicy.NormalizeDomain(request.Host);
            var rightsClass = request.RightsClass?.Trim().ToLowerInvariant();
            var result = new SourceRightsByHandResultModel { Applied = false, Host = host ?? request.Host, RightsClass = rightsClass };
            var quote = System.Text.RegularExpressions.Regex.Replace(request.Quote ?? string.Empty, @"\s+", " ").Trim();
            var page = request.QuoteUrl?.Trim() ?? string.Empty;
            string? Refuse(string why)
            {
                result.Refused = why;
                return why;
            }

            if (host == null || SourceDiscoveryExclusion.Entry(host) == null)
            {
                Refuse("Name the host as a domain (example.com or www.example.com).");
                return result;
            }

            if (rightsClass == null || !SourceRightsRule.Classes.Contains(rightsClass))
            {
                Refuse($"The class is one of {string.Join(", ", SourceRightsRule.Classes)}.");
                return result;
            }

            if (quote.Length == 0 || quote.Length > 1000)
            {
                Refuse("Quote the site's own deciding words (at most 1,000 characters; a sentence or two).");
                return result;
            }

            if (!Uri.TryCreate(page, UriKind.Absolute, out var pageUri) || pageUri.Scheme is not ("http" or "https"))
            {
                Refuse("Name the page the words stand on as an http or https address.");
                return result;
            }

            if (request.ReadOn == null || request.ReadOn.Value.Date > now.Date.AddDays(1))
            {
                Refuse("Give the date the words were read on that page (not in the future).");
                return result;
            }

            if (rightsClass == SourceRightsRule.Forbidden && !RightsSentences.Read(quote).Forbids)
            {
                Refuse("NOM's sentence reader does not read this quote as forbidding automated access or reuse; quote the forbidding sentence, or record permission-needed.");
                return result;
            }

            var sources = await SourcesOfHostAsync(_db, host, cancellationToken);
            var permitted = sources.Count > 0 && sources.All(s => s.PermissionRecordedAtUtc != null);
            var candidate = await _db.SourceCandidates.AsNoTracking().FirstOrDefaultAsync(c => c.Domain == host, cancellationToken);
            string? candidateClass = null;
            if (candidate?.LastCheckId is { } checkId
                && await _db.SourceChecks.AsNoTracking().Where(c => c.Id == checkId).Select(c => c.ReportJson).FirstOrDefaultAsync(cancellationToken) is { } json)
            {
                candidateClass = SourceRightsRule.Derive(Read<ScraperSourceCheckReport>(json)).Class;
            }

            result.Candidate = candidate?.Domain;
            result.CandidateClass = candidateClass;

            var active = (await ActiveRecordsAsync(_db, cancellationToken)).GetValueOrDefault(host);
            if (active != null)
            {
                result.Record = await RecordModelAsync(active, sources, candidate, cancellationToken);
                if (active.RightsClass == rightsClass && active.Quote == quote && active.QuoteUrl == page)
                {
                    result.AlreadyRecorded = true;
                    result.Excluded = Bars(active) && !permitted;
                    return result;
                }

                Refuse($"{host} already holds a class recorded by hand ({active.RightsClass}, record {active.Id}); undo its journal entry first.");
                return result;
            }

            if (rightsClass == SourceRightsRule.Clear && !permitted)
            {
                Refuse("A class recorded by hand is facts-only, permission-needed or forbidden; clear needs the publisher's written permission recorded on every source of the host first (Record permission).");
                return result;
            }

            foreach (var source in sources)
            {
                if (source.PermissionRecordedAtUtc == null && Strictness(rightsClass) < Strictness(source.RightsClass))
                {
                    Refuse($"{source.Domain} is {source.RightsClass} by its check (\"{source.RightsQuote}\"); a class recorded by hand may be as strict or stricter, never laxer, without a recorded written permission.");
                    return result;
                }
            }

            if (Strictness(rightsClass) < Strictness(candidateClass))
            {
                Refuse($"The candidate {host} is {candidateClass} by its last check; a class recorded by hand may be as strict or stricter, never laxer.");
                return result;
            }

            foreach (var source in sources)
            {
                result.Sources.Add(new SourceRightsByHandSourceModel
                {
                    SourceId = source.Id,
                    Domain = source.Domain,
                    OldClass = source.RightsClass,
                    NewClass = rightsClass,
                    Recipes = await SourceAdmissionService.RecipesFrom(_db.Recipes.AsNoTracking(), source.Domain).CountAsync(cancellationToken),
                });
            }

            result.Excluded = (rightsClass is SourceRightsRule.Forbidden or SourceRightsRule.PermissionNeeded) && !permitted;
            if (!apply) return result;

            var record = new SourceRightsRecordEntity
            {
                Host = host,
                RightsClass = rightsClass,
                Quote = quote,
                QuoteUrl = Clip(page, 2047)!,
                ReadOn = DateTime.SpecifyKind(request.ReadOn.Value.Date, DateTimeKind.Utc),
                RecordedByPersonId = personId,
                RecordedAtUtc = now,
                CreatedDate = now,
                CreatedByPersonId = personId,
            };
            _db.SourceRightsRecords.Add(record);
            await _db.SaveChangesAsync(cancellationToken);
            _db.AuditLogEntries.Add(new AuditLogEntryEntity
            {
                EntityType = SourceJournal.RecordEntityType,
                EntityId = record.Id,
                ChangeType = SourceJournal.RightsByHand,
                PropertyName = SourceJournal.RightsField,
                OldValue = SourceJournal.None,
                NewValue = Clip(RecordValue(record), 4000),
                Timestamp = now,
                ChangedByPersonId = personId,
            });
            foreach (var source in sources) ApplyRecord(_db, source, record, now, personId);
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var source in sources) await SyncRecipesAsync(_db, source, now, personId, cancellationToken);
            result.Applied = true;
            result.Record = await RecordModelAsync(record, sources, candidate, cancellationToken);
            _logger.LogInformation("Rights class {Class} recorded by hand for {Host} by person {PersonId} (record {RecordId}, {Sources} sources)", rightsClass, host, personId, record.Id, sources.Count);
            return result;
        }

        /// <summary>The record's journal value: its class, then the host, the quote, the page and the date read.</summary>
        internal static string RecordValue(SourceRightsRecordEntity record) =>
            SourceJournal.Value(record.RightsClass, string.Create(CultureInfo.InvariantCulture, $"{record.Host} by hand: \"{record.Quote}\" ({record.QuoteUrl}), read {record.ReadOn:yyyy-MM-dd}; record {record.Id}"));

        /// <summary>Sets a source to a class recorded by hand and journals it (<see cref="SourceJournal.RightsByHand"/>, the old class kept for the undo).</summary>
        internal static void ApplyRecord(ApplicationDbContext db, ScrapingSourceEntity source, SourceRightsRecordEntity record, DateTime now, long by)
        {
            var old = RightsValue(source);
            source.RightsClass = record.RightsClass;
            source.RightsQuote = Clip(record.Quote, 2047);
            source.RightsQuoteUrl = Clip(record.QuoteUrl, 2047);
            source.RightsRecordId = record.Id;
            source.RightsDerivedAtUtc = now;
            source.LastModifiedDate = now;
            source.LastModifiedByPersonId = by;
            db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.RightsByHand, SourceJournal.RightsField, old, RightsValue(source), now, by));
        }

        /// <summary>
        /// Puts every class recorded by hand on the web sources of its host that do not hold it yet (a source added after the
        /// record, or a bare and a www. row): run by the source lane before each tick and discovery run, so a new row of a
        /// recorded host is held before anything could fetch it. Returns how many sources it set. With
        /// <paramref name="syncRecipes"/> off the recipes of those sources are left as they are (the discovery preview).
        /// </summary>
        public static async Task<int> ApplyRecordsAsync(ApplicationDbContext db, DateTime now, CancellationToken cancellationToken = default, bool syncRecipes = true)
        {
            var records = await ActiveRecordsAsync(db, cancellationToken);
            if (records.Count == 0) return 0;
            var applied = new List<ScrapingSourceEntity>();
            foreach (var source in await db.ScrapingSources.Where(s => s.Kind == ScrapingSourceEntity.WebKind).ToListAsync(cancellationToken))
            {
                var host = SourceAdmissionPolicy.NormalizeDomain(source.Domain);
                if (host == null || !records.TryGetValue(host, out var record) || source.RightsRecordId == record.Id) continue;
                ApplyRecord(db, source, record, now, SystemConstants.SystemPersonId);
                applied.Add(source);
            }

            if (applied.Count == 0) return 0;
            await db.SaveChangesAsync(cancellationToken);
            if (syncRecipes)
                foreach (var source in applied) await SyncRecipesAsync(db, source, now, SystemConstants.SystemPersonId, cancellationToken);
            return applied.Count;
        }

        /// <summary>
        /// Withdraws a class recorded by hand (the undo of its journal entry, or of a source entry it wrote): every source it set goes
        /// back to the class it had before, from that source's own <see cref="SourceJournal.RightsByHand"/> entry, and a facts-only
        /// withhold the record made is ended where it is still the recipe's latest prose change; each is journaled as an undo. The
        /// record is kept, marked withdrawn. Returns why it cannot be done, or null.
        /// </summary>
        public static async Task<string?> WithdrawRecordAsync(ApplicationDbContext db, long recordId, long entryId, DateTime now, long personId, CancellationToken cancellationToken = default)
        {
            var record = await db.SourceRightsRecords.FirstOrDefaultAsync(r => r.Id == recordId, cancellationToken);
            if (record == null) return "The record of this entry is gone.";
            if (record.WithdrawnAtUtc != null) return "This class recorded by hand is already withdrawn.";
            var note = $"undo of entry {entryId}";
            var marker = $"\"recordId\":{record.Id.ToString(CultureInfo.InvariantCulture)}";
            var sources = await db.ScrapingSources.Where(s => s.RightsRecordId == record.Id).ToListAsync(cancellationToken);
            foreach (var source in sources)
            {
                var setBy = await db.AuditLogEntries.AsNoTracking()
                    .Where(e => e.EntityType == SourceJournal.EntityType && e.EntityId == source.Id && e.PropertyName == SourceJournal.RightsField
                        && e.ChangeType == SourceJournal.RightsByHand && e.NewValue != null && e.NewValue.Contains(marker))
                    .OrderByDescending(e => e.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                var oldValue = setBy?.OldValue ?? SourceJournal.Value(SourceJournal.None, JsonSerializer.Serialize(new RightsFacts(null, null, null, null), JsonOptions));
                var wasFactsOnly = EffectiveClass(source) == SourceRightsRule.FactsOnly;
                var before = RightsValue(source);
                if (!Restore(source, SourceJournal.RightsField, oldValue, now, personId))
                    return $"The entry that set {source.Domain} does not hold its old class whole, so the record cannot be withdrawn.";
                source.RightsRecordId = null;
                source.LastModifiedDate = now;
                source.LastModifiedByPersonId = personId;
                var restored = RightsValue(source);
                db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Undo, SourceJournal.RightsField, before,
                    SourceJournal.Value(SourceJournal.State(restored), $"{SourceJournal.Detail(restored)}; {note}".TrimStart(';', ' ')), now, personId));
                if (wasFactsOnly && EffectiveClass(source) != SourceRightsRule.FactsOnly)
                {
                    foreach (var recipe in await SourceAdmissionService.RecipesFrom(db.Recipes, source.Domain).Where(r => r.ProseWithheld).ToListAsync(cancellationToken))
                    {
                        if (!await StillHeldByFactsOnlyAsync(db, recipe.Id, cancellationToken)) continue;
                        recipe.ProseWithheld = false;
                        db.AuditLogEntries.Add(RecipeEntry(recipe.Id, FactsOnlyReleaseChangeType, nameof(RecipeEntity.ProseWithheld), "true", $"false | {note} of source {source.Domain}", now, personId));
                    }
                }
            }

            db.AuditLogEntries.Add(new AuditLogEntryEntity
            {
                EntityType = SourceJournal.RecordEntityType,
                EntityId = record.Id,
                ChangeType = SourceJournal.Undo,
                PropertyName = SourceJournal.RightsField,
                OldValue = Clip(RecordValue(record), 4000),
                NewValue = SourceJournal.Value(SourceJournal.None, $"withdrawn; {sources.Count} source(s) back to their earlier class; {note}"),
                Timestamp = now,
                ChangedByPersonId = personId,
            });
            record.WithdrawnAtUtc = now;
            record.WithdrawnByPersonId = personId;
            record.LastModifiedDate = now;
            record.LastModifiedByPersonId = personId;
            await db.SaveChangesAsync(cancellationToken);
            foreach (var source in sources) await SyncRecipesAsync(db, source, now, personId, cancellationToken);
            return null;
        }

        /// <summary>The record a source journal entry of <see cref="SourceJournal.RightsByHand"/> names, or null.</summary>
        public static long? RecordIdOf(AuditLogEntryEntity entry) => RecordIdIn(entry.NewValue);

        /// <summary>The record a journal value of the rights field names, or null: a class it holds stands on that record.</summary>
        public static long? RecordIdIn(string? value)
        {
            var match = System.Text.RegularExpressions.Regex.Match(value ?? string.Empty, "\"recordId\":(\\d+)");
            return match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        }

        public async Task<List<SourceRightsRecordModel>> RecordsAsync(CancellationToken cancellationToken = default) =>
            await RecordModelsAsync(_db, cancellationToken);

        /// <summary>Every class recorded by hand that stands now, with the sources and candidate it holds and the entry that withdraws it.</summary>
        public static async Task<List<SourceRightsRecordModel>> RecordModelsAsync(ApplicationDbContext db, CancellationToken cancellationToken = default)
        {
            var records = (await ActiveRecordsAsync(db, cancellationToken)).Values.OrderBy(r => r.Host, StringComparer.Ordinal).ToList();
            if (records.Count == 0) return new List<SourceRightsRecordModel>();
            var ids = records.Select(r => r.Id).ToList();
            var entries = await db.AuditLogEntries.AsNoTracking()
                .Where(e => e.EntityType == SourceJournal.RecordEntityType && ids.Contains(e.EntityId) && e.ChangeType == SourceJournal.RightsByHand)
                .Select(e => new { e.Id, e.EntityId })
                .ToListAsync(cancellationToken);
            var sources = await db.ScrapingSources.AsNoTracking().Where(s => s.RightsRecordId != null && ids.Contains(s.RightsRecordId.Value)).Select(s => new { s.Domain, s.RightsRecordId }).ToListAsync(cancellationToken);
            var hosts = records.Select(r => r.Host).ToList();
            var candidates = await db.SourceCandidates.AsNoTracking().Where(c => hosts.Contains(c.Domain)).Select(c => c.Domain).ToListAsync(cancellationToken);
            return records.Select(r => Model(r,
                entries.Where(e => e.EntityId == r.Id).Select(e => (long?)e.Id).DefaultIfEmpty().Max(),
                sources.Where(s => s.RightsRecordId == r.Id).Select(s => s.Domain).OrderBy(d => d, StringComparer.Ordinal).ToList(),
                candidates.Contains(r.Host) ? r.Host : null)).ToList();
        }

        private async Task<SourceRightsRecordModel> RecordModelAsync(SourceRightsRecordEntity record, List<ScrapingSourceEntity> sources, SourceCandidateEntity? candidate, CancellationToken cancellationToken)
        {
            var entry = await _db.AuditLogEntries.AsNoTracking()
                .Where(e => e.EntityType == SourceJournal.RecordEntityType && e.EntityId == record.Id && e.ChangeType == SourceJournal.RightsByHand)
                .OrderByDescending(e => e.Id).Select(e => (long?)e.Id).FirstOrDefaultAsync(cancellationToken);
            return Model(record, entry, sources.Select(s => s.Domain).ToList(), candidate?.Domain);
        }

        internal static SourceRightsRecordModel Model(SourceRightsRecordEntity record, long? entryId, List<string> sources, string? candidate) => new()
        {
            Id = record.Id,
            Host = record.Host,
            RightsClass = record.RightsClass,
            Quote = record.Quote,
            QuoteUrl = record.QuoteUrl,
            ReadOn = record.ReadOn,
            RecordedByPersonId = record.RecordedByPersonId,
            RecordedAtUtc = record.RecordedAtUtc,
            WithdrawnAtUtc = record.WithdrawnAtUtc,
            JournalEntryId = entryId,
            Sources = sources,
            Candidate = candidate,
        };

        public async Task<SourceActionResult> RecordPermissionAsync(long sourceId, SourcePermissionRequestModel request, long personId)
        {
            var source = await _db.ScrapingSources.FirstOrDefaultAsync(s => s.Id == sourceId);
            if (source == null) return SourceActionResult.Missing("No such source.");
            if (source.Kind != ScrapingSourceEntity.WebKind) return SourceActionResult.Refused("A hand source is never fetched; its licence facts are recorded with it.");
            if (string.IsNullOrWhiteSpace(request.GrantedBy) || string.IsNullOrWhiteSpace(request.Text) || request.GrantedOn == null)
                return SourceActionResult.Refused("A permission needs who gave it, when, and its text as the publisher wrote it.");
            if (request.Text.Trim().Length > 2000) return SourceActionResult.Refused("Keep the permission text to 2,000 characters; quote the sentences that grant it.");

            var now = Now();
            var old = PermissionValue(source);
            source.PermissionGrantedBy = Clip(request.GrantedBy.Trim(), 255);
            source.PermissionGrantedOn = DateTime.SpecifyKind(request.GrantedOn.Value.Date, DateTimeKind.Utc);
            source.PermissionText = request.Text.Trim();
            source.PermissionRecordedByPersonId = personId;
            source.PermissionRecordedAtUtc = now;
            source.LastModifiedDate = now;
            source.LastModifiedByPersonId = personId;
            _db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.Permission, SourceJournal.PermissionField, old, PermissionValue(source), now, personId));
            await _db.SaveChangesAsync();
            await SyncRecipesAsync(_db, source, now, personId);
            _logger.LogInformation("Written permission recorded for {Domain} by person {PersonId}", source.Domain, personId);
            return new SourceActionResult { Ok = true, Source = await SourceModelAsync(source) };
        }

        public async Task<SourceActionResult> SetFactsOnlyUseAsync(long sourceId, bool approve, long personId, string? reason)
        {
            var source = await _db.ScrapingSources.FirstOrDefaultAsync(s => s.Id == sourceId);
            if (source == null) return SourceActionResult.Missing("No such source.");
            if (approve && source.RightsClass != SourceRightsRule.FactsOnly)
                return SourceActionResult.Refused($"Facts-only use is approved only for a facts-only source; {source.Domain} is {source.RightsClass ?? "not classed yet"}.");
            if (approve == (source.FactsOnlyApprovedAt != null))
                return SourceActionResult.Refused(approve ? "Facts-only use of this source is already approved." : "Facts-only use of this source is not approved.");

            var now = Now();
            var old = FactsOnlyValue(source);
            source.FactsOnlyApprovedAt = approve ? now : null;
            source.FactsOnlyApprovedByPersonId = approve ? personId : null;
            source.LastModifiedDate = now;
            source.LastModifiedByPersonId = personId;
            var next = SourceJournal.Value(SourceJournal.State(FactsOnlyValue(source)), string.Join("; ", new[] { SourceJournal.Detail(FactsOnlyValue(source)), reason?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s))));
            _db.AuditLogEntries.Add(SourceJournal.Entry(source.Id, SourceJournal.FactsOnlyUse, SourceJournal.FactsOnlyField, old, next, now, personId));
            await _db.SaveChangesAsync();
            return new SourceActionResult { Ok = true, Source = await SourceModelAsync(source) };
        }

        public async Task<SourceRecipeStepModel> TitlesAsync(bool apply, long? sourceId = null, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var result = new SourceRecipeStepModel { Step = TitlesStep, Applied = apply, Stamp = now, RuleVersion = RecipeTitleRule.Version };
            var query = _db.Recipes.Where(r => r.SourceRights == SourceRightsRule.FactsOnly && r.ScrapedAtUtc != null);
            if (sourceId != null && await _db.ScrapingSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken) is { } one)
                query = SourceAdmissionService.RecipesFrom(query, one.Domain);
            var recipes = await query.OrderBy(r => r.Id).ToListAsync(cancellationToken);
            foreach (var recipe in recipes)
            {
                result.Examined++;
                if (recipe.Version > 1)
                {
                    Skip(result, "a person edited the recipe");
                    continue;
                }

                var reading = RecipeTitleRule.Reduce(recipe.Name, RecipeTitleRule.BrandNames(recipe.SourceAttribution, recipe.SourceSite));
                if (!reading.Changed) continue;
                result.Changed++;
                result.Changes.Add(new SourceRecipeChangeModel { RecipeId = recipe.Id, Domain = Host(recipe.SourceUrl), Old = recipe.Name, New = reading.Title, Reason = reading.Reason });
                if (!apply) continue;
                _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, TitleChangeType, nameof(RecipeEntity.Name), recipe.Name, reading.Title, now, SystemConstants.SystemPersonId));
                recipe.Name = reading.Title;
            }

            if (apply) await _db.SaveChangesAsync(cancellationToken);
            Trim(result);
            return result;
        }

        public async Task<SourceRecipeStepModel> CreditsAsync(bool apply, long? sourceId = null, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var result = new SourceRecipeStepModel { Step = CreditsStep, Applied = apply, Stamp = now, RuleVersion = CreditLines.Version };
            var query = _db.Recipes.Where(r => r.ScrapedAtUtc != null && r.SourceUrl != null && r.SourceCredit == null);
            if (sourceId != null && await _db.ScrapingSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken) is { } one)
                query = SourceAdmissionService.RecipesFrom(query, one.Domain);
            var ids = await query.OrderBy(r => r.Id).Select(r => r.Id).ToListAsync(cancellationToken);
            foreach (var chunk in ids.Chunk(500))
            {
                var recipes = await _db.Recipes.Where(r => chunk.Contains(r.Id)).ToListAsync(cancellationToken);
                var texts = await SourceTextsAsync(chunk, cancellationToken);
                foreach (var recipe in recipes)
                {
                    result.Examined++;
                    var credit = CreditLines.Join(texts.GetValueOrDefault(recipe.Id) ?? new List<string?> { recipe.Description });
                    if (credit == null) continue;
                    result.Changed++;
                    result.Changes.Add(new SourceRecipeChangeModel { RecipeId = recipe.Id, Domain = Host(recipe.SourceUrl), New = credit });
                    if (!apply) continue;
                    _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, CreditChangeType, nameof(RecipeEntity.SourceCredit), null, credit, now, SystemConstants.SystemPersonId));
                    recipe.SourceCredit = credit;
                }

                if (apply) await _db.SaveChangesAsync(cancellationToken);
            }

            Trim(result);
            return result;
        }

        /// <summary>The source texts of each recipe a credit line may stand in: the stored JSON-LD's description and method, else the newest record's.</summary>
        private async Task<Dictionary<long, List<string?>>> SourceTextsAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken)
        {
            var documents = await _db.ScrapedDocuments.AsNoTracking()
                .Where(d => ids.Contains(d.RecipeId))
                .OrderBy(d => d.Id)
                .Select(d => new { d.RecipeId, d.Format, d.RawJsonLd })
                .ToListAsync(cancellationToken);
            var texts = new Dictionary<long, List<string?>>();
            foreach (var group in documents.GroupBy(d => d.RecipeId))
            {
                var list = new List<string?>();
                foreach (var d in group)
                {
                    if (d.Format == ScrapedDocumentFormat.JsonLd)
                    {
                        if (RewriteFidelity.Source(d.RawJsonLd) is { } source) list.AddRange(source.Steps.Prepend(source.Description));
                    }
                    else if (Read<ScraperRecipe>(d.RawJsonLd) is { } record)
                    {
                        list.Add(record.Description);
                        list.AddRange(record.Steps.Select(s => s.Instruction));
                    }
                }

                texts[group.Key] = list;
            }

            return texts;
        }

        public async Task<SourceRecipeStepModel> RetentionAsync(bool apply, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var result = new SourceRecipeStepModel { Step = RetentionStep, Applied = apply, Stamp = now };
            var ids = await RetentionCandidates(now)
                .OrderBy(r => r.Id)
                .Select(r => r.Id)
                .Take(Math.Clamp(_settings.RetentionBatch, 1, 5000))
                .ToListAsync(cancellationToken);
            foreach (var id in ids)
            {
                result.Examined++;
                var recipe = await _db.Recipes.FirstAsync(r => r.Id == id, cancellationToken);
                var documents = await _db.ScrapedDocuments.Where(d => d.RecipeId == id).OrderBy(d => d.Id).ToListAsync(cancellationToken);
                var facts = FactsRecord(recipe, documents);
                if (facts == null)
                {
                    Skip(result, "no ingredient lines to keep");
                    continue;
                }

                var state = recipe.ProseAttempts == 0 ? "rewrite stands" : "given up";
                var copies = await ProseCopiesAsync(recipe, cancellationToken);
                result.Changed++;
                result.Changes.Add(new SourceRecipeChangeModel
                {
                    RecipeId = id, Domain = Host(recipe.SourceUrl), Old = $"{documents.Count} documents, {copies.Count} journal and step copies of its prose",
                    New = $"facts record of {facts.Ingredients.Count} lines", Reason = state,
                });
                if (!apply) continue;

                if (recipe.SourceCredit == null && CreditLines.Join((await SourceTextsAsync(new[] { id }, cancellationToken)).GetValueOrDefault(id) ?? new List<string?>()) is { } credit)
                {
                    _db.AuditLogEntries.Add(RecipeEntry(id, CreditChangeType, nameof(RecipeEntity.SourceCredit), null, credit, now, SystemConstants.SystemPersonId));
                    recipe.SourceCredit = credit;
                }

                var node = JsonSerializer.SerializeToNode(facts, RecordOptions)!.AsObject();
                node.Remove("rawJsonLd");
                node[ReducedMarker] = true;
                var content = node.ToJsonString(RecordOptions);
                var kept = new ScrapedDocumentEntity
                {
                    RecipeId = id,
                    SourceUrl = recipe.SourceUrl ?? string.Empty,
                    RawJsonLd = content,
                    Format = ScrapedDocumentFormat.ScraperRecipe,
                    ContentSha256 = SourceRecord.Sha256(content),
                    Version = documents.Where(d => d.Format == ScrapedDocumentFormat.ScraperRecipe).Select(d => d.Version).DefaultIfEmpty(0).Max() + 1,
                    FetchedAtUtc = documents.Select(d => d.FetchedAtUtc).DefaultIfEmpty(now).Max(),
                    CreatedDate = now,
                    CreatedByPersonId = SystemConstants.SystemPersonId,
                };
                _db.ScrapedDocuments.Add(kept);
                foreach (var document in documents)
                {
                    document.IsDeleted = true;
                    document.DeletedAt = now;
                    document.DeletedByPersonId = SystemConstants.SystemPersonId;
                }

                if (copies.Count > 0)
                {
                    var heldContent = JsonSerializer.Serialize(new HeldCopies(copies.Select(c => c.Held).ToList()), JsonOptions);
                    var held = new ScrapedDocumentEntity
                    {
                        RecipeId = id,
                        SourceUrl = recipe.SourceUrl ?? string.Empty,
                        RawJsonLd = heldContent,
                        Format = ScrapedDocumentFormat.HeldProse,
                        ContentSha256 = SourceRecord.Sha256(heldContent),
                        FetchedAtUtc = now,
                        CreatedDate = now,
                        CreatedByPersonId = SystemConstants.SystemPersonId,
                        IsDeleted = true,
                        DeletedAt = now,
                        DeletedByPersonId = SystemConstants.SystemPersonId,
                    };
                    _db.ScrapedDocuments.Add(held);
                    foreach (var copy in copies) copy.Reduce();
                    documents.Add(held);
                }

                await _db.SaveChangesAsync(cancellationToken);
                var removed = documents.Select(d => new RetainedDocument(d.Id, d.Format, d.ContentSha256 ?? SourceRecord.Sha256(d.RawJsonLd))).ToList();
                _db.AuditLogEntries.Add(RecipeEntry(id, RetentionChangeType, DocumentsProperty,
                    JsonSerializer.Serialize(new RetentionOld(removed, state), JsonOptions), JsonSerializer.Serialize(new RetentionNew(kept.Id, kept.ContentSha256!), JsonOptions), now, SystemConstants.SystemPersonId));
                await _db.SaveChangesAsync(cancellationToken);
                _db.ChangeTracker.Clear();
            }

            Trim(result);
            return result;
        }

        /// <summary>
        /// The facts-only recipes whose stored source still holds prose and whose rewrite has stood, or
        /// whose rewrite the lane gave up, for at least ProseRetentionDays.
        /// </summary>
        private IQueryable<RecipeEntity> RetentionCandidates(DateTime now)
        {
            var before = now.AddDays(-Math.Max(0, _settings.ProseRetentionDays));
            var given = ProseCleanRoom.AttemptCount;
            var marker = $"\"{ReducedMarker}\":true";
            return _db.Recipes.AsNoTracking()
                .Where(r => r.SourceRights == SourceRightsRule.FactsOnly && r.SourceUrl != null && r.ProseLaneVersion != null && r.ProseRewriteAttemptedAt != null && r.ProseRewriteAttemptedAt <= before
                    && ((r.ProseAttempts == 0 && !r.ProseWithheld && !r.ContainsSourceProse) || r.ProseAttempts >= given))
                .Where(r => _db.ScrapedDocuments.Any(d => d.RecipeId == r.Id && (d.Format == ScrapedDocumentFormat.JsonLd || !d.RawJsonLd.Contains(marker))));
        }

        public const string ReducedMarker = "reduced";

        /// <summary>What a reduced copy of the publisher's prose reads in place of the text: the prefix, then the SHA-256 of what went.</summary>
        public const string ReducedValuePrefix = "(reduced by prose retention, sha256:";

        /// <summary>Whether a journal or step value is a reduced copy (<see cref="ReducedValuePrefix"/>), whose text an undo cannot put back.</summary>
        public static bool IsReduced(string? value) => value != null && value.StartsWith(ReducedValuePrefix, StringComparison.Ordinal);

        private static string ReducedValue(string value) => $"{ReducedValuePrefix}{SourceRecord.Sha256(value)})";

        internal sealed record HeldCopy(string Kind, long Id, string Field, string? Value);

        internal sealed record HeldCopies(List<HeldCopy> Copies);

        private sealed record ProseCopy(HeldCopy Held, Action Reduce);

        private const string AuditCopy = "audit";
        private const string StepCopy = "step";
        private const string ReprocessCopy = "reprocess";

        private static readonly System.Text.RegularExpressions.Regex WriterTag = new(@"^\[[^\]]*\]\s*", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Every other copy of a reduced recipe's prose the engine still holds, each with how to reduce it: the
        /// description and step values of its journal rows (the prose lane's old values, a re-check's, a
        /// marker strip's or a step split's), the text of its removed step rows, and the step texts of its
        /// rebuild journal. A value is kept only when it is what the recipe shows now (its description or a
        /// live step, the clean-room lane's own words) or a person wrote it.
        /// </summary>
        private async Task<List<ProseCopy>> ProseCopiesAsync(RecipeEntity recipe, CancellationToken cancellationToken)
        {
            var copies = new List<ProseCopy>();
            var steps = await _db.RecipeSteps.IgnoreQueryFilters().Where(s => s.RecipeId == recipe.Id).ToListAsync(cancellationToken);
            var shown = new HashSet<string>(StringComparer.Ordinal);
            void Keep(string? text)
            {
                if (!string.IsNullOrWhiteSpace(text)) shown.Add(text.Trim());
            }

            Keep(recipe.Description);
            foreach (var step in steps.Where(s => !s.IsDeleted))
            {
                Keep(step.Description);
                Keep(step.Summary);
            }

            bool Reducible(string? value)
            {
                if (string.IsNullOrWhiteSpace(value) || IsReduced(value)) return false;
                var text = WriterTag.Replace(value, string.Empty).Trim();
                return text is not "" and not "(continued)" and not "(removed)" && !shown.Contains(text) && !shown.Contains(value.Trim());
            }

            var rows = await _db.AuditLogEntries
                .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.EntityId == recipe.Id && a.PropertyName != null
                    && (a.PropertyName == ProseLaneJournal.DescriptionProperty || a.PropertyName == "RecipeSteps" || a.PropertyName.StartsWith(ProseLaneJournal.StepPrefix))
                    && a.ChangeType != ProseRecheckService.DescriptionByPersonChangeType)
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                if (Reducible(row.OldValue))
                {
                    var old = row.OldValue!;
                    copies.Add(new ProseCopy(new HeldCopy(AuditCopy, row.Id, nameof(row.OldValue), old), () => row.OldValue = ReducedValue(old)));
                }

                if (Reducible(row.NewValue))
                {
                    var next = row.NewValue!;
                    copies.Add(new ProseCopy(new HeldCopy(AuditCopy, row.Id, nameof(row.NewValue), next), () => row.NewValue = ReducedValue(next)));
                }
            }

            foreach (var step in steps.Where(s => s.IsDeleted))
            {
                if (Reducible(step.Description))
                {
                    var text = step.Description;
                    copies.Add(new ProseCopy(new HeldCopy(StepCopy, step.Id, nameof(step.Description), text), () => step.Description = ReducedValue(text)));
                }

                if (Reducible(step.Summary))
                {
                    var text = step.Summary;
                    copies.Add(new ProseCopy(new HeldCopy(StepCopy, step.Id, nameof(step.Summary), text), () => step.Summary = RecipeStepSplit.Clamp(ReducedValue(text), 255)));
                }
            }

            foreach (var entry in await _db.RecipeReprocessJournals.Where(j => j.RecipeId == recipe.Id).ToListAsync(cancellationToken))
            {
                foreach (var (field, value, set) in new (string, string?, Action<string>)[]
                {
                    (nameof(entry.OldSteps), entry.OldSteps, v => entry.OldSteps = v),
                    (nameof(entry.NewSteps), entry.NewSteps, v => entry.NewSteps = v),
                })
                {
                    if (value == null || ReduceSteps(value, Reducible) is not { } reduced) continue;
                    copies.Add(new ProseCopy(new HeldCopy(ReprocessCopy, entry.Id, field, value), () => set(reduced)));
                }
            }

            return copies;
        }

        /// <summary>The journal's step rows with every reducible description and summary reduced; null when none is.</summary>
        private static string? ReduceSteps(string json, Func<string?, bool> reducible)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(json);
            }
            catch (JsonException)
            {
                return null;
            }

            if (node is not JsonArray rows) return null;
            var changed = false;
            foreach (var row in rows.OfType<JsonObject>())
            {
                foreach (var property in row.Where(p => p.Key.Equals("description", StringComparison.OrdinalIgnoreCase) || p.Key.Equals("summary", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToList())
                {
                    var text = row[property] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
                    if (!reducible(text)) continue;
                    row[property] = ReducedValue(text!);
                    changed = true;
                }
            }

            return changed ? rows.ToJsonString() : null;
        }

        /// <summary>Puts every held copy back where it was reduced (a retention undo).</summary>
        private async Task RestoreCopiesAsync(HeldCopies? held, CancellationToken cancellationToken)
        {
            if (held == null) return;
            foreach (var copy in held.Copies)
            {
                switch (copy.Kind)
                {
                    case AuditCopy when await _db.AuditLogEntries.FirstOrDefaultAsync(a => a.Id == copy.Id, cancellationToken) is { } row:
                        if (copy.Field == nameof(row.OldValue)) row.OldValue = copy.Value;
                        else row.NewValue = copy.Value;
                        break;
                    case StepCopy when await _db.RecipeSteps.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == copy.Id, cancellationToken) is { } step:
                        if (copy.Field == nameof(step.Description)) step.Description = copy.Value ?? string.Empty;
                        else step.Summary = copy.Value ?? string.Empty;
                        break;
                    case ReprocessCopy when await _db.RecipeReprocessJournals.FirstOrDefaultAsync(j => j.Id == copy.Id, cancellationToken) is { } entry:
                        if (copy.Field == nameof(entry.OldSteps)) entry.OldSteps = copy.Value;
                        else entry.NewSteps = copy.Value;
                        break;
                }
            }
        }

        private static readonly JsonSerializerOptions RecordOptions = new(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        };

        internal sealed record RetainedDocument(long Id, string Format, string Sha256);

        internal sealed record RetentionOld(List<RetainedDocument> Removed, string State);

        internal sealed record RetentionNew(long Kept, string Sha256);

        /// <summary>
        /// What a rebuild needs of a facts-only recipe's source, and no more: the dish name as NOM shows it,
        /// the source URL, every ingredient line as the newest record (or the JSON-LD) gives it, the times,
        /// yield and servings. The description, the method, the image and the raw JSON-LD are not kept.
        /// Null when no ingredient line can be kept.
        /// </summary>
        internal static ScraperRecipe? FactsRecord(RecipeEntity recipe, IReadOnlyList<ScrapedDocumentEntity> documents)
        {
            var record = documents.Where(d => d.Format != ScrapedDocumentFormat.JsonLd).OrderByDescending(d => d.Version).ThenByDescending(d => d.Id)
                .Select(d => Read<ScraperRecipe>(d.RawJsonLd)).FirstOrDefault(r => r != null && r.Ingredients.Count > 0);
            var ingredients = record?.Ingredients
                ?? documents.Where(d => d.Format == ScrapedDocumentFormat.JsonLd).OrderByDescending(d => d.Id)
                    .Select(d => ProseCheck.SourceLines(d.RawJsonLd)).FirstOrDefault(l => l.Count > 0)?
                    .Select(line => new ScraperIngredient { RawLine = line, Name = line }).ToList();
            if (ingredients == null || ingredients.Count == 0) return null;
            return new ScraperRecipe
            {
                Name = recipe.Name,
                SourceUrl = recipe.SourceUrl,
                SourceSite = record?.SourceSite ?? recipe.SourceSite,
                Author = record?.Author,
                PrepTime = record?.PrepTime ?? recipe.PrepTime,
                CookTime = record?.CookTime ?? recipe.CookTime,
                TotalTime = record?.TotalTime ?? recipe.TotalTime,
                PrepTimeMinutes = record?.PrepTimeMinutes ?? (int?)recipe.PrepTimeMinutes,
                CookTimeMinutes = record?.CookTimeMinutes ?? (int?)recipe.CookTimeMinutes,
                TotalTimeMinutes = record?.TotalTimeMinutes,
                RecipeYield = record?.RecipeYield ?? recipe.RecipeYield,
                RecipeServings = record?.RecipeServings ?? recipe.RecipeServings,
                Ingredients = ingredients.Select(i => new ScraperIngredient { RawLine = i.RawLine, Name = i.Name, Quantity = i.Quantity, Unit = i.Unit, Notes = i.Notes }).ToList(),
            };
        }

        public async Task<SourceRecipeStepModel> PurgeRetentionAsync(bool apply, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var result = new SourceRecipeStepModel { Step = PurgeStep, Applied = apply, Stamp = now };
            var before = now.AddDays(-Math.Max(0, _settings.RetentionUndoDays));
            var rows = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.ChangeType == RetentionChangeType && a.Timestamp <= before)
                .OrderBy(a => a.Id)
                .ToListAsync(cancellationToken);
            var undone = (await _db.AuditLogEntries.AsNoTracking()
                    .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.ChangeType == RetentionUndoChangeType)
                    .Select(a => a.NewValue).ToListAsync(cancellationToken))
                .ToHashSet();
            foreach (var row in rows)
            {
                var old = Read<RetentionOld>(row.OldValue);
                if (old == null || undone.Contains(row.Id.ToString(CultureInfo.InvariantCulture))) continue;
                var ids = old.Removed.Select(r => r.Id).ToList();
                var held = await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => ids.Contains(d.Id) && d.IsDeleted).ToListAsync(cancellationToken);
                if (held.Count == 0) continue;
                result.Examined++;
                result.Changed++;
                result.Changes.Add(new SourceRecipeChangeModel { RecipeId = row.EntityId, Old = $"{held.Count} held documents", New = "deleted" });
                if (!apply) continue;
                _db.ScrapedDocuments.RemoveRange(held);
                _db.AuditLogEntries.Add(RecipeEntry(row.EntityId, RetentionPurgeChangeType, DocumentsProperty, row.Id.ToString(CultureInfo.InvariantCulture),
                    JsonSerializer.Serialize(held.Select(d => new RetainedDocument(d.Id, d.Format, d.ContentSha256 ?? SourceRecord.Sha256(d.RawJsonLd))), JsonOptions), now, SystemConstants.SystemPersonId));
                await _db.SaveChangesAsync(cancellationToken);
            }

            Trim(result);
            return result;
        }

        public async Task<SourceRecipeStepModel> UndoStepAsync(string step, DateTime stamp, bool apply, CancellationToken cancellationToken = default)
        {
            var now = Now();
            var result = new SourceRecipeStepModel { Step = step + "-undo", Applied = apply, Stamp = now };
            var changeType = step switch
            {
                TitlesStep => TitleChangeType,
                CreditsStep => CreditChangeType,
                RetentionStep => RetentionChangeType,
                FactsOnlyStep => FactsOnlyWithholdChangeType,
                _ => null,
            };
            if (changeType == null)
            {
                result.Refused = $"No such step: {step} (titles, credits, retention, facts-only).";
                return result;
            }

            var from = stamp.AddMilliseconds(-1);
            var to = stamp.AddMilliseconds(1);
            var rows = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.ChangeType == changeType && a.Timestamp >= from && a.Timestamp <= to)
                .OrderBy(a => a.Id)
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                result.Examined++;
                var recipe = await _db.Recipes.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.Id == row.EntityId, cancellationToken);
                if (recipe == null)
                {
                    Skip(result, "recipe gone");
                    continue;
                }

                if (await _db.RecipeRemovals.AsNoTracking().AnyAsync(x => x.RecipeId == recipe.Id && x.UndoneAtUtc == null, cancellationToken))
                {
                    Skip(result, "recipe removed (taken from a forbidden or permission-needed source)");
                    continue;
                }

                if (await AlreadyUndoneAsync(step, row, cancellationToken))
                {
                    result.AlreadyUndone++;
                    Skip(result, AlreadyUndoneReason);
                    continue;
                }

                string? refusal = step switch
                {
                    TitlesStep => recipe.Name == row.NewValue ? null : "the title changed since",
                    CreditsStep => recipe.SourceCredit == row.NewValue ? null : "the credit changed since",
                    FactsOnlyStep => recipe.ProseWithheld && await StillHeldByFactsOnlyAsync(_db, recipe.Id, cancellationToken) ? null : "the prose changed since",
                    _ => await RetentionUndoRefusalAsync(row, cancellationToken),
                };
                if (refusal != null)
                {
                    Skip(result, refusal);
                    continue;
                }

                result.Changed++;
                result.Changes.Add(new SourceRecipeChangeModel { RecipeId = recipe.Id, Old = row.NewValue, New = row.OldValue });
                if (!apply) continue;
                switch (step)
                {
                    case TitlesStep:
                        recipe.Name = row.OldValue ?? recipe.Name;
                        _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, TitleUndoChangeType, nameof(RecipeEntity.Name), row.NewValue, row.OldValue, now, SystemConstants.SystemPersonId));
                        break;
                    case CreditsStep:
                        recipe.SourceCredit = row.OldValue;
                        _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, CreditUndoChangeType, nameof(RecipeEntity.SourceCredit), row.NewValue, row.OldValue, now, SystemConstants.SystemPersonId));
                        break;
                    case FactsOnlyStep:
                        recipe.ProseWithheld = false;
                        _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, FactsOnlyReleaseChangeType, nameof(RecipeEntity.ProseWithheld), "true", $"false | undo of {row.Id}", now, SystemConstants.SystemPersonId));
                        break;
                    default:
                        var old = Read<RetentionOld>(row.OldValue)!;
                        var kept = Read<RetentionNew>(row.NewValue)!;
                        var ids = old.Removed.Select(r => r.Id).ToList();
                        foreach (var document in await _db.ScrapedDocuments.IgnoreQueryFilters().Where(d => ids.Contains(d.Id)).ToListAsync(cancellationToken))
                        {
                            if (document.Format == ScrapedDocumentFormat.HeldProse)
                            {
                                await RestoreCopiesAsync(Read<HeldCopies>(document.RawJsonLd), cancellationToken);
                                _db.ScrapedDocuments.Remove(document);
                                continue;
                            }

                            document.IsDeleted = false;
                            document.DeletedAt = null;
                            document.DeletedByPersonId = null;
                        }

                        if (await _db.ScrapedDocuments.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == kept.Kept, cancellationToken) is { } reduced)
                            _db.ScrapedDocuments.Remove(reduced);
                        _db.AuditLogEntries.Add(RecipeEntry(recipe.Id, RetentionUndoChangeType, DocumentsProperty, row.NewValue, $"{row.Id}", now, SystemConstants.SystemPersonId));
                        break;
                }

                await _db.SaveChangesAsync(cancellationToken);
            }

            Trim(result);
            return result;
        }

        public const string AlreadyUndoneReason = "already undone";

        /// <summary>
        /// Whether a journal row of a titles, credits or facts-only run was already undone: a later undo row of the same recipe
        /// put back exactly what the row changed (titles and credits), or names the row (facts-only). A retention row says so
        /// in its own refusal.
        /// </summary>
        private async Task<bool> AlreadyUndoneAsync(string step, AuditLogEntryEntity row, CancellationToken cancellationToken)
        {
            var undoType = step switch
            {
                TitlesStep => TitleUndoChangeType,
                CreditsStep => CreditUndoChangeType,
                FactsOnlyStep => FactsOnlyReleaseChangeType,
                _ => null,
            };
            if (undoType == null) return false;
            var later = _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.EntityId == row.EntityId && a.ChangeType == undoType && a.Id > row.Id);
            if (step == FactsOnlyStep)
            {
                var named = $"false | undo of {row.Id.ToString(CultureInfo.InvariantCulture)}";
                return await later.AnyAsync(a => a.NewValue == named, cancellationToken);
            }

            return await later.AnyAsync(a => a.OldValue == row.NewValue && a.NewValue == row.OldValue, cancellationToken);
        }

        private async Task<string?> RetentionUndoRefusalAsync(AuditLogEntryEntity row, CancellationToken cancellationToken)
        {
            var old = Read<RetentionOld>(row.OldValue);
            var kept = Read<RetentionNew>(row.NewValue);
            if (old == null || kept == null) return "the journal row is not readable";
            var key = row.Id.ToString(CultureInfo.InvariantCulture);
            var undone = await _db.AuditLogEntries.AsNoTracking().AnyAsync(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.EntityId == row.EntityId
                && ((a.ChangeType == RetentionUndoChangeType && a.NewValue == key) || (a.ChangeType == RetentionPurgeChangeType && a.OldValue == key)), cancellationToken);
            if (undone) return "already undone or purged";
            var ids = old.Removed.Select(r => r.Id).ToList();
            var held = await _db.ScrapedDocuments.IgnoreQueryFilters().CountAsync(d => ids.Contains(d.Id) && d.IsDeleted, cancellationToken);
            return held == ids.Count ? null : "the held documents are gone (purged after the undo window)";
        }

        public async Task<List<SourceTakenModel>> TakenAsync(CancellationToken cancellationToken = default)
        {
            var sources = await _db.ScrapingSources.AsNoTracking()
                .Where(s => s.Kind == ScrapingSourceEntity.WebKind && s.PermissionRecordedAtUtc == null
                    && (s.RightsClass == SourceRightsRule.Forbidden || s.RightsClass == SourceRightsRule.PermissionNeeded))
                .OrderBy(s => s.Domain)
                .ToListAsync(cancellationToken);
            var web = await _db.ScrapingSources.AsNoTracking().Where(s => s.Kind == ScrapingSourceEntity.WebKind).ToListAsync(cancellationToken);
            var list = new List<SourceTakenModel>();
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                var host = SourceAdmissionPolicy.NormalizeDomain(source.Domain) ?? source.Domain;
                if (!hosts.Add(host)) continue;
                var recipes = SourceAdmissionService.RecipesFrom(_db.Recipes.AsNoTracking(), source.Domain);
                list.Add(new SourceTakenModel
                {
                    SourceId = source.Id,
                    Domain = source.Domain,
                    RightsClass = source.RightsClass,
                    RightsQuote = source.RightsQuote,
                    RightsQuoteUrl = source.RightsQuoteUrl,
                    Recipes = await recipes.CountAsync(cancellationToken),
                    RecipesShown = await recipes.CountAsync(r => r.SourceWithheldById == null, cancellationToken),
                    RecipesWithheld = source.RecipesWithheldAt != null,
                    Removable = RecipeRemovalService.RemovalClass(web.Where(s => (SourceAdmissionPolicy.NormalizeDomain(s.Domain) ?? s.Domain) == host)) != null,
                });
                var (retired, purged) = await RecipeRemovalService.FiguresAsync(_db, source.Domain, cancellationToken);
                list[^1].Retired = retired;
                list[^1].Purged = purged;
            }

            return list;
        }

        public async Task<SourceRightsStatusModel> StatusAsync(CancellationToken cancellationToken = default)
        {
            var now = Now();
            var sources = await _db.ScrapingSources.AsNoTracking().Where(s => s.Kind == ScrapingSourceEntity.WebKind).ToListAsync(cancellationToken);
            var status = new SourceRightsStatusModel
            {
                RuleVersion = SourceRightsRule.Version,
                TitleRuleVersion = RecipeTitleRule.Version,
                Enforced = _settings.Enforce,
                SourcesByClass = SourceRightsRule.Classes.ToDictionary(c => c, c => sources.Count(s => s.RightsClass == c)),
                SourcesUnclassed = sources.Count(s => s.RightsClass == null),
                SourcesStale = sources.Count(s => s.RightsClass != null && s.RightsRecordId == null && s.RightsRuleVersion != SourceRightsRule.Version),
                AiReserved = sources.Count(s => s.AiReserved),
                Permissions = sources.Count(s => s.PermissionRecordedAtUtc != null),
                FactsOnlyApproved = sources.Count(s => s.FactsOnlyApprovedAt != null),
                Fetchable = sources.Count(MayFetch),
                TakenFromBarredSources = 0,
            };

            var stamps = await _db.Recipes.AsNoTracking().Where(r => r.SourceRights != null).GroupBy(r => r.SourceRights!)
                .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
            status.RecipesByClass = stamps.ToDictionary(s => s.Key, s => s.Count);
            status.RecipesAiReserved = await _db.Recipes.AsNoTracking().CountAsync(r => r.SourceAiReserved, cancellationToken);
            status.FactsOnlyWithheld = await _db.Recipes.AsNoTracking().CountAsync(r => r.SourceRights == SourceRightsRule.FactsOnly && r.ProseWithheld, cancellationToken);
            status.FactsOnlyOwnMethod = await _db.Recipes.AsNoTracking().CountAsync(r => r.SourceRights == SourceRightsRule.FactsOnly && r.ProseLaneVersion != null && r.ProseAttempts == 0 && !r.ProseWithheld && !r.ContainsSourceProse, cancellationToken);
            status.RecipesWithCredit = await _db.Recipes.AsNoTracking().CountAsync(r => r.SourceCredit != null, cancellationToken);
            status.RetentionDue = await RetentionCandidates(now).CountAsync(cancellationToken);
            status.RetentionHeld = await _db.AuditLogEntries.AsNoTracking().CountAsync(a => a.EntityType == ProseRecheckService.RecipeEntityType && a.ChangeType == RetentionChangeType, cancellationToken)
                - await _db.AuditLogEntries.AsNoTracking().CountAsync(a => a.EntityType == ProseRecheckService.RecipeEntityType && (a.ChangeType == RetentionUndoChangeType || a.ChangeType == RetentionPurgeChangeType), cancellationToken);
            foreach (var taken in await TakenAsync(cancellationToken)) status.TakenFromBarredSources += taken.Recipes;
            var removal = await new RecipeRemovalService(_db, Microsoft.Extensions.Logging.Abstractions.NullLogger<RecipeRemovalService>.Instance).StatusAsync(cancellationToken);
            status.RecipesRetired = removal.Retired;
            status.RecipesPurged = removal.Purged;
            status.RemovalBySource = removal.BySource;
            status.RemovalByClass = removal.ByClass;
            var changes = await _db.AuditLogEntries.AsNoTracking()
                .Where(a => a.EntityType == SourceJournal.EntityType && (a.PropertyName == SourceJournal.RightsField || a.PropertyName == SourceJournal.AiReservedField))
                .Select(a => a.Timestamp).ToListAsync(cancellationToken);
            status.LastChangeUtc = changes.Count == 0 ? null : changes.Max();
            status.ChangesLast7d = changes.Count(t => t > now.AddDays(-7));
            var approved = sources.Where(s => s.Status == ScrapingSourceStatusEnum.Approved).ToList();
            status.ProseBySource = (await ProseFiguresAsync(_db, approved, cancellationToken)).Values
                .Where(f => f.Recipes > 0)
                .OrderByDescending(f => f.Withheld + f.WouldWithhold).ThenBy(f => f.Domain, StringComparer.Ordinal)
                .ToList();
            return status;
        }

        private async Task<ScrapingSourceModel> SourceModelAsync(ScrapingSourceEntity source)
        {
            var model = ScrapingSourceService.Map(source);
            if (source.LastCheckId is { } id && await _db.SourceChecks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id) is { } check)
                model.Check = SourceAdmissionService.MapCheck(check);
            return model;
        }

        internal static AuditLogEntryEntity RecipeEntry(long recipeId, string changeType, string property, string? oldValue, string? newValue, DateTime at, long by) => new()
        {
            EntityType = ProseRecheckService.RecipeEntityType,
            EntityId = recipeId,
            ChangeType = changeType,
            PropertyName = property,
            OldValue = Clip(oldValue, 4000),
            NewValue = Clip(newValue, 4000),
            Timestamp = at,
            ChangedByPersonId = by,
        };

        private static void Skip(SourceRecipeStepModel result, string reason)
        {
            result.Skipped++;
            result.SkippedByReason[reason] = result.SkippedByReason.GetValueOrDefault(reason) + 1;
        }

        private static void Trim(SourceRecipeStepModel result)
        {
            if (result.Changes.Count > 500) result.Changes = result.Changes.Take(500).ToList();
        }

        private static string? Host(string? url) => SourceAdmissionPolicy.NormalizeDomain(url);

        private static T? Read<T>(string? json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? Clip(string? value, int length) =>
            value == null || value.Length <= length ? value : value[..length];
    }
}
