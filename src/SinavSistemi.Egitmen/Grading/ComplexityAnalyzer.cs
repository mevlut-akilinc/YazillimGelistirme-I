using System.Globalization;
using System.Text;
using SinavSistemi.Shared.Code;
using SinavSistemi.Shared.Converters;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>Bir n değeri için ölçüm: en kısa süre (ms) ve en düşük tepe bellek (KB).</summary>
public record SizeMeasurement(int N, double TimeMs, double MemoryKb);

/// <summary>Analizin sonucu. Ölçülemediyse Time/Space null, Detail nedenini söyler.</summary>
public record ComplexityAnalysis(Complexity? Time, Complexity? Space, IReadOnlyList<SizeMeasurement> Points, string Detail);

/// <summary>
/// Final isterleri 5 ve 6: kodun zaman ve yer karmaşıklığını ÖLÇEREK bulur (kaynak koda bakmaz).
///
/// Yöntem:
///  1. Program bir kez "ısınma" için çalıştırılır (Windows Defender yeni exe'yi ilk açılışta tarar; bu süre ölçüme girmesin).
///  2. Her n için girdi şablondan üretilir, program <see cref="Repeats"/> kez çalıştırılır.
///     Süre: en kısa olanı alınır (diğer süreçlerin yarattığı gürültü sadece süreyi UZATIR, en kısa ölçüm en temizidir).
///     Bellek: Windows'un verdiği en yüksek fiziksel bellek (peak working set).
///  3. Bir n'de süre aşılırsa veya program çökerse daha büyük n'ler denenmez (daha da yavaş olurlar).
///  4. Ölçümler ComplexityFitter ile karmaşıklık sınıfına eşlenir.
///
/// Kısıt (rapora yazılmalı): ölçülen, PROGRAMIN TAMAMININ karmaşıklığıdır. n sayıyı okuyan her program en az O(n)
/// zaman harcar; ikili arama gibi O(log n) bir algoritma, girdiyi okuduğu için O(n) ölçülür. Beklenen karmaşıklık
/// bu gözle belirlenmelidir.
/// </summary>
public sealed class ComplexityAnalyzer
{
    public int Repeats { get; init; } = 3;
    public TimeSpan RunTimeout { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>Bir cevabın analizine ayrılan toplam süre; aşılırsa o ana kadarki ölçümlerle karar verilir.</summary>
    public TimeSpan TotalBudget { get; init; } = TimeSpan.FromSeconds(40);

    public async Task<ComplexityAnalysis> AnalyzeAsync(CompiledProgram program, Question q, CancellationToken ct = default)
    {
        int[] sizes;
        try { sizes = InputTemplate.ParseSizes(q.ComplexitySizes); }
        catch (FormatException ex) { return Fail("n listesi hatalı: " + ex.Message); }

        var template = q.InputTemplate ?? "";
        var points = new List<SizeMeasurement>();
        var log = new StringBuilder();
        var started = DateTime.UtcNow;

        try
        {
            await program.RunAsync(InputTemplate.Expand(template, sizes[0]), RunTimeout);   // ısınma, sonucu kullanılmaz

            foreach (int n in sizes)
            {
                ct.ThrowIfCancellationRequested();
                if (DateTime.UtcNow - started > TotalBudget)
                {
                    log.AppendLine($"n={n:N0}: toplam analiz süresi doldu, daha büyük n denenmedi");
                    break;
                }

                var input = InputTemplate.Expand(template, n);
                double bestMs = double.MaxValue, bestKb = double.MaxValue;
                string? stop = null;

                for (int r = 0; r < Repeats && stop is null; r++)
                {
                    var run = await program.RunAsync(input, RunTimeout);
                    if (run.TimedOut) stop = $"süre aşımı (>{RunTimeout.TotalSeconds:0} sn)";
                    else if (run.OutputTooLarge) stop = "çok fazla çıktı";
                    else if (run.ExitCode != 0) stop = $"program hata koduyla bitti ({run.ExitCode})";
                    else
                    {
                        bestMs = Math.Min(bestMs, run.Elapsed.TotalMilliseconds);
                        if (run.PeakMemoryBytes > 0) bestKb = Math.Min(bestKb, run.PeakMemoryBytes / 1024.0);
                    }
                }

                if (stop is not null)
                {
                    log.AppendLine($"n={n:N0}: {stop}, daha büyük n denenmedi");
                    break;
                }

                points.Add(new SizeMeasurement(n, bestMs, bestKb == double.MaxValue ? 0 : bestKb));
                log.AppendLine(string.Create(CultureInfo.GetCultureInfo("tr-TR"),
                    $"n={n:N0}: {bestMs:0.0} ms, {bestKb:N0} KB"));
            }
        }
        catch (FormatException ex) { return Fail("Girdi şablonu hatalı: " + ex.Message); }

        if (points.Count < ComplexityFitter.MinPoints)
        {
            log.AppendLine($"Yeterli ölçüm yok ({points.Count}/{ComplexityFitter.MinPoints}): karmaşıklık belirlenemedi.");
            return new ComplexityAnalysis(null, null, points, log.ToString().TrimEnd());
        }

        var time = ComplexityFitter.FitTime(points.Select(p => (p.N, p.TimeMs)).ToList());
        var space = points.Any(p => p.MemoryKb <= 0)
            ? null
            : ComplexityFitter.FitSpace(points.Select(p => (p.N, p.MemoryKb)).ToList());

        log.AppendLine($"Zaman: {Show(time?.Best)}  ({time?.Explanation ?? "ölçülemedi"})");
        log.AppendLine($"Yer:   {Show(space?.Best)}  ({space?.Explanation ?? "bellek okunamadı"})");
        return new ComplexityAnalysis(time?.Best, space?.Best, points, log.ToString().TrimEnd());

        ComplexityAnalysis Fail(string reason) => new(null, null, Array.Empty<SizeMeasurement>(), reason);
    }

    private static string Show(Complexity? c) => c is null ? "—" : EnumDisplayConverter.ToDisplay(c.Value);
}

/// <summary>Uydurma sonucu: seçilen sınıf ve adayların uyum değerleri (R²).</summary>
public record FitResult(Complexity Best, IReadOnlyDictionary<Complexity, double> RSquared, string Explanation);

/// <summary>
/// Ölçümleri (n, değer) bir karmaşıklık sınıfına eşler: en küçük kareler ile aday fonksiyon uydurma.
///
/// Her aday f için  değer ≈ a + b·f(n)  modeli kurulur (a ≥ 0, b > 0):
///   a = sabit maliyet (sürecin açılması, C kütüphanesinin belleği), b = büyüme katsayısı.
/// Hatası (artık kareler toplamı, RSS) en küçük olan aday kazanır.
///
/// Neden log-log eğimi değil? Eğim yöntemi (log değer ~ k·log n) sabit maliyeti modellemez. Windows'ta süreç
/// açılışı tek başına ~10–30 ms sürer; küçük n'lerde bu sabit, eğimi 0'a doğru çeker ve O(n) bir kod O(log n)
/// görünür. a terimi bu sabiti ayrıca yakaladığı için en küçük kareler daha güvenilirdir.
///
/// Sadelik kuralı: Daha basit bir adayın hatası en iyi hatanın (1 + <see cref="SimplicityTolerance"/>) katını
/// geçmiyorsa basit olan seçilir; şüphede öğrenci lehine karar verilir.
/// Neden gerekli: O(n) ile O(n log n) ölçümle en zor ayrılan çifttir (4.000 → 1.024.000 aralığında log n yalnızca
/// 12 → 20 değişir). Yapay veriyle (%3–8 gürültü) denendi: diğer sınıflar her toleransta güvenilir ayrılırken,
/// tolerans 0,15'te gerçek O(n) kodların ~%13–24'ü O(n log n) bulunuyordu (öğrenci haksız puan kaybeder);
/// 1,0'da bu ~%5–9'a iner, geniş n aralığıyla gerçek programlarda 18/18 kararlı ölçüldü.
/// Bedeli: gerçek O(n log n) kod sıkça O(n) raporlanır; beklenen O(n log n) ise puan değişmez.
/// </summary>
public static class ComplexityFitter
{
    public const int MinPoints = 3;
    public const double SimplicityTolerance = 1.0;

    /// <summary>En küçük ve en büyük n arasında süre bundan az artıyorsa O(1): ms cinsinden mutlak ve oransal eşik.</summary>
    public static readonly (double Absolute, double Relative) TimeFlatThreshold = (3.0, 0.15);
    /// <summary>
    /// Bellek bundan az artıyorsa O(1): KB. Windows sayfa boyutu 4 KB; 32 KB = 8 sayfa. Aynı programın tekrar
    /// ölçümlerinde gürültü ±8 KB görüldü. Daha yüksek eşik, süre aşımı yüzünden küçük n'lerde kalan
    /// O(n) bellekli kodu (16.000 int = 64 KB) O(1) gösteriyordu.
    /// </summary>
    public static readonly (double Absolute, double Relative) SpaceFlatThreshold = (32.0, 0.0);

    /// <summary>
    /// Tepe bellekteki ölçüm payı (KB). Windows, program kapanırken tepe belleğe ~430 KB ekler (ölçüldü: 408–432 KB; başka bilgisayarlar için 600 alındı).
    /// Büyük dizisini free() ile geri veren programda bu pay küçük n'lerde görünür, büyük n'lerde görünmez; düz başlayıp
    /// sonra artan eğri, O(n) bellekli doğru kodu O(n log n) gösteriyordu. Sapmaları bu payın içinde kalan aday ölçümle
    /// uyumlu sayılır ve sadelik kuralına göre en basiti seçilir.
    /// Bedeli: toplam artış ~0,6 MB'ı geçmiyorsa O(n) ile daha kötüsü ayrılamaz, O(n) denir (öğrenci lehine).
    /// </summary>
    public const double SpaceMeasurementSlack = 600.0;

    private static readonly Complexity[] TimeCandidates =
        { Complexity.OLogN, Complexity.ON, Complexity.ONLogN, Complexity.ON2, Complexity.ON3, Complexity.O2N };

    /// <summary>O(log n) yok: log n kadar bellek (ör. özyineleme yığını) 4 KB'lık sayfadan küçüktür, ölçülemez ve O(1) görünür.</summary>
    private static readonly Complexity[] SpaceCandidates = TimeCandidates.Where(c => c != Complexity.OLogN).ToArray();

    public static double F(Complexity c, double n) => c switch
    {
        Complexity.O1 => 1,
        Complexity.OLogN => Math.Log2(n),
        Complexity.ON => n,
        Complexity.ONLogN => n * Math.Log2(n),
        Complexity.ON2 => n * n,
        Complexity.ON3 => n * n * n,
        Complexity.O2N => Math.Pow(2, n),   // n > ~1000'de sonsuz olur → aday elenir
        _ => throw new ArgumentOutOfRangeException(nameof(c))
    };

    public static FitResult? FitTime(IReadOnlyList<(int N, double Ms)> points) => Fit(points, TimeFlatThreshold, TimeCandidates, slack: 0);

    public static FitResult? FitSpace(IReadOnlyList<(int N, double Kb)> points) => Fit(points, SpaceFlatThreshold, SpaceCandidates, SpaceMeasurementSlack);

    /// <param name="slack">Ölçüm payı: sapmalarının en büyüğü ile en küçüğü arasındaki fark bunu geçmeyen aday, uyumlu sayılır.</param>
    private static FitResult? Fit(
        IReadOnlyList<(int N, double Y)> points, (double Absolute, double Relative) flat, Complexity[] candidates, double slack)
    {
        if (points.Count < MinPoints) return null;

        double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        double growth = points[^1].Y - points[0].Y;
        double threshold = Math.Max(flat.Absolute, flat.Relative * minY);
        if (growth < threshold && maxY - minY < Math.Max(2 * threshold, slack))
            return new FitResult(Complexity.O1, new Dictionary<Complexity, double>(),
                string.Create(CultureInfo.InvariantCulture, $"artış {growth:0.#} < eşik {threshold:0.#}: sabit"));

        double meanY = points.Average(p => p.Y);
        double tss = points.Sum(p => (p.Y - meanY) * (p.Y - meanY));
        var rss = new Dictionary<Complexity, double>();
        var withinSlack = new HashSet<Complexity>();

        foreach (var c in candidates)
        {
            var f = points.Select(p => F(c, p.N)).ToArray();
            if (f.Any(v => double.IsInfinity(v) || double.IsNaN(v))) continue;
            var r = FitLine(f, points.Select(p => p.Y).ToArray());
            if (r is null) continue;
            rss[c] = r.Value.Rss;
            if (r.Value.Spread <= slack) withinSlack.Add(c);
        }

        if (rss.Count == 0)   // hiçbir artan eğri uymadı (ölçümler azalıyor): sabit kabul et
            return new FitResult(Complexity.O1, new Dictionary<Complexity, double>(), "artan eğri uymadı: sabit");

        double best = rss.Values.Min();
        var chosen = rss.Where(kv => kv.Value <= best * (1 + SimplicityTolerance) + 1e-12 || withinSlack.Contains(kv.Key))
                        .OrderBy(kv => kv.Key)     // enum sırası = basitten karmaşığa
                        .First().Key;

        var r2 = rss.ToDictionary(kv => kv.Key, kv => tss > 0 ? 1 - kv.Value / tss : 1);
        var explanation = string.Join(", ", r2.OrderByDescending(kv => kv.Value).Take(3)
            .Select(kv => string.Create(CultureInfo.InvariantCulture,
                $"{EnumDisplayConverter.ToDisplay(kv.Key)} R²={kv.Value:0.000}")));
        return new FitResult(chosen, r2, explanation);
    }

    /// <summary>
    /// y ≈ a + b·f en küçük kareler, a ≥ 0 ve b > 0 kısıtlı. RSS ve sapmaların aralığını (en büyük − en küçük) döner;
    /// b ≤ 0 ise (eğri azalıyor) null.
    /// Serbest çözümde a &lt; 0 çıkarsa kısıtlı en iyi çözüm a = 0 sınırındadır: y ≈ b·f.
    /// f değerleri çok büyük olabildiği için (n³) hesap f/max(f) ölçeğinde yapılır.
    /// </summary>
    private static (double Rss, double Spread)? FitLine(double[] f, double[] y)
    {
        double scale = f.Max();
        if (scale <= 0) return null;
        var x = f.Select(v => v / scale).ToArray();

        int k = x.Length;
        double mx = x.Average(), my = y.Average();
        double sxx = 0, sxy = 0;
        for (int i = 0; i < k; i++) { sxx += (x[i] - mx) * (x[i] - mx); sxy += (x[i] - mx) * (y[i] - my); }
        if (sxx <= 0) return null;

        double b = sxy / sxx, a = my - b * mx;
        if (a < 0)
        {
            double xx = x.Sum(v => v * v), xy = x.Zip(y, (u, v) => u * v).Sum();
            a = 0;
            b = xy / xx;
        }
        if (b <= 0) return null;

        var errors = x.Zip(y, (u, v) => v - (a + b * u)).ToArray();
        return (errors.Sum(e => e * e), errors.Max() - errors.Min());
    }
}
