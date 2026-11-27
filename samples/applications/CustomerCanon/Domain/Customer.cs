using Koan.Canon;
using Koan.Data.Abstractions.Annotations;

namespace CustomerCanon.Domain;

public class Customer : CanonEntity
{
    [MatchKey, Trim, Lowercase]
    public string Email { get; set; } = "";

    public string? Phone { get; set; }

    [Trim]
    public string FirstName { get; set; } = "";

    [Trim]
    public string LastName { get; set; } = "";

    public string DisplayName { get; set; } = "";
    public string AccountTier { get; set; } = "Basic";

    [Trim, Uppercase]
    public string? Country { get; set; }

    [Trim, Uppercase]
    public string? Language { get; set; }

    [Timestamp]
    public DateTimeOffset CreatedAt { get; set; }

    [Timestamp(OnSave = true)]
    public DateTimeOffset UpdatedAt { get; set; }

    public override void OnIntake()
    {
        Phone = string.IsNullOrWhiteSpace(Phone)
            ? null
            : new string(Phone.Where(c => c == '+' || char.IsDigit(c)).ToArray());
        Country = string.IsNullOrWhiteSpace(Country) ? null : Country;
        Language = string.IsNullOrWhiteSpace(Language) ? null : Language;
    }
}
