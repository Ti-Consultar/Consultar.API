using System.ComponentModel.DataAnnotations;

namespace _2___Application._2_Dto_s.Integrations;

public sealed class UpdateConsultarIntegrationRequest
{
    public bool Enabled { get; set; }
    [MaxLength(128)]
    public string? SchemaName { get; set; }
}

public sealed class ConsultarIntegrationProviderResponse
{
    public string Provider { get; init; } = "consultar";
    public bool Enabled { get; init; }
    public bool BaseUrlConfigured { get; init; }
    public bool CredentialsConfigured { get; init; }
    public bool DefaultSchemaNameConfigured { get; init; }
}

public sealed class CompanyConsultarIntegrationResponse
{
    public int CompanyId { get; init; }
    public bool Enabled { get; init; }
    public string? SchemaName { get; init; }
    public string? EffectiveSchemaName { get; init; }
    /// <summary>Valor do header x-tenant-domain: sempre o schema efetivo.</summary>
    public string? EffectiveTenantDomain => EffectiveSchemaName;
    public bool UsesDefaultSchemaName { get; init; }
    public bool ProviderEnabled { get; init; }
    public bool ConnectionConfigured { get; init; }
    public string Status { get; init; } = "disabled";
    public bool ConnectionVerified { get; init; }
    public DateTime? UpdatedAtUtc { get; init; }
}
