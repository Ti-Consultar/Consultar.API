namespace _3_Domain._1_Entities;

public sealed class AccountPlanVp6Integration
{
    public int AccountPlanId { get; set; }
    public string SchemaName { get; set; } = string.Empty;
    public long[] BranchIds { get; set; } = [];
    public bool Enabled { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int UpdatedByUserId { get; set; }
}
