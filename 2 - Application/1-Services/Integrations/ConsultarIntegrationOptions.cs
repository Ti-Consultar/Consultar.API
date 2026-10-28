namespace _2___Application._1_Services.Integrations;

public sealed class ConsultarIntegrationOptions
{
    public const string SectionName = "Integrations:Consultar";
    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
    public string DefaultSchemaName { get; set; } = "";
}
