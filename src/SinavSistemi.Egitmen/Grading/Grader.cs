using System.Text.RegularExpressions;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>Tek bir sorunun puanlama sonucu.</summary>
public record QuestionGrade(
    int QuestionId,
    QuestionType Type,
    int MaxPoints,
    int EarnedPoints,
    bool IsCorrect,
    bool IsPending);

/// <summary>
/// Bir öğrencinin sınav sonucu. MaxPoints sınavın TÜM sorularını kapsar (bekleyenler dahil);
/// PendingCount > 0 ise puan geçicidir, bekleyen sorular puanlanınca artabilir.
/// </summary>
public record GradeResult(
    int EarnedPoints,
    int MaxPoints,
    int CorrectCount,
    int GradedCount,
    int PendingCount,
    IReadOnlyList<QuestionGrade> Details)
{
    /// <summary>100 üzerinden puan.</summary>
    public double Percentage => ToPercentage(EarnedPoints, MaxPoints);

    public static double ToPercentage(int earned, int max) => max == 0 ? 0 : Math.Round(earned * 100.0 / max, 1);
}

/// <summary>
/// Çoktan seçmeli ve klasik soruları cevap anahtarına göre puanlar (vize isteri 7),
/// kodlama sorularını sunucudaki test sonucuna göre puanlar (final isteri 4).
///
/// Kodlama sorusunun sonucu yoksa (teslim yeni alındı, kod arka planda değerlendiriliyor) veya
/// gcc sunucuda çalıştırılamadıysa soru "beklemede" işaretlenir: şimdilik 0 puan katar ama
/// en yüksek puana dahildir. (Dahil edilmeseydi kalan soruların hepsini bilen öğrenci 100 almış görünürdü.)
/// </summary>
public static class Grader
{
    /// <summary>Klasik soruda birden fazla kabul edilen cevabı ayırır. Ör: "free;free()"</summary>
    public const char AnswerSeparator = ';';

    /// <param name="codeResults">
    /// Soru id → CodeEvaluator sonucu. null ise tüm kodlama soruları beklemede kalır
    /// (teslim anındaki ilk, hızlı puanlama).
    /// </param>
    public static GradeResult Grade(Exam exam, IReadOnlyList<StudentAnswer> answers,
                                    IReadOnlyDictionary<int, CodeRunResult>? codeResults = null)
    {
        // Cevaplar ağdan geldiği için aynı soruya birden fazla kayıt olabilir; sonuncusu geçerli sayılır.
        // (ToDictionary bu durumda ArgumentException fırlatırdı.)
        var byQuestion = answers
            .GroupBy(a => a.QuestionId)
            .ToDictionary(g => g.Key, g => g.Last());
        var details = new List<QuestionGrade>();

        foreach (var eq in exam.Questions.OrderBy(q => q.Order))
        {
            var q = eq.Question;
            byQuestion.TryGetValue(q.Id, out var answer);

            if (q.Type == QuestionType.Kodlama)
            {
                CodeRunResult? run = null;
                codeResults?.TryGetValue(q.Id, out run);
                details.Add(GradeCoding(exam, q, eq.Points, run));
                continue;
            }

            bool correct = q.Type switch
            {
                QuestionType.CoktanSecmeli => IsMultipleChoiceCorrect(q, answer),
                QuestionType.Klasik => IsClassicCorrect(q, answer),
                _ => false
            };

            details.Add(new QuestionGrade(q.Id, q.Type, eq.Points, correct ? eq.Points : 0, correct, IsPending: false));
        }

        var graded = details.Where(d => !d.IsPending).ToList();
        return new GradeResult(
            EarnedPoints: graded.Sum(d => d.EarnedPoints),
            MaxPoints: details.Sum(d => d.MaxPoints),
            CorrectCount: graded.Count(d => d.IsCorrect),
            GradedCount: graded.Count,
            PendingCount: details.Count - graded.Count,
            Details: details);
    }

    /// <summary>
    /// Kodlama puanı (final isteri 7, puan ağırlıkları eğitmenin):
    ///   karmaşıklık ölçüldüyse:  puan × geçen test oranı × (test ağırlığı + karmaşıklık ağırlığı × uyum)
    ///   ölçülmediyse:            puan × geçen test oranı
    /// Uyum (0–1): beklenen her karmaşıklık (zaman, yer) için ölçülen ≤ beklenen ise 1, değilse 0; ortalaması.
    /// Beklenenden İYİ (ör. beklenen O(n²), ölçülen O(n)) tam puan alır.
    /// Karmaşıklık payı da geçen test oranıyla çarpılır: yanlış çalışan hızlı kod (boş main gibi) karmaşıklık puanı almaz.
    /// Tüm testleri geçen cevap "doğru" sayılır (karmaşıklık uyumsuz olsa bile; doğru sayısı = doğruluk).
    /// </summary>
    private static QuestionGrade GradeCoding(Exam exam, Question q, int points, CodeRunResult? run)
    {
        if (run is null || run.RunnerFailed)
            return new QuestionGrade(q.Id, q.Type, points, 0, false, IsPending: true);

        int earned = CodingPoints(exam, q, points, run);
        bool allPassed = run.Compiled && run.TotalTests > 0 && run.PassedTests == run.TotalTests;
        return new QuestionGrade(q.Id, q.Type, points, earned, allPassed, IsPending: false);
    }

    /// <summary>Kodlama sorusunun puanı (formül: GradeCoding açıklaması). Öğrenci raporu da puanı bununla açıklar.</summary>
    public static int CodingPoints(Exam exam, Question q, int points, CodeRunResult run)
    {
        double factor = run.PassRatio;
        if (run.ComplexityAnalyzed)
        {
            var (wTest, wComplexity) = NormalizedWeights(exam);
            factor *= wTest + wComplexity * ComplexityFit(q, run);
        }
        return (int)Math.Round(points * factor, MidpointRounding.AwayFromZero);
    }

    /// <summary>Ölçülen, beklenen kadar iyi veya daha iyi mi? Ölçülemeyen (null) uymaz.</summary>
    public static bool MeetsExpectation(Complexity expected, Complexity? measured) => measured is Complexity m && m <= expected;

    /// <summary>Karmaşıklık uyumu 0–1. Ölçülemeyen (null) karmaşıklık uyumsuz sayılır.</summary>
    public static double ComplexityFit(Question q, CodeRunResult run)
    {
        var checks = new List<bool>();
        if (q.ExpectedTimeComplexity is Complexity t) checks.Add(MeetsExpectation(t, run.MeasuredTime));
        if (q.ExpectedSpaceComplexity is Complexity s) checks.Add(MeetsExpectation(s, run.MeasuredSpace));
        return checks.Count == 0 ? 1 : checks.Count(c => c) / (double)checks.Count;
    }

    /// <summary>Ağırlıkların toplamı 1 değilse orantılanır; ikisi de 0 ise tamamı teste verilir.</summary>
    public static (double Test, double Complexity) NormalizedWeights(Exam exam)
    {
        double t = Math.Max(0, exam.TestCaseWeight), c = Math.Max(0, exam.ComplexityWeight);
        return t + c <= 0 ? (1, 0) : (t / (t + c), c / (t + c));
    }

    /// <summary>Seçilen şık, cevap anahtarındaki doğru şık mı?</summary>
    private static bool IsMultipleChoiceCorrect(Question q, StudentAnswer? a)
    {
        if (a?.SelectedOptionId is not int selected) return false;
        var correctOption = q.Options.FirstOrDefault(o => o.IsCorrect);
        return correctOption is not null && correctOption.Id == selected;
    }

    /// <summary>Öğrencinin cevabı, anahtardaki kabul edilen cevaplardan biriyle eşleşiyor mu?</summary>
    private static bool IsClassicCorrect(Question q, StudentAnswer? a)
    {
        if (string.IsNullOrWhiteSpace(a?.Text) || string.IsNullOrWhiteSpace(q.ExpectedAnswer)) return false;

        var given = Normalize(a.Text);
        return q.ExpectedAnswer
            .Split(AnswerSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(key => Normalize(key) == given);
    }

    /// <summary>Baştaki/sondaki boşluk, çoklu boşluk ve büyük/küçük harf farkını yok sayar.</summary>
    public static string Normalize(string s)
        => Regex.Replace(s.Trim(), @"\s+", " ").ToLowerInvariant();
}