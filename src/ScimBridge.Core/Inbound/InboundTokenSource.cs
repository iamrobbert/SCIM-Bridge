using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace ScimBridge.Core.Inbound;

/// <summary>Gets the access token for the bulkUpload endpoint. An interface so tests need no Entra tenant.</summary>
internal interface IInboundTokenSource
{
    ValueTask<string> GetTokenAsync(CancellationToken ct);
}

internal sealed class AzureIdentityTokenSource(IOptions<InboundOptions> options) : IInboundTokenSource
{
    private readonly Lazy<TokenCredential> _credential = new(() => CreateCredential(options.Value.Auth));

    // The credential caches the token and renews it before it expires, so this is cheap to call per request.
    public async ValueTask<string> GetTokenAsync(CancellationToken ct)
    {
        // The endpoint's own host is the resource, which also covers the national clouds.
        var scope = options.Value.EndpointUri.GetLeftPart(UriPartial.Authority) + "/.default";
        return (await _credential.Value.GetTokenAsync(new TokenRequestContext([scope]), ct)).Token;
    }

    internal static TokenCredential CreateCredential(InboundAuthOptions auth) => auth.Method switch
    {
        InboundAuthMethod.ManagedIdentity => new ManagedIdentityCredential(string.IsNullOrWhiteSpace(auth.ClientId)
            ? ManagedIdentityId.SystemAssigned
            : ManagedIdentityId.FromUserAssignedClientId(auth.ClientId)),
        InboundAuthMethod.WorkloadIdentity => new WorkloadIdentityCredential(WorkloadOptions(auth)),
        InboundAuthMethod.Certificate => new ClientCertificateCredential(auth.TenantId, auth.ClientId, auth.CertificatePath),
        InboundAuthMethod.ClientSecret => new ClientSecretCredential(auth.TenantId, auth.ClientId, auth.ClientSecret),
        _ => throw InboundOptions.Invalid("Inbound__Auth__Method is required."),
    };

    // Unset values keep their defaults, which come from the variables AKS puts in the pod.
    private static WorkloadIdentityCredentialOptions WorkloadOptions(InboundAuthOptions auth)
    {
        var o = new WorkloadIdentityCredentialOptions();
        if (!string.IsNullOrWhiteSpace(auth.TenantId)) o.TenantId = auth.TenantId;
        if (!string.IsNullOrWhiteSpace(auth.ClientId)) o.ClientId = auth.ClientId;
        return o;
    }
}
