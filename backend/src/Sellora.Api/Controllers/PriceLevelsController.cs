using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Sellora.Api.Contracts;
using Sellora.Infrastructure.Data;

namespace Sellora.Api.Controllers;

/// <summary>R3b: the three fixed price levels with the company's display names. Any signed-in user may read them (the POS and the customer form need them).</summary>
[ApiController]
[Route("api/v1/price-levels")]
[Authorize]
public class PriceLevelsController(SelloraDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PriceLevelDto>>> List(CancellationToken ct)
    {
        var rows = await db.PriceLevels.AsNoTracking().ToListAsync(ct);
        // Ordered after loading: the code is stored as a string, so the stable sort key is SortOrder, then the enum order.
        return Ok(rows.OrderBy(l => l.SortOrder).ThenBy(l => (int)l.Code).Select(l => new PriceLevelDto(l.Code, l.Name, l.SortOrder)).ToList());
    }
}
