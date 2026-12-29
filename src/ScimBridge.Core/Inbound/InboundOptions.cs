using Cronos;

namespace ScimBridge.Core.Inbound;

/// <summary>
/// Settings for importing users from the target into Entra, bound from the "Inbound" section.
/// Without <see cref="Endpoint"/> (and without <see cref="DryRun"/>) the import is off.
/// </summary>
public sealed class InboundOptions
{
    public const string SectionName = "Inbound";

    /// <summary>The "Provisioning API Endpoint" of the API-driven provisioning app in Entra; ends in /bulkUpload.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Five-field cron expression. When empty, imports run only through the <c>import</c> command.</summary>
    public string? Schedule { get; set; }

    /// <summary>Time zone of <see cref="Schedule"/>, for example Europe/Amsterdam.</summary>
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Read and check the users and log the counts, but send nothing to Entra.</summary>
    public bool DryRun { get; set; }

    public InboundAuthOptions Auth { get; set; } = new();

    internal bool Enabled => DryRun || !string.IsNullOrWhiteSpace(Endpoint);

    internal bool Scheduled => Enabled && !string.IsNullOrWhiteSpace(Schedule);

    internal Uri EndpointUri => new(Endpoint!.Trim());

    internal CronExpression ParseSchedule() => CronExpression.Parse(Schedule!.Trim());

    internal TimeZoneInfo ParseTimeZone() => TimeZoneInfo.FindSystemTimeZoneById(TimeZone.Trim());

    /// <summary>Throws on settings that cannot work, so the bridge fails at startup and not at the first run.</summary>
    internal void Validate()
    {
        if (!Enabled)
        {
            if (!string.IsNullOrWhiteSpace(Schedule))
                throw Invalid("Inbound__Schedule is set, but Inbound__Endpoint is not. Set the endpoint, or Inbound__DryRun=true.");
            return;
        }

        if (!string.IsNullOrWhiteSpace(Schedule))
        {
            TimeZoneInfo zone;
            try { zone = ParseTimeZone(); }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                throw Invalid($"Inbound__TimeZone '{TimeZone}' is not a known time zone.", ex);
            }
            try
            {
                if (ParseSchedule().GetNextOccurrence(DateTimeOffset.UtcNow, zone) is null)
                    throw Invalid($"Inbound__Schedule '{Schedule}' never occurs.");
            }
            catch (CronFormatException ex)
            {
                throw Invalid($"Inbound__Schedule '{Schedule}' is not a five-field cron expression: {ex.Message}", ex);
            }
        }

        if (DryRun) return;

        if (!Uri.TryCreate(Endpoint!.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !uri.AbsolutePath.EndsWith("/bulkUpload", StringComparison.OrdinalIgnoreCase))
        {
            throw Invalid("Inbound__Endpoint must be the https Provisioning API Endpoint from Entra, ending in /bulkUpload.");
        }
        Auth.Validate();
    }

    internal static InvalidOperationException Invalid(string message, Exception? inner = null) => new(message, inner);
}

public enum InboundAuthMethod
{
    /// <summary>An Azure managed identity. ClientId selects a user-assigned one.</summary>
    ManagedIdentity = 1,

    /// <summary>A Kubernetes service account federated with an app registration (AKS workload identity).</summary>
    WorkloadIdentity,

    /// <summary>An app registration with a certificate.</summary>
    Certificate,

    /// <summary>An app registration with a client secret.</summary>
    ClientSecret,
}

/// <summary>The identity the bridge uses to call Entra. It needs the application permission SynchronizationData-User.Upload.</summary>
public sealed class InboundAuthOptions
{
    public InboundAuthMethod? Method { get; set; }

    public string? TenantId { get; set; }

    public string? ClientId { get; set; }

    /// <summary>A PEM file with certificate and private key, or a PFX file without a password.</summary>
    public string? CertificatePath { get; set; }

    public string? ClientSecret { get; set; }

    internal void Validate()
    {
        switch (Method)
        {
            case InboundAuthMethod.ManagedIdentity:
            case InboundAuthMethod.WorkloadIdentity:
                break;
            case InboundAuthMethod.Certificate:
                Require(TenantId, nameof(TenantId));
                Require(ClientId, nameof(ClientId));
                Require(CertificatePath, nameof(CertificatePath));
                break;
            case InboundAuthMethod.ClientSecret:
                Require(TenantId, nameof(TenantId));
                Require(ClientId, nameof(ClientId));
                Require(ClientSecret, nameof(ClientSecret));
                break;
            default:
                throw InboundOptions.Invalid(
                    "Inbound__Auth__Method is required: ManagedIdentity, WorkloadIdentity, Certificate or ClientSecret.");
        }
    }

    private void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw InboundOptions.Invalid($"Inbound__Auth__{name} is required with Inbound__Auth__Method={Method}.");
    }
}
