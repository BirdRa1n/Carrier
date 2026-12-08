namespace Carrier.Core.Messaging.Erasure;

/// <summary>Arithmetic in GF(2⁸) with the polynomial x⁸ + x⁴ + x³ + x² + 1 (0x11D).</summary>
public static class Gf256
{
    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];

    static Gf256()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            Exp[i] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
            {
                x ^= 0x11D;
            }
        }

        for (int i = 255; i < 512; i++)
        {
            Exp[i] = Exp[i - 255];
        }
    }

    public static byte Mul(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    public static byte Inv(byte a)
    {
        if (a == 0)
        {
            throw new DivideByZeroException("0 has no inverse in GF(2^8).");
        }

        return Exp[255 - Log[a]];
    }

    /// <summary><paramref name="target"/> ^= <paramref name="factor"/> · <paramref name="source"/>, byte by byte.</summary>
    public static void MulAdd(Span<byte> target, ReadOnlySpan<byte> source, byte factor)
    {
        if (factor == 0)
        {
            return;
        }

        int logFactor = Log[factor];
        for (int i = 0; i < target.Length; i++)
        {
            byte s = source[i];
            if (s != 0)
            {
                target[i] ^= Exp[Log[s] + logFactor];
            }
        }
    }
}

/// <summary>
/// Systematic Reed-Solomon code with a Cauchy matrix over GF(2⁸) (PROTOCOL.md §5.7). Symbol
/// <c>esi &lt; K</c> is source symbol <c>S[esi]</c>; repair symbol <c>e ≥ K</c> is
/// <c>Σ inv(e ⊕ j) · S[j]</c>. Any K distinct symbols rebuild the layer.
/// </summary>
public static class CauchyCode
{
    public const int SymbolSize = 214;

    /// <summary>Symbols per layer, source and repair together (<c>esi</c> is a byte).</summary>
    public const int MaxSymbols = 256;

    /// <summary>Largest layer: 255 source symbols.</summary>
    public const int MaxLayerLength = 255 * SymbolSize;

    public static int SourceCount(int layerLength) => (layerLength + SymbolSize - 1) / SymbolSize;

    /// <summary>Splits <paramref name="layer"/> into K symbols, the last one padded with zeros.</summary>
    public static byte[][] SourceSymbols(ReadOnlySpan<byte> layer)
    {
        if (layer.Length is 0 or > MaxLayerLength)
        {
            throw new ArgumentOutOfRangeException(nameof(layer), $"A layer holds 1 to {MaxLayerLength} bytes.");
        }

        int k = SourceCount(layer.Length);
        var symbols = new byte[k][];
        for (int i = 0; i < k; i++)
        {
            symbols[i] = new byte[SymbolSize];
            ReadOnlySpan<byte> chunk = layer[(i * SymbolSize)..Math.Min(layer.Length, (i + 1) * SymbolSize)];
            chunk.CopyTo(symbols[i]);
        }

        return symbols;
    }

    /// <summary>The coefficients that produce symbol <paramref name="esi"/> from the K source symbols.</summary>
    public static byte[] Row(int esi, int k)
    {
        var row = new byte[k];
        if (esi < k)
        {
            row[esi] = 1;
            return row;
        }

        for (int j = 0; j < k; j++)
        {
            row[j] = Gf256.Inv((byte)(esi ^ j));
        }

        return row;
    }

    public static byte[] Symbol(byte[][] source, int esi)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(esi);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(esi, MaxSymbols);

        if (esi < source.Length)
        {
            return (byte[])source[esi].Clone();
        }

        byte[] row = Row(esi, source.Length);
        var symbol = new byte[SymbolSize];
        for (int j = 0; j < source.Length; j++)
        {
            Gf256.MulAdd(symbol, source[j], row[j]);
        }

        return symbol;
    }
}

/// <summary>Collects symbols of one layer and rebuilds it once K distinct symbols arrived.</summary>
public sealed class CauchyDecoder
{
    private readonly Dictionary<int, byte[]> _symbols = [];

    public CauchyDecoder(int layerLength)
    {
        if (layerLength is <= 0 or > CauchyCode.MaxLayerLength)
        {
            throw new ArgumentOutOfRangeException(nameof(layerLength));
        }

        LayerLength = layerLength;
        K = CauchyCode.SourceCount(layerLength);
    }

    public int LayerLength { get; }

    public int K { get; }

    public int Count => _symbols.Count;

    public bool CanDecode => _symbols.Count >= K;

    /// <summary>Symbols still needed (0 once decodable).</summary>
    public int Needed => Math.Max(0, K - _symbols.Count);

    /// <summary>Adds a symbol; returns <c>false</c> for one already held or once the layer is decodable.</summary>
    public bool Add(int esi, ReadOnlySpan<byte> symbol)
    {
        if (CanDecode || esi is < 0 or >= CauchyCode.MaxSymbols || symbol.Length != CauchyCode.SymbolSize || _symbols.ContainsKey(esi))
        {
            return false;
        }

        _symbols[esi] = symbol.ToArray();
        return true;
    }

    /// <summary>Gaussian elimination over GF(2⁸) on K of the symbols held.</summary>
    public byte[] Decode()
    {
        if (!CanDecode)
        {
            throw new InvalidOperationException($"{Count} of {K} symbols.");
        }

        int k = K;
        List<int> esis = [.. _symbols.Keys.Order().Take(k)];
        var coefficients = new byte[k][];
        var data = new byte[k][];
        for (int r = 0; r < k; r++)
        {
            coefficients[r] = CauchyCode.Row(esis[r], k);
            data[r] = (byte[])_symbols[esis[r]].Clone();
        }

        for (int col = 0; col < k; col++)
        {
            int pivot = col;
            while (coefficients[pivot][col] == 0)
            {
                pivot++;
            }

            (coefficients[col], coefficients[pivot]) = (coefficients[pivot], coefficients[col]);
            (data[col], data[pivot]) = (data[pivot], data[col]);

            byte inv = Gf256.Inv(coefficients[col][col]);
            Scale(coefficients[col], inv);
            Scale(data[col], inv);

            for (int r = 0; r < k; r++)
            {
                byte factor = coefficients[r][col];
                if (r != col && factor != 0)
                {
                    Gf256.MulAdd(coefficients[r], coefficients[col], factor);
                    Gf256.MulAdd(data[r], data[col], factor);
                }
            }
        }

        var layer = new byte[LayerLength];
        for (int r = 0; r < k; r++)
        {
            int offset = r * CauchyCode.SymbolSize;
            data[r].AsSpan(0, Math.Min(CauchyCode.SymbolSize, LayerLength - offset)).CopyTo(layer.AsSpan(offset));
        }

        return layer;
    }

    private static void Scale(byte[] row, byte factor)
    {
        for (int i = 0; i < row.Length; i++)
        {
            row[i] = Gf256.Mul(row[i], factor);
        }
    }
}
