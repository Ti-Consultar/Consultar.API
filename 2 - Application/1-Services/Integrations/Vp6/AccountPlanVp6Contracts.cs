using System.ComponentModel.DataAnnotations;

namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class AccountPlanVp6TestRequest
{
    [Required] public string SchemaName { get; init; } = string.Empty;
}

public sealed class AccountPlanVp6SaveRequest
{
    public long? BranchId { get; init; }
    [Required] public string SchemaName { get; init; } = string.Empty;
    [Required] public bool? Enabled { get; init; }
}

public sealed record AccountPlanVp6Configuration(int AccountPlanId, bool Configured, string? SchemaName, bool Enabled,
    DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt, int? UpdatedByUserId, long? BranchId = null)
{
    public bool Complete => Configured && BranchId.HasValue;
}

public sealed record AccountPlanVp6ConnectionResult(bool Success, string SchemaName, string? OrganizationName,
    int VersionsCount, string Message, DateTimeOffset CheckedAt);

public enum AccountPlanVp6Error { NotFound, Forbidden, InvalidSchema, InvalidRequest, SchemaNotListed, Conflict, NotConfigured, InvalidPagination, BranchRequired, BranchNotListed }
public sealed class AccountPlanVp6Exception(AccountPlanVp6Error error) : Exception
{
    public AccountPlanVp6Error Error { get; } = error;
}
