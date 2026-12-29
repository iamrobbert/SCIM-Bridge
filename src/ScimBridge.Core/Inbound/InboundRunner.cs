using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ScimBridge.Core.Inbound;

/// <summary>The outcome of one import. <c>Accepted</c> means delivered: Entra applies users later and logs that itself.</summary>
internal sealed record InboundResult(bool Succeeded, int Users, int Inactive, int Skipped, int BatchesAccepted, int BatchesRejected);

/// <summary>Runs one import: reads the connector's users, checks them and sends them to Entra in batches.</summary>
internal sealed class InboundRunner(
    IServiceScopeFactory scopes,
    InboundClient client,
    IOptions<InboundOptions> options,
    ScimConnectorRegistration registration,
    ILoggerFactory loggers)
{
    private readonly ILogger _logger = loggers.CreateLogger<InboundRunner>();

    /// <summary>Never throws for a failed import; that is logged and returned. Throws only when cancelled.</summary>
    public async Task<InboundResult> RunAsync(CancellationToken ct)
    {
        var correlationId = Guid.NewGuid().ToString();
        using var logScope = _logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
        var context = new ScimRequestContext(correlationId, loggers.CreateLogger(registration.ConnectorType!.FullName!), ct);

        // Entra compares without case, so "e1" and "E1" are one user there.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<ScimUser>(BulkRequest.MaxOperations);
        int inactive = 0, skipped = 0, accepted = 0, rejected = 0;
        var failed = false;

        async Task Flush()
        {
            if (batch.Count == 0) return;
            if (!options.Value.DryRun)
            {
                if (await client.SendAsync(batch, ct)) accepted++;
                else rejected++;
            }
            batch.Clear();
        }

        _logger.LogInformation("Import started{DryRun}", options.Value.DryRun ? " (dry run, nothing is sent)" : "");
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var importer = scope.ServiceProvider.GetRequiredService<IUserImporter>();
            await foreach (var user in importer.ImportUsersAsync(context).WithCancellation(ct))
            {
                if (string.IsNullOrWhiteSpace(user.Id))
                {
                    skipped++;
                    _logger.LogWarning("Skipped a user without an id");
                    continue;
                }
                if (!seen.Add(user.Id))
                {
                    skipped++;
                    _logger.LogWarning("Skipped user {Id}: it was already in this import", user.Id);
                    continue;
                }
                if (user.Active == false) inactive++;
                batch.Add(user);
                if (batch.Count == BulkRequest.MaxOperations) await Flush();
            }
            await Flush();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogWarning("Import cancelled after {Accepted} accepted batches", accepted);
            throw;
        }
        catch (InboundStoppedException ex)
        {
            failed = true;
            _logger.LogError("Import stopped: {Reason}", ex.Message);
        }
        catch (Exception ex)
        {
            failed = true;
            _logger.LogError(ex, "Import failed: {Reason}", ex.Message);
        }

        var result = new InboundResult(!failed && rejected == 0, seen.Count, inactive, skipped, accepted, rejected);
        _logger.Log(result.Succeeded ? LogLevel.Information : LogLevel.Error,
            "Import {Outcome}: {Users} users ({Inactive} inactive), {Skipped} skipped, {Accepted} batches accepted, {Rejected} rejected",
            result.Succeeded ? "finished" : "finished with errors", result.Users, inactive, skipped, accepted, rejected);
        return result;
    }
}
