using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Nom.Data;
using Nom.Data.Platform;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Platform;
using Nom.Orch.Services.Support;

namespace Nom.Orch.Services
{
    public class PlatformFeatureService : IPlatformFeatureService
    {
        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

        private static readonly Dictionary<string, (string Label, string Description)> KnownFeatures = AiPauseSwitches(new()
        {
            [IPlatformFeatureService.Keys.Brigade] = (
                "Brigade",
                "The Brigade provider platform: nutritionists, coaches and clinics enrol client households and "
                + "manage their programs from the Brigade console. Turning it off makes the Brigade console "
                + "and API refuse every provider (platform admins can still sign in), and NOM stops reporting "
                + "provider management on client households, so clients see their household as self-managed. "
                + "Nothing is deleted: enrollments and provider setup stay in place and are served again when it is turned back on."),
            [IPlatformFeatureService.Keys.AutoApprovePause] = (
                "Pause recipe auto-approval",
                "Holds the deterministic job that approves recipes whose lines all meet the auto-approval rules; a batch already running keeps none of its approvals. "
                + "Turn it on before a data window (line repairs, relinks, compound splits) and off once no change in the window will be undone: "
                + "an undo puts lines back but leaves a recipe approved meanwhile approved. The job resumes where it left off (from the first recipe if the API restarted meanwhile). "
                + "It is not a model lane, so the AI pause switches do not hold it."),
            [IPlatformFeatureService.Keys.ProseRecheckPause] = (
                "Pause prose re-check",
                "Holds the job that re-checks the shown prose of scraped recipes against their source and withholds what fails "
                + "(the recipe stays listed and usable; its method is replaced by key facts and the source link); a run already going keeps none of the batch it is about to save. "
                + "Turn it on, and wait for the paused log line, before releasing withheld recipes with the re-check undo, or the next run withholds them again. "
                + "It is not a model lane, so the AI pause switches do not hold it."),
            [IPlatformFeatureService.Keys.DietSecondReaderGate] = (
                "Diet gate: second reader",
                "Off by default. While on, a recipe is shown to a household with a severe restriction the second diet reader reads (Celiac Disease, Sulfite Sensitivity and the "
                + "allergies) only when the rules find it clear and both stored second readings call it clearly free; until then it is held as not yet read. "
                + "Turning it on or off makes the diet check decide every recipe again in its next cycle. Proven for the severe types that are not allergies by sampling, to at most 1 recipe in 1,000."),
            [IPlatformFeatureService.Keys.DietAllergyTier] = (
                "Diet gate: allergy tier",
                "Off by default. While on, a recipe is shown to a household with a severe allergy only when the rules find it clear, every ingredient line is a checked catalog food whose "
                + "contents are known, the recipe is complete, both second readings call it clearly free and a third reader has read it and calls it clear; each missing condition holds it "
                + "with its own reason. Far fewer recipes are shown, and none for an allergy before the third readings are imported. It never holds a recipe from approval. "
                + "Turning it on or off makes the diet check decide every recipe again in its next cycle."),
        });

        private static Dictionary<string, (string Label, string Description)> AiPauseSwitches(Dictionary<string, (string Label, string Description)> features)
        {
            features[AiLanes.PauseAllKey] = (
                "Pause all AI lanes",
                "Stops every background model lane in the API (link picker and verifier, recipe repair, line classification, "
                + "prose rewrite, dish grouping, tool tagging, recipe rebuild) within about 30 seconds. A lane finishes the item in hand and then waits; "
                + "nothing is lost, and it picks up where it left off when this is turned off. Image finding outside the API is not affected.");
            foreach (var (lane, label) in AiLanes.All)
            {
                features[AiLanes.PauseKey(lane)] = (
                    "Pause AI lane: " + label,
                    $"Stops the {label} lane within about 30 seconds without a deploy. It resumes where it left off when this is turned off.");
            }
            return features;
        }

        private readonly ApplicationDbContext _db;
        private readonly IMemoryCache _cache;
        private readonly ILogger<PlatformFeatureService> _logger;

        public PlatformFeatureService(
            ApplicationDbContext db,
            IMemoryCache cache,
            ILogger<PlatformFeatureService> logger)
        {
            _db = db;
            _cache = cache;
            _logger = logger;
        }

        private static string CacheKey(string key) => $"platform-feature:{key.ToLowerInvariant()}";

        public async Task<bool> IsEnabledAsync(string key)
        {
            var cacheKey = CacheKey(key);
            if (_cache.TryGetValue<bool>(cacheKey, out var cached))
            {
                return cached;
            }

            // Unknown keys are OFF: a feature must be switched on deliberately,
            // and a missing row must never mean "enabled".
            var enabled = await _db.PlatformFeatures
                .AsNoTracking()
                .Where(f => f.Key == key && !f.IsDeleted)
                .Select(f => f.IsEnabled)
                .FirstOrDefaultAsync();

            _cache.Set(cacheKey, enabled, CacheFor);
            return enabled;
        }

        public async Task<List<PlatformFeatureModel>> ListAsync()
        {
            var features = await _db.PlatformFeatures
                .AsNoTracking()
                .Where(f => !f.IsDeleted)
                .OrderBy(f => f.Key)
                .ToListAsync();

            var names = await PersonNamesAsync(features);
            var listed = features.Select(f => Map(f, names)).ToList();
            listed.AddRange(KnownFeatures.Keys
                .Where(k => features.All(f => f.Key != k))
                .OrderBy(k => k)
                .Select(k => new PlatformFeatureModel
                {
                    Key = k,
                    Label = KnownFeatures[k].Label,
                    IsEnabled = false,
                    Description = KnownFeatures[k].Description,
                }));
            return listed;
        }

        public async Task<PlatformFeatureModel> SetAsync(string key, bool isEnabled, long adminPersonId)
        {
            var normalized = key.Trim().ToLowerInvariant();
            var feature = await _db.PlatformFeatures.FirstOrDefaultAsync(f => f.Key == normalized && !f.IsDeleted);

            if (feature == null)
            {
                feature = new PlatformFeatureEntity
                {
                    Key = normalized,
                    IsEnabled = isEnabled,
                    CreatedDate = DateTime.UtcNow,
                    CreatedByPersonId = adminPersonId,
                };
                _db.PlatformFeatures.Add(feature);
            }
            else
            {
                feature.IsEnabled = isEnabled;
                feature.LastModifiedDate = DateTime.UtcNow;
                feature.LastModifiedByPersonId = adminPersonId;
            }

            await _db.SaveChangesAsync();

            // A toggle must take effect now, not in 30 seconds.
            _cache.Remove(CacheKey(normalized));

            _logger.LogInformation("Platform feature {Key} set to {State} by person {PersonId}",
                normalized, isEnabled ? "ON" : "OFF", adminPersonId);

            return Map(feature, await PersonNamesAsync(new[] { feature }));
        }

        private async Task<Dictionary<long, string>> PersonNamesAsync(IEnumerable<PlatformFeatureEntity> features)
        {
            var ids = features
                .SelectMany(f => new[] { f.CreatedByPersonId, f.LastModifiedByPersonId })
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            if (ids.Count == 0)
            {
                return new Dictionary<long, string>();
            }

            return await _db.Persons
                .AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name);
        }

        private static PlatformFeatureModel Map(PlatformFeatureEntity f, IReadOnlyDictionary<long, string> names)
        {
            KnownFeatures.TryGetValue(f.Key, out var known);
            return new PlatformFeatureModel
            {
                Key = f.Key,
                Label = known.Label,
                IsEnabled = f.IsEnabled,
                Description = string.IsNullOrWhiteSpace(f.Description) ? known.Description : f.Description,
                CreatedDate = f.CreatedDate,
                CreatedByName = NameOf(f.CreatedByPersonId, names),
                LastModifiedDate = f.LastModifiedDate,
                LastModifiedByName = NameOf(f.LastModifiedByPersonId, names),
            };
        }

        private static string? NameOf(long? personId, IReadOnlyDictionary<long, string> names) =>
            personId.HasValue && names.TryGetValue(personId.Value, out var name) ? name : null;
    }
}
