namespace _3_Domain._1_Entities;

public sealed class CompanyConsultarIntegration
{
    public int CompanyId { get; set; }
    public CompanyModel Company { get; set; } = null!;
    public bool Enabled { get; set; }
    public string? SchemaName { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
