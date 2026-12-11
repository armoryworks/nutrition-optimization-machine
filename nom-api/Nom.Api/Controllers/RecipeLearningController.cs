using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nom.Orch.Interfaces;
using Nom.Orch.Models.Recipe;

namespace Nom.Api.Controllers
{
    /// <summary>
    /// The learning mode (docs/architecture/cooking-theory.md, use 3): what a recipe's ingredients do, and the techniques,
    /// tools and heats its steps name. Read only; the page asks for it only while the person's Learning Mode is on.
    /// </summary>
    [ApiController]
    [Route("api/Recipe")]
    [Authorize]
    public class RecipeLearningController : BaseApiController
    {
        private readonly IRecipeLearningService _learning;

        public RecipeLearningController(IRecipeLearningService learning)
        {
            _learning = learning;
        }

        /// <summary>
        /// The learning mode's answer for a recipe the caller may see, by the recipe page's own visibility rule (anonymous
        /// callers see only public Approved recipes). Not visible == 404, as for the recipe itself.
        /// </summary>
        [AllowAnonymous]
        [HttpGet("{id}/learning")]
        public async Task<ActionResult<RecipeLearningModel>> GetLearning(long id, CancellationToken cancellationToken)
        {
            var answer = await _learning.GetLearningAsync(id, GetCurrentPersonId(), cancellationToken);
            if (answer == null) return NotFound(new { message = "Recipe not found" });
            return Ok(answer);
        }
    }
}
