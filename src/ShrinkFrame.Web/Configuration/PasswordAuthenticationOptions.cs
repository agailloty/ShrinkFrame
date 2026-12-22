namespace ShrinkFrame.Web.Configuration;

public sealed class PasswordAuthenticationOptions
{
    public const string SectionName = "PasswordAuthentication";

    public string Password { get; set; } = string.Empty;
}
