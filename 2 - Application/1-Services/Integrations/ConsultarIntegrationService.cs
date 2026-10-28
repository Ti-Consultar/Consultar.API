using _2___Application._2_Dto_s.Integrations;
using _3_Domain._1_Entities;
using _4_InfraData._1_Repositories;
using Microsoft.Extensions.Options;

namespace _2___Application._1_Services.Integrations;

/// <summary>Parametrização local. Não autentica nem importa dados da API externa.</summary>
public sealed class ConsultarIntegrationService
{
    private readonly CompanyConsultarIntegrationRepository _repository;
    private readonly ConsultarIntegrationOptions _options;

    public ConsultarIntegrationService(
        CompanyConsultarIntegrationRepository repository,
        IOptionsSnapshot<ConsultarIntegrationOptions> options)
    {
        _repository = repository;
        _options = options.Value;
    }

    public ConsultarIntegrationProviderResponse GetProvider() => new()
    {
        Enabled = _options.Enabled,
        BaseUrlConfigured = HasValidBaseUrl(),
        CredentialsConfigured = HasCredentials(),
        DefaultSchemaNameConfigured = IsValidSchema(Clean(_options.DefaultSchemaName))
    };

    public async Task<CompanyConsultarIntegrationResponse> GetAsync(
        int companyId, int userId, CancellationToken cancellationToken)
    {
        await RequireAccessAsync(companyId, userId, cancellationToken);
        return Map(companyId, await _repository.GetAsync(companyId, cancellationToken));
    }

    public async Task<CompanyConsultarIntegrationResponse> UpdateAsync(
        int companyId, int userId, UpdateConsultarIntegrationRequest request,
        CancellationToken cancellationToken)
    {
        await RequireAccessAsync(companyId, userId, cancellationToken);
        ArgumentNullException.ThrowIfNull(request);
        var schema = Clean(request.SchemaName);
        if (schema != null && !IsValidSchema(schema))
            throw new ArgumentException("Valor inválido para schema_name.");
        if (request.Enabled && !IsValidSchema(schema ?? Clean(_options.DefaultSchemaName)))
            throw new ArgumentException("Informe um schema_name válido na empresa ou na configuração padrão.");

        var model = await _repository.GetAsync(companyId, cancellationToken)
            ?? new CompanyConsultarIntegration { CompanyId = companyId };
        model.Enabled = request.Enabled;
        model.SchemaName = schema;
        model.UpdatedAtUtc = DateTime.UtcNow;
        await _repository.SaveAsync(model, cancellationToken);
        return Map(companyId, model);
    }

    private async Task RequireAccessAsync(int companyId, int userId, CancellationToken cancellationToken)
    {
        if (companyId <= 0)
            throw new ArgumentException("companyId deve ser maior que zero.");
        if (userId <= 0)
            throw new UnauthorizedAccessException();
        if (!await _repository.CanAccessAsync(companyId, userId, cancellationToken))
            throw new KeyNotFoundException("Empresa não encontrada ou sem acesso.");
    }

    private CompanyConsultarIntegrationResponse Map(int companyId, CompanyConsultarIntegration? model)
    {
        var schema = Clean(model?.SchemaName);
        var effectiveSchema = schema ?? Clean(_options.DefaultSchemaName);
        var enabled = model?.Enabled ?? false;
        var configured = HasValidBaseUrl() && HasCredentials() && IsValidSchema(effectiveSchema);
        return new CompanyConsultarIntegrationResponse
        {
            CompanyId = companyId,
            Enabled = enabled,
            SchemaName = schema,
            EffectiveSchemaName = effectiveSchema,
            UsesDefaultSchemaName = schema == null,
            ProviderEnabled = _options.Enabled,
            ConnectionConfigured = configured,
            Status = !enabled || !_options.Enabled ? "disabled"
                : configured ? "configured" : "pending-configuration",
            ConnectionVerified = false,
            UpdatedAtUtc = model?.UpdatedAtUtc
        };
    }

    private bool HasValidBaseUrl() =>
        Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(uri.UserInfo);

    private bool HasCredentials() =>
        !string.IsNullOrWhiteSpace(_options.Email) && !string.IsNullOrWhiteSpace(_options.Password);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsValidSchema(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 128
        && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl);
}
