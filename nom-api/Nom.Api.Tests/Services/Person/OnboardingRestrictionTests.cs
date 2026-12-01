using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Nom.Data;
using Nom.Data.Person;
using Nom.Data.Plan;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Person;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services.Person
{
    /// <summary>
    /// Restrictions saved on the Dietary step must survive finishing onboarding in a later session (UA-065).
    /// </summary>
    public class OnboardingRestrictionTests
    {
        private static ApplicationDbContext NewContext()
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
                .Options;
            return new ApplicationDbContext(options);
        }

        private static PersonOrchestrationService NewService(ApplicationDbContext context) =>
            new(
                context,
                Mock.Of<IHttpContextAccessor>(),
                Mock.Of<ICurrentUserService>(),
                Mock.Of<IPrivacyOrchestrationService>(),
                Mock.Of<IHouseholdOrchestrationService>(),
                NullLogger<PersonOrchestrationService>.Instance);

        private static async Task<long> SeedPersonAsync(ApplicationDbContext context, params RestrictionEntity[] restrictions)
        {
            var person = new PersonEntity { Name = "Resumer", CreatedDate = DateTime.UtcNow };
            context.Persons.Add(person);
            await context.SaveChangesAsync();
            foreach (var r in restrictions)
            {
                r.PersonId = person.Id;
                context.Restrictions.Add(r);
            }
            await context.SaveChangesAsync();
            return person.Id;
        }

        private static OnboardingCompleteRequest RequestFor(long personId, List<RestrictionRequest> restrictions) => new()
        {
            PersonId = personId,
            PersonDetails = new PersonDetailsRequest { Id = personId, Name = "Resumer" },
            Attributes = new List<PersonAttributeRequest>(),
            Restrictions = restrictions,
        };

        [Fact]
        public async Task Complete_WithResumedRestrictions_KeepsThemInForce()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context,
                new RestrictionEntity { Name = "Celiac Disease", RestrictionTypeId = 1, CreatedDate = DateTime.UtcNow },
                new RestrictionEntity { Name = "Type 2 Diabetes", RestrictionTypeId = 1, CreatedDate = DateTime.UtcNow });
            var service = NewService(context);

            var state = await service.GetOnboardingStateAsync(personId);
            await service.CompleteOnboardingAsync(RequestFor(personId, state.Restrictions));

            context.Restrictions.Where(r => r.PersonId == personId && !r.IsDeleted).Select(r => r.Name)
                .Should().BeEquivalentTo("Celiac Disease", "Type 2 Diabetes");
        }

        [Fact]
        public async Task Complete_InOneSession_KeepsSavedRestrictionsWithoutPlanWideCopies()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context,
                new RestrictionEntity { Name = "Celiac Disease", RestrictionTypeId = 1, CreatedDate = DateTime.UtcNow });
            var service = NewService(context);

            await service.CompleteOnboardingAsync(RequestFor(personId, new List<RestrictionRequest>
            {
                new() { Name = "Celiac Disease", RestrictionTypeId = 1, AppliesToEntirePlan = true },
            }));

            context.Restrictions.Where(r => !r.IsDeleted)
                .Select(r => new { r.Name, r.PersonId })
                .Should().ContainSingle()
                .Which.PersonId.Should().Be(personId);
        }

        [Fact]
        public async Task Complete_KeepsLockedPersonLevelRestriction_WithoutDuplicating()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context,
                new RestrictionEntity { Name = "Peanut Allergy", RestrictionTypeId = 1, Locked = true, CreatedDate = DateTime.UtcNow });
            var service = NewService(context);

            var state = await service.GetOnboardingStateAsync(personId);
            await service.CompleteOnboardingAsync(RequestFor(personId, state.Restrictions));

            context.Restrictions.Where(r => r.Name == "Peanut Allergy").Should().ContainSingle()
                .Which.Locked.Should().BeTrue();
        }

        [Theory]
        [InlineData(1)]
        [InlineData(4)]
        [InlineData(5)]
        public async Task SaveRestrictions_StoresTheSeverityTheRequestNames(int severity)
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context);
            var service = NewService(context);

            await service.SaveRestrictionsAsync(personId, new List<RestrictionRequest> { new() { Name = "Vegan", RestrictionTypeId = 1, Severity = severity } });

            context.Restrictions.Should().ContainSingle(r => r.PersonId == personId)
                .Which.Severity.Should().Be(severity, "staging checkpoint 13, Y6: a body with severity 4 or 5 was stored at 3");
            (await service.GetOnboardingStateAsync(personId)).Restrictions.Should().ContainSingle().Which.Severity.Should().Be(severity);
        }

        [Fact]
        public async Task SaveRestrictions_WithNoSeverity_KeepsTheDefault()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context);
            var service = NewService(context);

            await service.SaveRestrictionsAsync(personId, new List<RestrictionRequest> { new() { Name = "Vegan", RestrictionTypeId = 1 } });

            context.Restrictions.Should().ContainSingle(r => r.PersonId == personId).Which.Severity.Should().Be(new RestrictionEntity().Severity);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(6)]
        [InlineData(-1)]
        public async Task SaveRestrictions_RefusesASeverityOutsideTheRange_AndKeepsWhatWasStored(int severity)
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context,
                new RestrictionEntity { Name = "Celiac Disease", RestrictionTypeId = 1, Severity = 4, CreatedDate = DateTime.UtcNow });
            var service = NewService(context);

            var save = () => service.SaveRestrictionsAsync(personId, new List<RestrictionRequest> { new() { Name = "Vegan", RestrictionTypeId = 1, Severity = severity } });

            await save.Should().ThrowAsync<ArgumentOutOfRangeException>();
            context.Restrictions.Where(r => !r.IsDeleted).Select(r => new { r.Name, r.Severity }).Should().ContainSingle()
                .Which.Should().BeEquivalentTo(new { Name = "Celiac Disease", Severity = (int?)4 });
            var request = new RestrictionRequest { Name = "Vegan", RestrictionTypeId = 1, Severity = severity };
            System.ComponentModel.DataAnnotations.Validator.TryValidateObject(request, new System.ComponentModel.DataAnnotations.ValidationContext(request), null, validateAllProperties: true)
                .Should().BeFalse("the API refuses the body before the service is called");
        }

        [Fact]
        public async Task Complete_StoresTheSeverityOfEachRestriction_AndRefusesOneOutOfRange()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context);
            var service = NewService(context);

            var refused = () => service.CompleteOnboardingAsync(RequestFor(personId, new List<RestrictionRequest> { new() { Name = "Vegan", RestrictionTypeId = 1, Severity = 9 } }));
            await refused.Should().ThrowAsync<ArgumentOutOfRangeException>();

            await service.SaveRestrictionsAsync(personId, new List<RestrictionRequest> { new() { Name = "Celiac Disease", RestrictionTypeId = 1, Severity = 5 } });
            var state = await service.GetOnboardingStateAsync(personId);
            await service.CompleteOnboardingAsync(RequestFor(personId, state.Restrictions));

            context.Restrictions.Where(r => !r.IsDeleted && r.Name == "Celiac Disease").Should().ContainSingle().Which.Severity.Should().Be(5);
        }

        [Fact]
        public async Task SaveRestrictions_WithNoSeverity_KeepsTheSeverityStoredForTheSameRestriction()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context);
            var service = NewService(context);

            await service.SaveRestrictionsAsync(personId, new List<RestrictionRequest> { new() { Name = "Celiac Disease", RestrictionTypeId = 1, Severity = 5 } });
            await service.SaveRestrictionsAsync(personId, new List<RestrictionRequest>
            {
                new() { Name = "celiac disease", RestrictionTypeId = 1 },
                new() { Name = "Vegan", RestrictionTypeId = 2 },
            });

            context.Restrictions.Where(r => !r.IsDeleted && r.PersonId == personId).Select(r => new { r.Name, r.Severity })
                .Should().BeEquivalentTo(new[]
                {
                    new { Name = "celiac disease", Severity = (int?)5 },
                    new { Name = "Vegan", Severity = new RestrictionEntity().Severity },
                }, "the Restrictions page sends no severity, so adding Vegan must not lower a severe Celiac to the default (review ADW-2)");
        }

        [Fact]
        public async Task Complete_StoresTheSeverityOfThePlanRestrictionsItCreates()
        {
            using var context = NewContext();
            var personId = await SeedPersonAsync(context);
            var service = NewService(context);

            await service.CompleteOnboardingAsync(RequestFor(personId, new List<RestrictionRequest>
            {
                new() { Name = "Celiac Disease", RestrictionTypeId = 1, Severity = 5, AppliesToEntirePlan = true },
                new() { Name = "Sesame Allergy", RestrictionTypeId = 2, Severity = 4, AffectedPersonIds = new List<long> { personId } },
                new() { Name = "Vegan", RestrictionTypeId = 3, AppliesToEntirePlan = true },
            }));

            context.Restrictions.Where(r => !r.IsDeleted && r.PlanId != null).Select(r => new { r.Name, r.PersonId, r.Severity })
                .Should().BeEquivalentTo(new[]
                {
                    new { Name = "Celiac Disease", PersonId = (long?)null, Severity = (int?)5 },
                    new { Name = "Sesame Allergy", PersonId = (long?)personId, Severity = (int?)4 },
                    new { Name = "Vegan", PersonId = (long?)null, Severity = new RestrictionEntity().Severity },
                }, "review ADW-4: the plan-wide and per-person rows onboarding writes keep the severity the request names");
        }
    }
}
