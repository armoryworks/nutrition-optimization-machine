using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Nom.Data;
using Nom.Data.Recipe;
using Nom.Orch.Services;
using Nom.Orch.Services.Support;
using Nom.Orch.Settings;
using Nom.Orch.UtilityInterfaces;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// A refusal on a later check (a bot challenge or a refused page) never loosens or changes a class an earlier check or a
    /// hand record established from the site's own words; it is recorded beside the class (staging checkpoint 12, X13: the
    /// homepage of ambitiouskitchen challenged the terms-only check, which made it permission-needed instead of forbidden, and a
    /// challenged privacy page made 101cookbooks permission-needed instead of facts-only).
    /// </summary>
    public class SourceRightsRefusalTests
    {
        private static readonly DateTime T0 = new(2026, 11, 30, 5, 0, 0, DateTimeKind.Utc);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private static ApplicationDbContext NewContext() =>
            new(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options);

        private static ScraperSourceCheckReport HomepageChallenged(string host)
        {
            var report = SourceRightsServiceTests.FactsOnlyReport(host);
            report.Mode = SourceRightsRule.TermsOnlyMode;
            report.Access!.HomepageOutcome = "Blocked";
            report.Access.HomepageStatus = 403;
            report.Access.BotChallengePages.Add(report.Access.HomepageUrl!);
            return report;
        }

        private static ScraperSourceCheckReport PrivacyChallenged(string host)
        {
            var report = SourceRightsServiceTests.FactsOnlyReport(host);
            report.Mode = SourceRightsRule.TermsOnlyMode;
            report.Access!.BotChallengePages.Add($"https://{host}/privacy.html");
            return report;
        }

        [Fact]
        public void A_refusal_is_marked_and_named_apart_from_the_sites_own_words()
        {
            var challenged = SourceRightsRule.Derive(HomepageChallenged("www.ambitiouskitchen.com"));
            (challenged.Class, challenged.Refused, challenged.Refusal).Should().Be((SourceRightsRule.PermissionNeeded, true, "the homepage answered a bot challenge (HTTP 403)"));

            var robots = SourceRightsServiceTests.FactsOnlyReport("example.com");
            robots.Robots!.NomBot!.DisallowsEverything = true;
            var words = SourceRightsRule.Derive(robots);
            (words.Class, words.Refused, words.Refusal).Should().Be((SourceRightsRule.PermissionNeeded, false, (string?)null), "robots.txt disallowing NomBot is the site's own rule, not a refusal of the day");
        }

        [Theory]
        [InlineData(SourceRightsRule.Forbidden)]
        [InlineData(SourceRightsRule.FactsOnly)]
        [InlineData(SourceRightsRule.Clear)]
        public void A_refusal_never_changes_a_class_the_sites_own_words_gave(string held)
        {
            foreach (var report in new[] { HomepageChallenged("example.com"), PrivacyChallenged("example.com") })
            {
                var verdict = SourceRightsRule.Derive(report, held, "https://example.com/privacy-policy/");
                verdict.Class.Should().BeNull("the held class stands");
                verdict.Refusal.Should().NotBeNull();
                verdict.RefusalUrl.Should().NotBeNull();
            }
        }

        public static IEnumerable<object[]> Unanswered()
        {
            yield return new object[] { "robots.txt unreachable", (Action<ScraperSourceCheckReport>)(r => r.Robots!.Status = "unreachable") };
            yield return new object[] { "homepage failed", (Action<ScraperSourceCheckReport>)(r => { r.Access!.HomepageOutcome = "Failed"; r.Access.HomepageStatus = null; }) };
            yield return new object[] { "homepage 503", (Action<ScraperSourceCheckReport>)(r => { r.Access!.HomepageOutcome = "HttpError"; r.Access.HomepageStatus = 503; }) };
            yield return new object[] { "homepage over budget", (Action<ScraperSourceCheckReport>)(r => r.Access!.HomepageOutcome = "OverBudget") };
            yield return new object[] { "terms page failed", (Action<ScraperSourceCheckReport>)(r => r.Terms!.Pages.Add(new ScraperCheckTermsPage { Url = "https://example.com/terms", Outcome = "failed" })) };
            yield return new object[] { "terms page 502", (Action<ScraperSourceCheckReport>)(r => r.Terms!.Pages.Add(new ScraperCheckTermsPage { Url = "https://example.com/terms", Outcome = "failed", HttpStatus = 502 })) };
            yield return new object[] { "terms page over budget", (Action<ScraperSourceCheckReport>)(r => r.Terms!.Pages.Add(new ScraperCheckTermsPage { Url = "https://example.com/terms", Outcome = "over-budget" })) };
        }

        [Theory]
        [MemberData(nameof(Unanswered))]
        public void A_site_that_did_not_answer_that_day_never_changes_a_class_its_own_words_gave(string what, Action<ScraperSourceCheckReport> fail)
        {
            var report = SourceRightsServiceTests.FactsOnlyReport("example.com");
            report.Terms ??= new ScraperCheckTerms();
            fail(report);

            var alone = SourceRightsRule.Derive(report);
            (alone.Class, alone.Refused).Should().Be((SourceRightsRule.PermissionNeeded, true), what);
            alone.Refusal.Should().NotBeNullOrEmpty(what);
            foreach (var held in new[] { SourceRightsRule.Forbidden, SourceRightsRule.FactsOnly, SourceRightsRule.Clear })
                SourceRightsRule.Derive(report, held, null).Class.Should().BeNull($"{what}: the held {held} class stands");
        }

        [Theory]
        [InlineData("robots-disallowed", null)]
        [InlineData("off-domain", null)]
        [InlineData("redirected-off-domain", null)]
        [InlineData("not-read", null)]
        [InlineData("failed", 404)]
        public void A_terms_page_the_site_answered_but_that_was_not_read_is_no_failure_of_the_day(string outcome, int? status)
        {
            var report = SourceRightsServiceTests.FactsOnlyReport("example.com");
            report.Terms ??= new ScraperCheckTerms();
            report.Terms.Pages.Add(new ScraperCheckTermsPage { Url = "https://example.com/terms", Outcome = outcome, HttpStatus = status });

            var verdict = SourceRightsRule.Derive(report);
            (verdict.Class, verdict.Refused).Should().Be((SourceRightsRule.PermissionNeeded, false));
        }

        [Fact]
        public void A_refusal_confirms_permission_needed_and_with_no_class_and_no_earlier_reading_gives_it()
        {
            SourceRightsRule.Derive(PrivacyChallenged("example.com"), SourceRightsRule.PermissionNeeded, null).Class.Should().Be(SourceRightsRule.PermissionNeeded);
            SourceRightsRule.Derive(PrivacyChallenged("example.com"), null, null).Class.Should().Be(SourceRightsRule.PermissionNeeded);
        }

        [Fact]
        public void With_no_class_a_refusal_takes_the_class_an_earlier_check_read_in_the_sites_own_words()
        {
            var earlier = SourceRightsRule.Derive(SourceRightsServiceTests.ForbiddenReport("www.ambitiouskitchen.com"));
            var verdict = SourceRightsRule.Derive(HomepageChallenged("www.ambitiouskitchen.com"), null, null, null, earlier);

            (verdict.Class, verdict.Quote, verdict.Refused).Should().Be((SourceRightsRule.Forbidden, earlier.Quote, true));
            verdict.Refusal.Should().Be("the homepage answered a bot challenge (HTTP 403)");
            verdict.TermsOnly.Should().BeTrue();
        }

        private static async Task<SourceCheckEntity> CheckAsync(ApplicationDbContext db, ScrapingSourceEntity source, ScraperSourceCheckReport report, DateTime at)
        {
            var check = new SourceCheckEntity
            {
                Domain = source.Domain, Purpose = "recheck", ScrapingSourceId = source.Id, Status = SourceCheckEntity.Completed, StartedUtc = at, FinishedUtc = at,
                RuleVersion = report.RuleVersion, Verdict = SourceAdmissionPolicy.NotClear, Conclusive = true, ReportJson = JsonSerializer.Serialize(report, Json),
            };
            db.SourceChecks.Add(check);
            await db.SaveChangesAsync();
            source.LastCheckId = check.Id;
            await db.SaveChangesAsync();
            return check;
        }

        private static SourceRightsService Rights(ApplicationDbContext db, DateTime now) =>
            new(db, Options.Create(new SourceRightsSettings { Enforce = true }), NullLogger<SourceRightsService>.Instance) { Now = () => now };

        [Fact]
        public async Task A_later_challenge_is_recorded_beside_the_class_and_a_clean_check_clears_it()
        {
            await using var db = NewContext();
            var source = new ScrapingSourceEntity { Domain = "www.101cookbooks.com", Status = ScrapingSourceStatusEnum.Approved, Kind = ScrapingSourceEntity.WebKind, CreatedDate = T0 };
            db.ScrapingSources.Add(source);
            await db.SaveChangesAsync();
            await CheckAsync(db, source, SourceRightsServiceTests.FactsOnlyReport("www.101cookbooks.com"), T0.AddDays(-7));
            await Rights(db, T0.AddDays(-7)).DeriveAsync(apply: true);
            source.RightsClass.Should().Be(SourceRightsRule.FactsOnly);

            var challenged = await CheckAsync(db, source, PrivacyChallenged("www.101cookbooks.com"), T0);
            var run = await Rights(db, T0).DeriveAsync(apply: true);

            source.RightsClass.Should().Be(SourceRightsRule.FactsOnly, "staging checkpoint 12, X13: a challenged privacy page does not make the source permission-needed");
            (source.RightsRefusal, source.RightsRefusalUrl, source.RightsRefusalCheckId, source.RightsRefusalAtUtc)
                .Should().Be(("https://www.101cookbooks.com/privacy.html answered a bot challenge", "https://www.101cookbooks.com/privacy.html", challenged.Id, T0));
            run.Results.Single().Changed.Should().BeFalse("neither the class nor the AI flag changed");
            var entry = await db.AuditLogEntries.Where(a => a.EntityId == source.Id && a.ChangeType == SourceJournal.Rights).OrderBy(a => a.Id).LastAsync();
            entry.NewValue.Should().Contain("bot challenge", "the refusal is journaled with the class");

            await CheckAsync(db, source, SourceRightsServiceTests.FactsOnlyReport("www.101cookbooks.com"), T0.AddDays(7));
            await Rights(db, T0.AddDays(7)).DeriveAsync(apply: true);
            (source.RightsClass, source.RightsRefusal).Should().Be((SourceRightsRule.FactsOnly, (string?)null), "a check the site answered clears the refusal");
        }

        [Fact]
        public async Task An_unclassed_source_takes_the_class_its_earlier_check_read_when_the_new_one_is_challenged()
        {
            await using var db = NewContext();
            var source = new ScrapingSourceEntity { Domain = "www.ambitiouskitchen.com", Status = ScrapingSourceStatusEnum.Approved, Kind = ScrapingSourceEntity.WebKind, CreatedDate = T0 };
            db.ScrapingSources.Add(source);
            await db.SaveChangesAsync();
            await CheckAsync(db, source, SourceRightsServiceTests.ForbiddenReport("www.ambitiouskitchen.com"), T0.AddDays(-9));
            await CheckAsync(db, source, HomepageChallenged("www.ambitiouskitchen.com"), T0);

            await Rights(db, T0).DeriveAsync(apply: true);

            source.RightsClass.Should().Be(SourceRightsRule.Forbidden, "the earlier check read the site's own words; the challenge of the day does not change them");
            source.RightsQuote.Should().Be("You agree not to use any robot or spider to access this site.");
            source.RightsRefusal.Should().Be("the homepage answered a bot challenge (HTTP 403)");
        }

        [Fact]
        public async Task A_refusal_is_recorded_beside_a_class_recorded_by_hand_and_changes_nothing_else()
        {
            await using var db = NewContext();
            var source = new ScrapingSourceEntity
            {
                Domain = "www.101cookbooks.com", Status = ScrapingSourceStatusEnum.Approved, Kind = ScrapingSourceEntity.WebKind, CreatedDate = T0,
                RightsClass = SourceRightsRule.PermissionNeeded, RightsQuote = "/privacy.html refused my fetch (403 challenge)", RightsRecordId = 5,
            };
            db.ScrapingSources.Add(source);
            await db.SaveChangesAsync();
            await CheckAsync(db, source, PrivacyChallenged("www.101cookbooks.com"), T0);

            await Rights(db, T0).DeriveAsync(apply: true);

            (source.RightsClass, source.RightsQuote, source.RightsRecordId).Should().Be((SourceRightsRule.PermissionNeeded, "/privacy.html refused my fetch (403 challenge)", 5L));
            source.RightsRefusal.Should().Be("https://www.101cookbooks.com/privacy.html answered a bot challenge");
        }
    }
}
