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

    // The bytes of a text Encode wrote for exactly the given number of bytes; null for any other text.
    public static byte[]? Decode(string text, int byteCount)
    {
        if (text.Length != ((byteCount * 8) + 4) / 5)
        {
            return null;
        }

        var bytes = new byte[byteCount];
        var buffer = 0;
        var bits = 0;
        var next = 0;
        foreach (var character in text)
        {
            var value = Alphabet.IndexOf(character, StringComparison.Ordinal);
            if (value < 0)
            {
                return null;
            }

            buffer = ((buffer << 5) | value) & 0xFFFF;
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                if (next < byteCount)
                {
                    bytes[next++] = (byte)(buffer >> bits);
                }
            }
        }

        // The padding bits of the last character are zero in what Encode wrote.
        return (buffer & ((1 << bits) - 1)) == 0 ? bytes : null;
    }
}
