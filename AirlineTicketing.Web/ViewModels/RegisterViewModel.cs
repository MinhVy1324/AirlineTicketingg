namespace AirlineTicketing.Web.ViewModels;

public sealed class RegisterViewModel
{
    public const int MaxUsernameLength = 50;
    public const int MinPasswordLength = 6;
    public const int MaxPasswordLength = 128;

    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Error { get; set; }
}
