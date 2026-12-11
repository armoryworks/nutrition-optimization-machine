using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;

namespace Nom.Api.Controllers
{
    /// <summary>
    /// The soundness check of recipes as cooking (docs/architecture/cooking-theory.md), a shadow: read recipes with the
    /// cooking-theory knowledge base and keep one row per recipe, or take a run back by its stamp. It writes nothing to a
    /// recipe and holds nothing back from approval. Every write is a dry run unless apply=true. Curation-gated.
    /// </summary>
    [Authorize(Policy = "CanManageCuration")]
    [ApiController]
    [Route("api/Curation/soundness")]
    public class RecipeSoundnessController : BaseApiController
    {
        private readonly IRecipeSoundnessService _soundness;

        public RecipeSoundnessController(IRecipeSoundnessService soundness) => _soundness = soundness;

        /// <summary>Read up to maxRecipes recipes after afterRecipeId (every status but Rejected) and store each one's reading where it changed, a batch at a time; a dry run unless apply=true. resume=true goes on with the latest run that did not finish.</summary>
        [HttpPost]
        public async Task<ActionResult<RecipeSoundnessRunResult>> Run([FromQuery] bool apply = false, [FromQuery] int maxRecipes = 20000, [FromQuery] long afterRecipeId = 0, [FromQuery] int sampleSize = 50, [FromQuery] bool resume = false) =>
            Ok(await _soundness.RunAsync(new RecipeSoundnessRunOptions { Apply = apply, MaxRecipes = maxRecipes, AfterRecipeId = afterRecipeId, SampleSize = sampleSize, Resume = resume }, null, HttpContext.RequestAborted));

        /// <summary>Give back the rows a run wrote, by the run's stamp (as the run printed it); a dry run unless apply=true.</summary>
        [HttpPost("undo")]
        public async Task<ActionResult<RecipeSoundnessUndoResult>> Undo([FromQuery, Required] DateTime stampUtc, [FromQuery] bool apply = false) =>
            Ok(await _soundness.UndoAsync(DateTime.SpecifyKind(stampUtc, DateTimeKind.Utc), apply, HttpContext.RequestAborted));
    }
}
