using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SinavSistemi.Shared.Code;

/// <summary>
/// Karmaşıklık analizinde, verilen n için programın standart girdisini üretir.
///
/// Şablon düz metindir; içindeki yer tutucular değiştirilir:
///   {n}                 n sayısının kendisi
///   {dizi}              n tane rastgele tam sayı (1..1000000), boşlukla ayrılmış
///   {dizi:min:max}      n tane rastgele tam sayı, verilen aralıkta
///   {sirali}            n tane artan sırada sayı  ({sirali:min:max} de olur)
///   {ters}              n tane azalan sırada sayı ({ters:min:max} de olur)
///   {metin}             n uzunlukta rastgele küçük harf dizgesi
///   {sayi:min:max}      tek bir rastgele sayı (ör. aranacak değer)
/// "\n" yazmak da satır sonu demektir (çok satırlı kutuda Enter ile de yazılabilir).
///
/// Rastgelelik n'den türetilen sabit tohumla üretilir: aynı n için her öğrenci AYNI girdiyi alır (adil ölçüm),
/// ve aynı teslim yeniden değerlendirilirse aynı sonuç çıkar.
/// </summary>
public static partial class InputTemplate
{
    /// <summary>
    /// Eğitmen n listesi vermezse kullanılır. İkişer katlanır ve geniş bir aralığı (×256) kapsar: O(n) ile O(n log n)
    /// ancak geniş aralıkta ayrılabilir (log n yalnızca 12 → 20 değişir). O(n²) kodlar büyük n'de süre aşımına
    /// uğrar ve orada durulur; doğrusal kodlar 1 milyonda bile ~0,3 sn sürer.
    /// </summary>
    public static readonly int[] DefaultSizes = { 4_000, 8_000, 16_000, 32_000, 64_000, 128_000, 256_000, 512_000, 1_024_000 };

    public const int MinSizeCount = 3;
    public const int MaxSizeCount = 12;
    public const int MaxSize = 5_000_000;

    [GeneratedRegex(@"\{(?<name>[a-zçğıöşü]+)(?::(?<min>-?\d+):(?<max>-?\d+))?\}", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
        { "n", "dizi", "sirali", "ters", "metin", "sayi" };

    /// <summary>Şablonu n için açar. Bilinmeyen yer tutucu veya hatalı aralıkta FormatException.</summary>
    public static string Expand(string template, int n)
    {
        var rng = new Random(unchecked(n * 7919 + 17));
        var text = template.Replace("\\n", "\n").Replace("\r\n", "\n");

        return Placeholder().Replace(text, m =>
        {
            var name = m.Groups["name"].Value.ToLowerInvariant();
            bool hasRange = m.Groups["min"].Success;
            long min = hasRange ? long.Parse(m.Groups["min"].Value, CultureInfo.InvariantCulture) : 1;
            long max = hasRange ? long.Parse(m.Groups["max"].Value, CultureInfo.InvariantCulture) : 1_000_000;
            if (min > max) throw new FormatException($"{m.Value}: en küçük değer en büyükten büyük olamaz.");

            return name switch
            {
                "n" when !hasRange => n.ToString(CultureInfo.InvariantCulture),
                "dizi" => Join(Numbers(rng, n, min, max)),
                "sirali" => Join(Numbers(rng, n, min, max).Order()),
                "ters" => Join(Numbers(rng, n, min, max).OrderDescending()),
                "metin" when !hasRange => RandomLetters(rng, n),
                "sayi" => rng.NextInt64(min, max + 1).ToString(CultureInfo.InvariantCulture),
                _ => throw new FormatException($"Bilinmeyen yer tutucu: {m.Value}")
            };
        });
    }

    /// <summary>Şablon geçerli mi? Geçerliyse null, değilse kullanıcıya gösterilecek hata.</summary>
    public static string? Validate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;   // boş = analiz yok, geçerli

        // Yer tutucuya benzeyen ama tanınmayan ({diz}, {n:1:5} gibi) her şey hata
        foreach (Match m in Regex.Matches(template, @"\{[^{}]*\}"))
        {
            var p = Placeholder().Match(m.Value);
            if (!p.Success || p.Length != m.Length || !Known.Contains(p.Groups["name"].Value))
                return $"Bilinmeyen yer tutucu: {m.Value}. Kullanılabilenler: {{n}} {{dizi}} {{sirali}} {{ters}} {{metin}} {{sayi:min:max}}";
        }
        if (!Placeholder().IsMatch(template))
            return "Şablonda en az bir yer tutucu olmalı (ör. {n} ve {dizi}); yoksa her n için girdi aynı olur.";

        try { Expand(template, 5); }
        catch (FormatException ex) { return ex.Message; }
        return null;
    }

    /// <summary>"1000, 2000,4000" → [1000, 2000, 4000]. Boşsa DefaultSizes. Hatalıysa FormatException.</summary>
    public static int[] ParseSizes(string? sizes)
    {
        if (string.IsNullOrWhiteSpace(sizes)) return DefaultSizes;

        var parts = sizes.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var list = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part.Replace(".", "").Replace("_", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                || n < 1 || n > MaxSize)
                throw new FormatException($"n değeri hatalı: \"{part}\" (1 ile {MaxSize:N0} arasında tam sayı olmalı).");
            list.Add(n);
        }

        var result = list.Distinct().Order().ToArray();
        if (result.Length < MinSizeCount || result.Length > MaxSizeCount)
            throw new FormatException($"{MinSizeCount} ile {MaxSizeCount} arasında farklı n değeri girin (şu an {result.Length}).");
        return result;
    }

    /// <summary>ParseSizes'ın hata mesajı veya null.</summary>
    public static string? ValidateSizes(string? sizes)
    {
        try { ParseSizes(sizes); return null; }
        catch (FormatException ex) { return ex.Message; }
    }

    private static IEnumerable<long> Numbers(Random rng, int n, long min, long max)
    {
        var a = new long[n];
        for (int i = 0; i < n; i++) a[i] = rng.NextInt64(min, max + 1);
        return a;
    }

    private static string Join(IEnumerable<long> numbers)
        => string.Join(' ', numbers.Select(x => x.ToString(CultureInfo.InvariantCulture)));

    private static string RandomLetters(Random rng, int n)
    {
        var sb = new StringBuilder(n);
        for (int i = 0; i < n; i++) sb.Append((char)('a' + rng.Next(26)));
        return sb.ToString();
    }
}
