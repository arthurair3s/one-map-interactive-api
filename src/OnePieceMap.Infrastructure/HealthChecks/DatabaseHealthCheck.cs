using Microsoft.Extensions.Diagnostics.HealthChecks;
using OnePieceMap.Infrastructure.Data;

namespace OnePieceMap.Infrastructure.HealthChecks;

// Separado do /health (liveness) porque um "ready" que dependesse só do processo
// estar de pé mascararia o pod servindo tráfego sem conseguir falar com o banco.
public class DatabaseHealthCheck(AppDbContext db, DatabaseReadinessCache readiness) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
        => readiness.GetAsync(db.Database.CanConnectAsync, cancellationToken);
}
