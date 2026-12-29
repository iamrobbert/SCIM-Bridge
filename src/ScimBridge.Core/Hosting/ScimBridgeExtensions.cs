using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ScimBridge.Core.Endpoints;
using ScimBridge.Core.Hosting;
using ScimBridge.Core.Inbound;

namespace ScimBridge;

public static class ScimBridgeServiceCollectionExtensions
{
    private const string PolicyName = "scim";

    /// <summary>
    /// Registers the SCIM server: options from the "Scim" configuration section and bearer authentication,
    /// and the import into Entra from the "Inbound" section.
    /// Follow it with <see cref="AddConnector{TConnector}"/> (or a connector package's own extension).
    /// </summary>
    public static IScimBridgeBuilder AddScimBridge(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(ScimBridgeOptions.SectionName);
        services.Configure<ScimBridgeOptions>(section);
        var options = section.Get<ScimBridgeOptions>() ?? new ScimBridgeOptions();

        var schemes = new List<string>();
        var auth = services.AddAuthentication();
        if (options.Auth.BearerTokens.Any(t => !string.IsNullOrWhiteSpace(t)))
        {
            auth.AddScheme<AuthenticationSchemeOptions, StaticTokenAuthenticationHandler>(StaticTokenAuthenticationHandler.SchemeName, null);
            schemes.Add(StaticTokenAuthenticationHandler.SchemeName);
        }
        if (options.Auth.Jwt is { Authority: { Length: > 0 } authority } jwt)
        {
            auth.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.Authority = authority;
                o.MapInboundClaims = false;
                o.TokenValidationParameters.ValidAudiences = jwt.Audiences;
                o.TokenValidationParameters.ValidateAudience = jwt.Audiences.Count > 0;
                if (jwt.ValidIssuers.Count > 0)
                {
                    o.TokenValidationParameters.ValidIssuers = jwt.ValidIssuers.Append(authority);
                }
            });
            schemes.Add(JwtBearerDefaults.AuthenticationScheme);
        }
        if (options.Auth.WorkloadIdentityFederation is { } wif && HasAnyValue(wif))
        {
            WorkloadIdentityFederation.Validate(wif);
            var signingKeys = new WorkloadIdentitySigningKeys(wif.SigningKeys);
            services.AddSingleton(wif);
            services.AddSingleton(signingKeys);
            services.TryAddSingleton(_ => WorkloadIdentityFederation.CreateKeySource(wif));
            services.TryAddSingleton(TimeProvider.System);
            services.AddMemoryCache();
            services.AddSingleton<WorkloadIdentityTokenService>();
            auth.AddJwtBearer(WorkloadIdentityFederation.SchemeName, o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = WorkloadIdentityFederation.TokenIssuer,
                    ValidAudience = WorkloadIdentityFederation.TokenAudience,
                    IssuerSigningKeys = signingKeys.Keys,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    RequireSignedTokens = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
            });
            schemes.Add(WorkloadIdentityFederation.SchemeName);
        }

        services.AddAuthorization(o =>
        {
            o.AddPolicy(PolicyName, p =>
            {
                if (schemes.Count == 0) p.RequireAssertion(_ => options.Auth.AllowAnonymous);
                else p.AddAuthenticationSchemes(schemes.ToArray()).RequireAuthenticatedUser();
            });
        });

        services.AddHealthChecks();
        services.TryAddSingleton(new ScimConnectorRegistration { HasAuthentication = schemes.Count > 0 || options.Auth.AllowAnonymous });
        AddInbound(services, configuration.GetSection(InboundOptions.SectionName));
        return new ScimBridgeBuilder(services);
    }

    private static void AddInbound(IServiceCollection services, IConfigurationSection section)
    {
        var inbound = section.Get<InboundOptions>() ?? new InboundOptions();
        inbound.Validate();
        services.AddSingleton(inbound);
        services.AddSingleton(Options.Create(inbound));
        if (!inbound.Enabled) return;

        services.AddHttpClient(InboundClient.HttpClientName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IInboundTokenSource, AzureIdentityTokenSource>();
        services.AddSingleton<InboundClient>();
        services.AddSingleton<InboundRunner>();
        if (inbound.Scheduled) services.AddHostedService<InboundScheduler>();
    }

    private static bool HasAnyValue(WorkloadIdentityFederationOptions o) =>
        !string.IsNullOrWhiteSpace(o.ClientId) || !string.IsNullOrWhiteSpace(o.Issuer)
        || !string.IsNullOrWhiteSpace(o.Audience) || !string.IsNullOrWhiteSpace(o.AuthorizedParty);

    /// <summary>
    /// Registers the connector. <typeparamref name="TConnector"/> must implement <see cref="IUserConnector"/>
    /// (Entra provisions into the target), <see cref="IUserImporter"/> (the bridge imports from the target into Entra)
    /// or both. Next to <see cref="IUserConnector"/> it may implement <see cref="IGroupConnector"/>; /Groups is served only if it does.
    /// Register the connector's own dependencies (options, HTTP clients) on <see cref="IScimBridgeBuilder.Services"/>.
    /// </summary>
    public static IScimBridgeBuilder AddConnector<TConnector>(this IScimBridgeBuilder builder, ServiceLifetime lifetime = ServiceLifetime.Transient)
        where TConnector : class
    {
        var registration = (ScimConnectorRegistration)builder.Services
            .Single(d => d.ServiceType == typeof(ScimConnectorRegistration)).ImplementationInstance!;
        if (registration.ConnectorType is not null)
        {
            throw new InvalidOperationException(
                $"A connector ({registration.ConnectorType.Name}) is already registered. One SCIM Bridge host serves one target system.");
        }

        registration.SupportsUsers = typeof(IUserConnector).IsAssignableFrom(typeof(TConnector));
        registration.SupportsGroups = registration.SupportsUsers && typeof(IGroupConnector).IsAssignableFrom(typeof(TConnector));
        registration.SupportsImport = typeof(IUserImporter).IsAssignableFrom(typeof(TConnector));
        if (!registration.SupportsUsers && !registration.SupportsImport)
        {
            throw new InvalidOperationException($"{typeof(TConnector).Name} must implement IUserConnector, IUserImporter or both.");
        }
        registration.ConnectorType = typeof(TConnector);

        builder.Services.Add(new ServiceDescriptor(typeof(TConnector), typeof(TConnector), lifetime));
        if (registration.SupportsUsers)
        {
            builder.Services.Add(new ServiceDescriptor(typeof(IUserConnector), sp => (IUserConnector)sp.GetRequiredService<TConnector>(), lifetime));
        }
        if (registration.SupportsImport)
        {
            builder.Services.Add(new ServiceDescriptor(typeof(IUserImporter), sp => (IUserImporter)sp.GetRequiredService<TConnector>(), lifetime));
        }
        if (registration.SupportsGroups)
        {
            builder.Services.Add(new ServiceDescriptor(typeof(IGroupConnector), sp => (IGroupConnector)sp.GetRequiredService<TConnector>(), lifetime));
        }
        return builder;
    }
}

public static class ScimBridgeApplicationExtensions
{
    private const string PolicyName = "scim";

    /// <summary>
    /// Adds the SCIM middleware (correlation ids, request logging, SCIM error responses, authentication)
    /// and maps the SCIM endpoints under <see cref="ScimBridgeOptions.BasePath"/>, plus an anonymous /healthz.
    /// A connector that only imports gets /healthz and no SCIM endpoints.
    /// </summary>
    public static WebApplication MapScim(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<ScimBridgeOptions>>().Value;
        var registration = app.Services.GetService<ScimConnectorRegistration>();
        if (registration?.ConnectorType is null)
        {
            throw new InvalidOperationException("No connector registered. Call AddScimBridge(...).AddConnector<TConnector>() first.");
        }

        var inbound = app.Services.GetRequiredService<InboundOptions>();
        if (inbound.Enabled && !registration.SupportsImport)
        {
            throw new InvalidOperationException(
                $"Inbound is configured, but {registration.ConnectorType.Name} cannot import users: it does not implement IUserImporter.");
        }
        if (!registration.SupportsUsers)
        {
            if (!inbound.Scheduled)
            {
                throw new InvalidOperationException(
                    $"{registration.ConnectorType.Name} only imports users, and no import is scheduled. " +
                    "Set Inbound__Endpoint and Inbound__Schedule, or run the import command.");
            }
            app.MapHealthChecks("/healthz");
            return app;
        }
        if (!registration.HasAuthentication)
        {
            throw new InvalidOperationException(
                "No SCIM authentication configured. Set Scim__Auth__BearerTokens__0, Scim__Auth__Jwt__Authority " +
                "or Scim__Auth__WorkloadIdentityFederation__* " +
                "(or Scim__Auth__AllowAnonymous=true for local development only).");
        }

        app.UseMiddleware<ScimMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapHealthChecks("/healthz");

        if (app.Services.GetService<WorkloadIdentityFederationOptions>() is { } wif)
        {
            WorkloadIdentityFederation.MapTokenEndpoint(app, wif.TokenPath);
            if (app.Services.GetRequiredService<WorkloadIdentitySigningKeys>().IsEphemeral)
            {
                app.Logger.LogWarning(
                    "Workload Identity Federation: no Scim__Auth__WorkloadIdentityFederation__SigningKeys set, so access tokens " +
                    "are signed with a random per-process key. Fine for one replica; set a shared key when running more.");
            }
        }

        var scim = app.MapGroup(options.BasePath).RequireAuthorization(PolicyName);
        DiscoveryEndpoints.Map(scim);
        UserEndpoints.Map(scim);
        if (registration.SupportsGroups)
        {
            GroupEndpoints.Map(scim);
        }
        else
        {
            scim.Map("/Groups", NotSupported);
            scim.Map("/Groups/{**rest}", NotSupported);
        }
        return app;
    }

    private static IResult NotSupported() =>
        throw ScimException.NotImplemented("This connector does not support groups");
}
