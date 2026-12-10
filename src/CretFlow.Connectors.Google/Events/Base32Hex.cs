using System.Buffers;

namespace CretFlow.Connectors.Google.Events;

// RFC 4648 base32hex in lower case without padding: the alphabet of Google's event ids.
internal static class Base32Hex
{
    public const string Alphabet = "0123456789abcdefghijklmnopqrstuv";

    public static readonly SearchValues<char> Characters = SearchValues.Create(Alphabet);

    public static string Encode(ReadOnlySpan<byte> bytes)
    {
        var characters = new char[((bytes.Length * 8) + 4) / 5];
        var buffer = 0;
        var bits = 0;
        var next = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                characters[next++] = Alphabet[(buffer >> bits) & 31];
            }
        }

        if (bits > 0)
        {
            characters[next] = Alphabet[(buffer << (5 - bits)) & 31];
        }

        return new string(characters);
    }
}
