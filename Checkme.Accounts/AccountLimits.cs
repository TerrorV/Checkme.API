namespace Checkme.Accounts;

/// <summary>How much one person and one party may have (accounts-v1.md, "Limits"). Null: as much as they like.</summary>
/// <param name="PartiesPerOwner">Parties of which one account is an owner.</param>
/// <param name="NewPartiesPerDay">Parties one person makes within 24 hours, those deleted since included.</param>
/// <param name="DocumentsPerParty">Documents of one party, ended ones included: what is in them is still stored.</param>
/// <param name="PictureBytesPerParty">What the pictures in the lists of one party take together, ended lists included.</param>
public sealed record AccountLimits(
    int? PartiesPerOwner = null, int? NewPartiesPerDay = null, int? DocumentsPerParty = null, long? PictureBytesPerParty = null)
{
    /// <summary>What <see cref="NewPartiesPerDay"/> calls a day.</summary>
    internal static readonly TimeSpan Day = TimeSpan.FromDays(1);
}

/// <summary>
/// A person across accounts: whoever deletes the account and signs in again has a new account and is still the same
/// person. Kept only where a limit would otherwise be worth nothing, and not for long (accounts-v1.md, "Limits").
/// </summary>
internal static class PersonKey
{
    /// <summary>SHA-256 in hex, 64 characters. The subject cannot be read from it.</summary>
    public static string Of(string provider, string subject) => SecretToken.Hash($"{provider}\n{subject}");
}
