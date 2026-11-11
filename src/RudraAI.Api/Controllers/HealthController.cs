using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;

namespace RudraAI.Api.Controllers;

[ApiController]
[Route("health")]
public class HealthController(RudraDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var dbUp = await db.Database.CanConnectAsync(ct);
        var payload = new
        {
            status = dbUp ? "ok" : "degraded",
            service = "RudraAI.Api",
            database = dbUp ? "up" : "down",
            time = DateTimeOffset.UtcNow
        };

        return dbUp ? Ok(payload) : StatusCode(503, payload);
    }
}
