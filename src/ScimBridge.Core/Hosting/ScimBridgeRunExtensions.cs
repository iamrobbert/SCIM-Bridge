using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge.Core.Inbound;

namespace ScimBridge;

public static class ScimBridgeRunExtensions
{
    /// <summary>The command that runs one import and exits.</summary>
    public const string ImportCommand = "import";

    /// <summary>
    /// The whole host after <c>builder.Build()</c>. Without arguments it maps the SCIM endpoints and serves until
    /// stopped, with the import on its schedule if one is set. With <c>import</c> as the first argument it runs one
    /// import and exits, without serving anything: for a Kubernetes CronJob, a container job or a manual run.
    /// </summary>
    /// <returns>The process exit code: 0, or 1 when the import failed.</returns>
    public static async Task<int> RunScimBridgeAsync(this WebApplication app, string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], ImportCommand, StringComparison.OrdinalIgnoreCase))
        {
            app.MapScim();
            await app.RunAsync();
            return 0;
        }

        // Disposing the app flushes the console logger before the process exits.
        await using (app)
        {
            using var stop = new CancellationTokenSource();
            void Cancel(PosixSignalContext signal)
            {
                signal.Cancel = true;
                stop.Cancel();
            }
            using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, Cancel);
            using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Cancel);
            return await app.RunImportAsync(stop.Token);
        }
    }

    internal static async Task<int> RunImportAsync(this WebApplication app, CancellationToken ct)
    {
        var registration = app.Services.GetRequiredService<ScimConnectorRegistration>();
        var inbound = app.Services.GetRequiredService<InboundOptions>();
        if (!registration.SupportsImport)
            throw new InvalidOperationException("The connector cannot import users: it does not implement IUserImporter.");
        if (!inbound.Enabled)
            throw new InvalidOperationException("Import is not configured. Set Inbound__Endpoint, or Inbound__DryRun=true.");

        try
        {
            return (await app.Services.GetRequiredService<InboundRunner>().RunAsync(ct)).Succeeded ? 0 : 1;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 1;
        }
    }
}
