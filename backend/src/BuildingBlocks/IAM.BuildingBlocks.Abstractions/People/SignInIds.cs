using IAM.BuildingBlocks.Abstractions.SecondPerson;

namespace IAM.BuildingBlocks.Abstractions.People;

/// <summary>
/// A person's sign-in id from the identity provider, as opposed to the platform's own principals (DL-116): an account owned by an HR
/// person (<c>person:&lt;id&gt;</c>) and the workers' actors (<c>system:...</c>). Those prefixes are reserved, ignoring case, so a
/// link, a request's beneficiary or anything else that names a person can never name one of them.
/// </summary>
public static class SignInIds
{
    /// <summary>The prefixes no sign-in id may start with, compared ignoring case.</summary>
    public static readonly IReadOnlyList<string> ReservedPrefixes = ["person:", "system:"];

    /// <summary>Whether <paramref name="value"/> starts with a reserved prefix.</summary>
    public static bool IsReserved(string? value) =>
        value is not null && ReservedPrefixes.Any(p => value.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>A valid person id (<see cref="SecondPersonText.IsPerson"/>) that is not one of the platform's own principals.</summary>
    public static bool IsSignInId(string? value) => SecondPersonText.IsPerson(value) && !IsReserved(value);
}
