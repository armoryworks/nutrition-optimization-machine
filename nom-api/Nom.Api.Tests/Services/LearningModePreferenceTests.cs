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
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Person;
using Nom.Orch.Services;
using Xunit;

namespace Nom.Api.Tests.Services
{
    /// <summary>
    /// The learning-mode preference lives with the profile attributes like the unit system: a profile
    /// save that leaves it out (onboarding, household member edits, the profile form) keeps it, and a
    /// save that names it replaces it.
    /// </summary>
    public class LearningModePreferenceTests
    {
        private static (ApplicationDbContext Db, PersonOrchestrationService Svc) Setup()
        {
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
            var svc = new PersonOrchestrationService(db, Mock.Of<IHttpContextAccessor>(), Mock.Of<ICurrentUserService>(),
                Mock.Of<IPrivacyOrchestrationService>(), Mock.Of<IHouseholdOrchestrationService>(), NullLogger<PersonOrchestrationService>.Instance);
            return (db, svc);
        }

        private static async Task<long> PersonWithPreferencesAsync(ApplicationDbContext db)
        {
            var person = new PersonEntity { Name = "Rivera" };
            db.Persons.Add(person);
            await db.SaveChangesAsync();
            db.PersonAttributes.AddRange(
                new PersonAttributeEntity { PersonId = person.Id, AttributeTypeId = PersonOrchestrationService.LearningModeAttributeType, Value = "on" },
                new PersonAttributeEntity { PersonId = person.Id, AttributeTypeId = PersonOrchestrationService.UnitSystemAttributeType, Value = "imperial" },
                new PersonAttributeEntity { PersonId = person.Id, AttributeTypeId = 11070, Value = "170" });
            await db.SaveChangesAsync();
            return person.Id;
        }

        private static async Task<List<(long, string?)>> AttributesAsync(ApplicationDbContext db, long id) =>
            (await db.PersonAttributes.Where(a => a.PersonId == id).ToListAsync())
                .Select(a => (a.AttributeTypeId, a.Value)).ToList();

        [Fact]
        public async Task A_profile_save_without_learning_mode_keeps_it()
        {
            var (db, svc) = Setup();
            var id = await PersonWithPreferencesAsync(db);

            await svc.SaveProfileAsync(id, new SaveProfileRequest
            {
                Name = "Rivera",
                Attributes = new List<PersonAttributeRequest> { new() { AttributeTypeRefId = 11070, Value = "172" } },
            });

            (await AttributesAsync(db, id)).Should().BeEquivalentTo(new (long, string?)[]
            {
                (PersonOrchestrationService.LearningModeAttributeType, "on"),
                (PersonOrchestrationService.UnitSystemAttributeType, "imperial"),
                (11070L, "172"),
            });
        }

        [Fact]
        public async Task A_profile_save_that_names_the_unit_system_keeps_learning_mode()
        {
            var (db, svc) = Setup();
            var id = await PersonWithPreferencesAsync(db);

            await svc.SaveProfileAsync(id, new SaveProfileRequest
            {
                Name = "Rivera",
                Attributes = new List<PersonAttributeRequest> { new() { AttributeTypeRefId = PersonOrchestrationService.UnitSystemAttributeType, Value = "metric" } },
            });

            (await AttributesAsync(db, id)).Should().BeEquivalentTo(new (long, string?)[]
            {
                (PersonOrchestrationService.LearningModeAttributeType, "on"),
                (PersonOrchestrationService.UnitSystemAttributeType, "metric"),
            });
        }

        [Fact]
        public async Task A_profile_save_with_learning_mode_replaces_it_and_still_keeps_the_unit_system()
        {
            var (db, svc) = Setup();
            var id = await PersonWithPreferencesAsync(db);

            await svc.SaveProfileAsync(id, new SaveProfileRequest
            {
                Name = "Rivera",
                Attributes = new List<PersonAttributeRequest> { new() { AttributeTypeRefId = PersonOrchestrationService.LearningModeAttributeType, Value = "off" } },
            });

            (await AttributesAsync(db, id)).Should().BeEquivalentTo(new (long, string?)[]
            {
                (PersonOrchestrationService.LearningModeAttributeType, "off"),
                (PersonOrchestrationService.UnitSystemAttributeType, "imperial"),
            });
        }
    }
}
