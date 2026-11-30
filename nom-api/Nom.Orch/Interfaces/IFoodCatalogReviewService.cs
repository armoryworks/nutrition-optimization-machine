using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Nom.Orch.Models.Curation;

namespace Nom.Orch.Interfaces
{
    /// <summary>
    /// Admin review of the imported food catalog, and the proposal pipeline that automated
    /// reviewers feed. Proposals are never applied automatically — an admin approves them.
    /// </summary>
    public interface IFoodCatalogReviewService
    {
        /// <param name="source">FdcDataType filter ("foundation_food", "branded_food", "authored").</param>
        /// <param name="status">Curation status id filter (e.g. pending).</param>
        /// <param name="foodGroupId">Food-group filter; use 0 for "unclassified".</param>
        /// <param name="search">Name contains.</param>
        Task<FoodCatalogPageModel> GetPageAsync(
            string? source, long? status, long? foodGroupId, string? search, int page, int pageSize);

        Task<FoodCatalogItemModel?> UpdateAsync(long id, FoodCatalogUpdateModel model);

        /// <summary>
        /// Bulk promote reviewed rows to Curated so meal planning can use them; rows already in that status
        /// are left untouched and counted separately. Every change is journaled in the audit log (change type
        /// CurationStatusSet, old and new status, by <paramref name="personId"/>), so a bulk action can be reversed.
        /// </summary>
        Task<(int Updated, int Unchanged)> SetCurationStatusAsync(IEnumerable<long> ingredientIds, long curationStatusId, long personId = Nom.Data.SystemConstants.SystemPersonId);

        /// <summary>Exports the catalog as CSV for an external reviewer to read.</summary>
        Task<string> ExportCsvAsync(string? source, long? status, long? foodGroupId, string? search, int limit);

        /// <summary>
        /// Ingests a proposal CSV. Rows that violate <see cref="Nom.Data.Nutrition.ProposalPolicy"/>
        /// (e.g. a model reviewer proposing a nutrient value) are rejected with a reason.
        /// </summary>
        Task<FoodProposalIngestResult> IngestProposalsCsvAsync(string csv, string batch);

        Task<List<FoodProposalModel>> GetProposalsAsync(string? batch, string? status, int limit);

        /// <summary>Pending USDA link proposals grouped by the food they point at, most recipe lines first (then most proposals, then the target's id), a page of <paramref name="limit"/> after the first <paramref name="skip"/>, so every group can be reached (staging checkpoint 12, X9).</summary>
        Task<List<FoodProposalGroupModel>> GetLinkGroupsAsync(string? source, bool? verified, int limit, int skip = 0);

        /// <summary>Applies up to <paramref name="max"/> pending link proposals that point at one food; Remaining says how many are left.</summary>
        Task<FoodProposalGroupApplyResult> ApplyLinkGroupAsync(long targetIngredientId, string? source, bool? verified, int max, long reviewerPersonId);

        /// <summary>Approves a proposal and applies it to the catalog.</summary>
        Task<bool> ApplyProposalAsync(long proposalId, long reviewerPersonId);

        /// <summary>
        /// What approving a proposal would do, with nothing written: whether it would apply or why not, and for a USDA link
        /// the lines its merge would move, the moves the diet guard holds and the restriction types its target would newly
        /// count (staging checkpoint 6, R17); null when there is no such proposal.
        /// </summary>
        Task<FoodProposalApplyPreview?> PreviewProposalAsync(long proposalId, long reviewerPersonId);

        Task<bool> RejectProposalAsync(long proposalId, long reviewerPersonId);

        /// <summary>
        /// Applies each proposal in turn; ones that no longer apply are skipped, not failed. On a relational database the proposals
        /// go in transactions of <see cref="Nom.Orch.Services.FoodCatalogReviewService.ApplyBatchSize"/>, each proposal in a savepoint
        /// with its own journal, and the diet triggers log and hold each recipe on the foods a batch wrote once for the batch
        /// (<see cref="Nom.Orch.Services.Support.DietGateFoodWrites"/>, review CK27P1-1). A proposal that throws is rolled back alone,
        /// the ones before it are kept and the exception is thrown on. <paramref name="applied"/> is told each proposal's outcome once
        /// its batch is committed.
        /// </summary>
        Task<FoodProposalBatchResult> ApplyProposalsAsync(IEnumerable<long> proposalIds, long reviewerPersonId, Action<long, bool>? applied = null);
    }
}
