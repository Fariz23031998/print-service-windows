using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace PrintService.Rendering;

public static class BarcodeImage
{
    // Proportions match RegosWholeSale's python-barcode output (0.28 mm modules, 4.5 mm bars,
    // ~1 mm quiet zone and 1 mm top/bottom margin) so template object-fit layouts stay identical.
    public const int ModulePx = 3;
    public const int QuietModules = 4;
    public const int BarHeightPx = 48;
    public const int MarginPx = 11;
    private const int MaxCacheEntries = 512;

    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    private static readonly string[] EanL =
    [
        "0001101", "0011001", "0010011", "0111101", "0100011",
        "0110001", "0101111", "0111011", "0110111", "0001011",
    ];

    private static readonly string[] EanParity =
    [
        "LLLLLL", "LLGLGG", "LLGGLG", "LLGGGL", "LGLLGG",
        "LGGLLG", "LGGGLG", "LGLGGL", "LGLGLG", "LGGLGL",
    ];

    public static readonly string[] Code128Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    private const int StartB = 104;
    private const int StartC = 105;
    private const int CodeB = 100;
    private const int CodeC = 99;
    private const int Stop = 106;

    /// <summary>EAN-13 for valid 13-digit codes, otherwise Code 128. Empty when not encodable.</summary>
    public static string ToPngDataUri(string? value)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0) return "";
        if (Cache.TryGetValue(text, out var cached)) return cached;

        var modules = IsValidEan13(text) ? EncodeEan13(text) : EncodeCode128(text);
        var uri = modules is null
            ? ""
            : "data:image/png;base64," + Convert.ToBase64String(RenderPng(modules));

        if (Cache.Count >= MaxCacheEntries) Cache.Clear();
        Cache[text] = uri;
        return uri;
    }

    public static bool IsValidEan13(string text)
    {
        if (text.Length != 13 || !text.All(char.IsAsciiDigit)) return false;
        return Ean13CheckDigit(text.AsSpan(0, 12)) == text[12] - '0';
    }

    internal static int Ean13CheckDigit(ReadOnlySpan<char> first12)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            var digit = first12[i] - '0';
            sum += i % 2 == 0 ? digit : digit * 3;
        }
        return (10 - sum % 10) % 10;
    }

    /// <summary>Module string ('1' = bar, '0' = space) without quiet zone.</summary>
    public static string EncodeEan13(string digits)
    {
        var parity = EanParity[digits[0] - '0'];
        var sb = new StringBuilder(95);
        sb.Append("101");
        for (var i = 1; i <= 6; i++)
        {
            var l = EanL[digits[i] - '0'];
            sb.Append(parity[i - 1] == 'L' ? l : Reverse(Invert(l)));
        }
        sb.Append("01010");
        for (var i = 7; i <= 12; i++)
        {
            sb.Append(Invert(EanL[digits[i] - '0']));
        }
        sb.Append("101");
        return sb.ToString();
    }

    /// <summary>Module string for Code 128 (B with C runs for digit pairs), or null if not encodable.</summary>
    public static string? EncodeCode128(string text)
    {
        var codes = Code128Values(text);
        if (codes is null) return null;
        var sb = new StringBuilder();
        foreach (var code in codes)
        {
            var pattern = Code128Patterns[code];
            for (var i = 0; i < pattern.Length; i++)
            {
                sb.Append(i % 2 == 0 ? '1' : '0', pattern[i] - '0');
            }
        }
        return sb.ToString();
    }

    public static List<int>? Code128Values(string text)
    {
        foreach (var ch in text)
        {
            if (ch < 32 || ch > 126) return null;
        }

        var codes = new List<int>();
        var i = 0;
        var leadingDigits = DigitRun(text, 0);
        var inC = leadingDigits >= 4 && leadingDigits % 2 == 0;
        codes.Add(inC ? StartC : StartB);

        while (i < text.Length)
        {
            if (inC)
            {
                if (DigitRun(text, i) >= 2)
                {
                    codes.Add((text[i] - '0') * 10 + (text[i + 1] - '0'));
                    i += 2;
                    continue;
                }
                codes.Add(CodeB);
                inC = false;
                continue;
            }

            var run = DigitRun(text, i);
            var atEnd = i + run == text.Length;
            if (run >= 4 && (atEnd || run >= 6))
            {
                if (run % 2 == 1)
                {
                    codes.Add(text[i] - 32);
                    i++;
                }
                codes.Add(CodeC);
                inC = true;
                continue;
            }

            codes.Add(text[i] - 32);
            i++;
        }

        var checksum = codes[0];
        for (var k = 1; k < codes.Count; k++) checksum += codes[k] * k;
        codes.Add(checksum % 103);
        codes.Add(Stop);
        return codes;
    }

    private static int DigitRun(string text, int start)
    {
        var end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end])) end++;
        return end - start;
    }

    private static string Invert(string bits)
        => string.Create(bits.Length, bits, (span, src) =>
        {
            for (var i = 0; i < src.Length; i++) span[i] = src[i] == '1' ? '0' : '1';
        });

    private static string Reverse(string bits)
    {
        var chars = bits.ToCharArray();
        Array.Reverse(chars);
        return new string(chars);
    }

    internal static byte[] RenderPng(string modules)
    {
        var width = (modules.Length + QuietModules * 2) * ModulePx;
        var height = BarHeightPx + MarginPx * 2;
        var stride = (width + 7) / 8;

        var bar = new byte[stride];
        Array.Fill(bar, (byte)0xFF);
        for (var m = 0; m < modules.Length; m++)
        {
            if (modules[m] != '1') continue;
            var x0 = (QuietModules + m) * ModulePx;
            for (var x = x0; x < x0 + ModulePx; x++)
            {
                bar[x >> 3] &= (byte)~(0x80 >> (x & 7));
            }
        }
        var blank = new byte[stride];
        Array.Fill(blank, (byte)0xFF);

        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(y >= MarginPx && y < MarginPx + BarHeightPx ? bar : blank);
            }
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 1; // bit depth
        ihdr[9] = 0; // grayscale
        WriteChunk(png, "IHDR", ihdr);
        WriteChunk(png, "IDAT", raw.ToArray());
        WriteChunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        Encoding.ASCII.GetBytes(type, header[4..]);
        stream.Write(header);
        stream.Write(data);
        var crc = Crc32(header[4..], data);
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, crc);
        stream.Write(tail);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
