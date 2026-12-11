using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Curation;

namespace Nom.Api.Controllers
{
    /// <summary>
    /// Piece-measure labels, beside the food catalog's other repair routes: recalculate the stored label of every recipe
    /// with a line read as a Piece whose text carries a measure word the parser did not read, which the label no longer
    /// weighs, or take a run back by its time. Every write is a dry run unless apply=true. Curation-gated.
    /// </summary>
    [Authorize(Policy = "CanManageCuration")]
    [ApiController]
    [Route("api/FoodCatalog/piece-measure-labels")]
    public class PieceMeasureLabelController : BaseApiController
    {
        private readonly IPieceMeasureLabelService _labels;

        public PieceMeasureLabelController(IPieceMeasureLabelService labels) => _labels = labels;

        /// <summary>Read up to maxRecipes such recipes after afterRecipeId and journal and recalculate every label that changes, a batch of recipes at a time; a dry run unless apply=true.</summary>
        [HttpPost]
        public async Task<ActionResult<PieceMeasureLabelRunResult>> Run([FromQuery] bool apply = false, [FromQuery] int maxRecipes = 20000, [FromQuery] long afterRecipeId = 0, [FromQuery] int sampleSize = 50) =>
            Ok(await _labels.RunAsync(apply, maxRecipes, afterRecipeId, sampleSize, HttpContext.RequestAborted));

        /// <summary>Give back the label each recipe had before a run at or after the given UTC time, where the label is still the one the run wrote; a dry run unless apply=true.</summary>
        [HttpPost("undo")]
        public async Task<ActionResult<PieceMeasureLabelUndoResult>> Undo([FromQuery, Required] DateTime sinceUtc, [FromQuery] bool apply = false) =>
            Ok(await _labels.UndoAsync(DateTime.SpecifyKind(sinceUtc, DateTimeKind.Utc), apply, HttpContext.RequestAborted));
    }
}
