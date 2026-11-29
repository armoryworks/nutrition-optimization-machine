using System.Collections.Generic;
using System.Threading.Tasks;
using Nom.Orch.Models.Platform;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// Platform-wide feature switches, controlled by an operator from the admin
    /// UI. Reads are cached briefly because they sit on request paths; a write
    /// invalidates the cache so a toggle takes effect immediately.
    /// </summary>
    public interface IPlatformFeatureService
    {
        /// <summary>Well-known keys, so callers never hand-write the strings.</summary>
        public static class Keys
        {
            /// <summary>The Brigade provider platform (console, enrollment, provider policy).</summary>
            public const string Brigade = "brigade";

            /// <summary>Holds the deterministic recipe auto-approval job, for a data window whose changes may still be undone.</summary>
            public const string AutoApprovePause = "pause-auto-approve";

            /// <summary>Holds the weekly prose re-check job, which withholds the prose of shown recipes that fail the prose check.</summary>
            public const string ProseRecheckPause = "pause-prose-recheck";

            /// <summary>Off by default: while on, the stored diet gate shows a recipe to a severe type of the second reader only when the rules find it clear and both stored readings of the reader's pair call it clearly free.</summary>
            public const string DietSecondReaderGate = Nom.Orch.Services.Support.DietSecondGate.FeatureKey;

            /// <summary>Off by default: while on, the stored diet gate shows a recipe to a severe allergy type only when the rules find it clear, every line is a known catalog food, the recipe is complete, both second readings and a current third reading call it clearly free.</summary>
            public const string DietAllergyTier = Nom.Orch.Services.Support.DietAllergyTier.FeatureKey;
        }

        Task<bool> IsEnabledAsync(string key);

        Task<List<PlatformFeatureModel>> ListAsync();

        /// <summary>Creates the feature if it is not yet known. Returns the new state.</summary>
        Task<PlatformFeatureModel> SetAsync(string key, bool isEnabled, long adminPersonId);
    }
}
