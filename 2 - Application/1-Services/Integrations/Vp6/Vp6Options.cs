namespace _2___Application._1_Services.Integrations.Vp6;

public sealed class Vp6Options
{
    public string BaseUrl { get; set; } = "https://consultar.vp6.com.br/api/";
    public string Email { get; set; } = "";
    public string Password { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 30;
    public int RenewalMarginSeconds { get; set; } = 60;
    public int FailureBackoffSeconds { get; set; } = 15;

    internal Uri GetBaseUri()
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !uri.AbsolutePath.EndsWith('/'))
            throw new Vp6Exception(Vp6Error.Configuration);
        if (TimeoutSeconds <= 0 || RenewalMarginSeconds < 0 || FailureBackoffSeconds <= 0)
            throw new Vp6Exception(Vp6Error.Configuration);
        return uri;
    }
}
