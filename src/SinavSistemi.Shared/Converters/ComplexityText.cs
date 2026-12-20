using SinavSistemi.Shared.Models;

namespace SinavSistemi.Shared.Converters;

/// <summary>Karmaşıklık değerlerini ekranda gösterilecek metne çevirir.</summary>
public static class ComplexityText
{
    public static string? ToDisplay(Complexity? c) => c is null ? null : EnumDisplayConverter.ToDisplay(c.Value);

    /// <summary>
    /// "ONLogN, ON2" (veritabanındaki enum adları, virgülle) → "O(n log n), O(n²)".
    /// Tanınmayan parça ("?" = ölçülemedi) olduğu gibi kalır. null/boş → null.
    /// </summary>
    public static string? ToDisplayList(string? names)
    {
        if (string.IsNullOrWhiteSpace(names)) return null;
        return string.Join(", ", names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => Enum.TryParse<Complexity>(n, out var c) ? EnumDisplayConverter.ToDisplay(c) : n));
    }
}
