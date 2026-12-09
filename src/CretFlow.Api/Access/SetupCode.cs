using System.Security.Cryptography;
using System.Text;

namespace CretFlow.Api.Access;

// The code that protects the first start: whoever creates the owner must have read it in the container log. It lives
// in memory only, so every start creates a new one, and it stops being valid once the owner exists.
internal sealed class SetupCode
{
    public const int Length = 16;
    public const int GroupLength = 4;

    // Digits and upper-case letters without the look-alikes 0, 1, I and O: 32 characters, so 16 of them hold 80 bits.
    public const string Alphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    private readonly byte[] _expected;
    private volatile bool _retired;

    public SetupCode()
        : this(RandomNumberGenerator.GetString(Alphabet, Length))
    {
    }

    private SetupCode(string code)
    {
        _expected = Encoding.ASCII.GetBytes(code);
        Display = string.Join('-', code.Chunk(GroupLength).Select(group => new string(group)));
    }

    // Four groups of four, for example K7QF-2MXP-9RTD-4HWN.
    public string Display { get; }

    // Case, spaces and the dashes between the groups do not matter. The comparison takes the same time for every
    // code of the right length; the length itself is no secret.
    public bool Matches(string? candidate)
    {
        if (_retired || candidate is null)
        {
            return false;
        }

        var normalized = Encoding.ASCII.GetBytes(Normalize(candidate));
        return CryptographicOperations.FixedTimeEquals(normalized, _expected);
    }

    public void Retire() => _retired = true;

    private static string Normalize(string candidate)
    {
        var normalized = new StringBuilder(candidate.Length);
        foreach (var character in candidate)
        {
            if (character != '-' && !char.IsWhiteSpace(character))
            {
                normalized.Append(char.ToUpperInvariant(character));
            }
        }

        return normalized.ToString();
    }
}
