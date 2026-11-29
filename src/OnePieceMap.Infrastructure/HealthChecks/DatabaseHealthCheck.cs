using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Infrastructure.HealthChecks;

// Separado do /health (liveness) porque um "ready" que dependesse só do processo
// estar de pé mascararia o pod servindo tráfego sem conseguir falar com o banco.
public class DatabaseHealthCheck(AppDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        return await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Não foi possível conectar ao banco.");
    }
}
