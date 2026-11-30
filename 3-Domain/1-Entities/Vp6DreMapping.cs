namespace _3_Domain._1_Entities;

public sealed class Vp6DreMapping
{
    public int AccountPlanId { get; set; }
    public Guid Revision { get; set; }
    public string ContextKey { get; set; } = "";
    public long Versao { get; set; }
    public string Visao { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public int UpdatedByUserId { get; set; }
}

public sealed class Vp6DreMappingItem
{
    public Guid Id { get; set; }
    public int AccountPlanId { get; set; }
    public string SourceType { get; set; } = "CONTA";
    public long SourceId { get; set; }
    public string? SourceName { get; set; }
    public string? SourceCode { get; set; }
    public int DestinationClassificationId { get; set; }
}
