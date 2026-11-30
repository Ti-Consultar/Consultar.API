namespace _2___Application._1_Services.Integrations.Vp6;

public sealed record Vp6DreMappingEntry(string SourceType, long SourceId, int DestinationClassificationId);
public sealed class Vp6DreMappingRequest
{
    public Guid? ExpectedRevision { get; init; }
    public string ContextKey { get; init; } = "";
    public long Versao { get; init; } = 1;
    public string Visao { get; init; } = "contabil";
    public DateOnly? DataInicio { get; init; }
    public DateOnly? DataFim { get; init; }
    public IReadOnlyList<Vp6DreMappingEntry> Items { get; init; } = [];
}
public sealed record Vp6DreMappingItemDto(Guid Id, string SourceType, long SourceId, string? SourceName,
    string? SourceCode, int DestinationClassificationId, string? DestinationName, bool DestinationAvailable);
public sealed record Vp6DreMappingDto(int AccountPlanId, string ContextKey, bool ContextChanged, bool IntegrationEnabled,
    Guid? Revision, long? Versao, string? Visao, DateTimeOffset? UpdatedAt, int? UpdatedByUserId,
    IReadOnlyList<Vp6DreMappingItemDto> Items);
public sealed record Vp6DreMappingDestinationDto(int Id, string Name, int DisplayOrder, int? TotalizerId, string? TotalizerName);
public sealed record Vp6DreMappingIssue(string Code, string Message, int? ItemIndex = null);
public sealed record Vp6DreMappingValidationDto(bool Valid, IReadOnlyList<Vp6DreMappingIssue> Issues);
public sealed class Vp6DreMappingException(int status, string code, string message) : Exception(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}
