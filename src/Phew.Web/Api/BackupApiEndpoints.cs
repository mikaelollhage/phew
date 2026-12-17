using Phew.Core.Models;
using Phew.Infrastructure.Backup;

namespace Phew.Web.Api;

public static class BackupApiEndpoints
{
    public static void MapBackupApiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/backups");

        group.MapGet("", async (
            HttpContext httpContext,
            BackupCoordinator backupCoordinator,
            RestoreCoordinator restoreCoordinator,
            CancellationToken ct) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var activeRestore = restoreCoordinator.GetStatus();
            var overview = await backupCoordinator.GetOverviewAsync(activeRestore, ct);
            return Results.Ok(overview);
        });

        group.MapPost("/run", async (
            BackupCoordinator backupCoordinator,
            RestoreCoordinator restoreCoordinator,
            CancellationToken ct) =>
        {
            if (restoreCoordinator.IsRestoreRunning)
            {
                return Results.Conflict(new { error = "En återställning pågår. Vänta tills den är klar innan du skapar en ny säkerhetskopia." });
            }

            var result = await backupCoordinator.CreateBackupAsync(BackupTrigger.Manual, ct);
            return result.Success
                ? Results.Ok(result)
                : Results.Json(result, statusCode: StatusCodes.Status500InternalServerError);
        }).RequireSameOrigin();

        group.MapPost("/{backupId}/restore", async (
            string backupId,
            BackupCoordinator backupCoordinator,
            RestoreCoordinator restoreCoordinator,
            IHostApplicationLifetime hostLifetime,
            CancellationToken ct) =>
        {
            if (restoreCoordinator.IsRestoreRunning)
            {
                return Results.Conflict(new
                {
                    error = "En återställning pågår redan.",
                    status = restoreCoordinator.GetStatus()
                });
            }

            var overview = await backupCoordinator.GetOverviewAsync(null, ct);
            var target = overview.RestorePoints.FirstOrDefault(
                r => string.Equals(r.BackupId, backupId, StringComparison.Ordinal));

            if (target == null)
            {
                return Results.NotFound(new { error = "Vald säkerhetskopia hittades inte." });
            }

            if (!target.IsVerified)
            {
                return Results.BadRequest(new
                {
                    error = target.VerificationError ?? "Vald säkerhetskopia är inte verifierad och kan inte användas för återställning."
                });
            }

            var (started, alreadyRunning, error, status) = restoreCoordinator.StartRestore(
                backupId,
                target.CreatedAtUtc,
                target.StorageLabel,
                hostLifetime.ApplicationStopping);

            if (alreadyRunning)
            {
                return Results.Conflict(new { error = error ?? "En återställning pågår redan.", status });
            }

            if (!started || status == null)
            {
                return Results.BadRequest(new { error = error ?? "Återställningen kunde inte startas." });
            }

            return Results.Accepted($"/api/v1/backups/restore/status", status);
        }).RequireSameOrigin();

        group.MapGet("/restore/status", (
            HttpContext httpContext,
            RestoreCoordinator restoreCoordinator) =>
        {
            ApiSecurityHelpers.SetNoStoreHeaders(httpContext.Response);
            var status = restoreCoordinator.GetStatus() ?? new RestoreJobStatusDto
            {
                State = RestoreOperationState.Idle
            };
            return Results.Ok(status);
        });
    }
}
