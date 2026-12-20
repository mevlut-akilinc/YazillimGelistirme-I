using System.Globalization;
using SinavSistemi.Shared.Converters;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>Beklenen ile ölçülen karmaşıklığın karşılaştırması. IsOk null ise karşılaştırma yapılamadı.</summary>
public record ComplexityComparison(string Expected, string Measured, string Verdict, bool? IsOk);

/// <summary>Öğrenci raporunda bir soru: cevap, puan ve (kodlamada) derleme + test + karmaşıklık sonucu.</summary>
public record QuestionReport(
    int Order,
    QuestionType Type,
    string Text,
    string StatusText,
    bool? IsCorrect,          // null: henüz puanlanmadı
    int? EarnedPoints,
    int MaxPoints,
    string GivenAnswer,
    string? ExpectedAnswer)
{
    // Yalnızca kodlama
    public string? Code { get; init; }
    public string? TestText { get; init; }
    /// <summary>Derlendiyse test satırları, derlenmediyse gcc'nin hata mesajı.</summary>
    public string? Output { get; init; }
    public ComplexityComparison? Time { get; init; }
    public ComplexityComparison? Space { get; init; }
    /// <summary>Her n için süre/bellek ve uydurulan eğriler.</summary>
    public string? AnalysisDetail { get; init; }
    public string? Formula { get; init; }

    public bool IsCoding => Type == QuestionType.Kodlama;
    public string PointsText => $"{(EarnedPoints is int p ? p.ToString() : "—")} / {MaxPoints}";
}

/// <summary>Sınıf raporunda bir soru. Oranlar yalnızca puanlanmış cevaplardan hesaplanır; hiç yoksa "—".</summary>
public record QuestionStats(
    int Order,
    QuestionType Type,
    string Text,
    int PendingCount,
    string CorrectText,
    string AverageText)
{
    // Yalnızca kodlama
    public string CompiledText { get; init; } = "—";
    public string TestRateText { get; init; } = "—";
    public string ExpectedTime { get; init; } = "—";
    public string ExpectedSpace { get; init; } = "—";
    /// <summary>Ölçülen sınıflar ve öğrenci sayıları: "O(n): 5 · O(n²): 2".</summary>
    public string TimeDistribution { get; init; } = "—";
    public string SpaceDistribution { get; init; } = "—";
    /// <summary>Beklenen karmaşıklığa uyan / ölçülen öğrenci.</summary>
    public string TimeFitText { get; init; } = "—";
    public string SpaceFitText { get; init; } = "—";

    public bool IsCoding => Type == QuestionType.Kodlama;
}

/// <summary>
/// Kayıtlı teslimlerden karmaşıklık raporu (final isteri 7) ve sınıf istatistikleri (final isteri 8) üretir.
/// Hiçbir şeyi yeniden puanlamaz: puanlar ve ölçümler kaydedildiği gibi gösterilir.
/// </summary>
public static class ReportBuilder
{
    private const string None = "—";
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    // ------------------------------------------------------------------ tek öğrenci

    public static IReadOnlyList<QuestionReport> ForSubmission(Exam exam, Submission submission)
    {
        var answers = submission.Answers.ToDictionary(a => a.QuestionId);
        return exam.Questions.OrderBy(eq => eq.Order)
            .Select(eq => BuildQuestion(exam, eq, answers.GetValueOrDefault(eq.Question.Id)))
            .ToList();
    }

    private static QuestionReport BuildQuestion(Exam exam, ExamQuestion eq, StudentAnswer? a)
    {
        var q = eq.Question;
        bool pending = a?.IsPending ?? false;
        var run = a?.CodeResult;

        string given = q.Type switch
        {
            QuestionType.CoktanSecmeli => OptionText(q.Options.FirstOrDefault(o => o.Id == a?.SelectedOptionId)),
            QuestionType.Klasik => a?.Text ?? "",
            _ => a?.Code ?? ""
        };
        string? expected = q.Type switch
        {
            QuestionType.CoktanSecmeli => OptionText(q.Options.FirstOrDefault(o => o.IsCorrect)),
            QuestionType.Klasik => q.ExpectedAnswer,
            _ => null
        };

        var report = new QuestionReport(
            eq.Order, q.Type, q.Text, Status(q, a, pending),
            IsCorrect: pending ? null : a?.IsCorrect ?? false,
            EarnedPoints: pending ? null : a?.EarnedPoints ?? 0,
            eq.Points,
            string.IsNullOrWhiteSpace(given) ? "Boş" : given,
            expected);
        if (q.Type != QuestionType.Kodlama) return report;

        return report with
        {
            Code = a?.Code,
            TestText = run is { Compiled: true } ? $"{run.PassedTests}/{run.TotalTests} test geçti" : null,
            Output = run?.CompilerOutput,
            Time = Compare(q.ExpectedTimeComplexity, run?.MeasuredTime, run),
            Space = Compare(q.ExpectedSpaceComplexity, run?.MeasuredSpace, run),
            AnalysisDetail = run?.ComplexityDetail,
            Formula = pending ? null : Formula(exam, eq, a, run)
        };
    }

    private static string OptionText(QuestionOption? o) => o is null ? "" : $"{o.Label}) {o.Text}";

    private static string Status(Question q, StudentAnswer? a, bool pending)
    {
        if (pending) return "Puanlanmadı";
        if (a?.IsCorrect == true) return "Doğru";
        if (q.Type != QuestionType.Kodlama) return "Yanlış";
        return a?.CodeResult switch
        {
            null => "Yanlış",
            { Compiled: false } => "Derlenmedi",
            { PassedTests: 0 } => "Testleri geçemedi",
            _ => "Kısmen doğru"
        };
    }

    private static ComplexityComparison Compare(Complexity? expected, Complexity? measured, CodeRunResult? run)
    {
        var expectedText = ComplexityText.ToDisplay(expected) ?? None;
        if (run is not { ComplexityAnalyzed: true }) return new(expectedText, None, "Ölçülmedi", null);
        if (measured is null) return new(expectedText, None, "Ölçülemedi", expected is null ? null : false);

        var measuredText = ComplexityText.ToDisplay(measured)!;
        if (expected is null) return new(expectedText, measuredText, "Beklenen değer yok", null);
        return Grader.MeetsExpectation(expected.Value, measured)
            ? new(expectedText, measuredText, "Uygun", true)
            : new(expectedText, measuredText, "Beklenenden kötü", false);
    }

    /// <summary>
    /// Puanın nasıl çıktığı. Soru sınavdan sonra düzenlendiyse (ör. beklenen karmaşıklık değişti) formül kayıtlı puanı
    /// vermez; yanlış açıklama göstermemek için o durumda null döner.
    /// </summary>
    private static string? Formula(Exam exam, ExamQuestion eq, StudentAnswer? a, CodeRunResult? run)
    {
        if (run is not { Compiled: true } || Grader.CodingPoints(exam, eq.Question, eq.Points, run) != a?.EarnedPoints)
            return null;

        var text = $"{eq.Points} × {run.PassedTests}/{run.TotalTests} test";
        if (run.ComplexityAnalyzed)
        {
            var (test, complexity) = Grader.NormalizedWeights(exam);
            text += string.Create(Tr, $" × ({test:0.##} + {complexity:0.##} × {Grader.ComplexityFit(eq.Question, run):0.##} karmaşıklık uyumu)");
        }
        return $"{text} = {a.EarnedPoints}";
    }

    // ------------------------------------------------------------------ sınıf

    public static IReadOnlyList<QuestionStats> ForExam(Exam exam, IReadOnlyList<Submission> submissions)
        => exam.Questions.OrderBy(eq => eq.Order).Select(eq => BuildStats(eq, submissions)).ToList();

    private static QuestionStats BuildStats(ExamQuestion eq, IReadOnlyList<Submission> submissions)
    {
        var q = eq.Question;
        var answers = submissions.SelectMany(s => s.Answers).Where(a => a.QuestionId == q.Id).ToList();
        var graded = answers.Where(a => !a.IsPending).ToList();

        var stats = new QuestionStats(eq.Order, q.Type, q.Text,
            PendingCount: answers.Count - graded.Count,
            CorrectText: graded.Count == 0 ? None : Percent(graded.Count(a => a.IsCorrect == true) / (double)graded.Count),
            AverageText: graded.Count == 0 ? None : string.Create(Tr, $"{graded.Average(a => a.EarnedPoints ?? 0):0.0} / {eq.Points}"));
        if (q.Type != QuestionType.Kodlama) return stats;

        var runs = graded.Where(a => a.CodeResult is not null).Select(a => a.CodeResult!).ToList();
        var analyzed = runs.Where(r => r.ComplexityAnalyzed).ToList();
        var times = analyzed.Select(r => r.MeasuredTime).ToList();
        var spaces = analyzed.Select(r => r.MeasuredSpace).ToList();
        return stats with
        {
            CompiledText = runs.Count == 0 ? None : $"{runs.Count(r => r.Compiled)}/{runs.Count}",
            TestRateText = runs.Count == 0 ? None : Percent(runs.Average(r => r.PassRatio)),
            ExpectedTime = ComplexityText.ToDisplay(q.ExpectedTimeComplexity) ?? None,
            ExpectedSpace = ComplexityText.ToDisplay(q.ExpectedSpaceComplexity) ?? None,
            TimeDistribution = Distribution(times),
            SpaceDistribution = Distribution(spaces),
            TimeFitText = FitText(q.ExpectedTimeComplexity, times),
            SpaceFitText = FitText(q.ExpectedSpaceComplexity, spaces)
        };
    }

    private static string Percent(double ratio) => string.Create(Tr, $"%{ratio * 100:0}");

    /// <summary>Basitten karmaşığa sıralı; ölçülemeyenler en sonda.</summary>
    private static string Distribution(IReadOnlyList<Complexity?> measured)
    {
        if (measured.Count == 0) return None;
        return string.Join(" · ", measured.GroupBy(c => c)
            .OrderBy(g => g.Key is null).ThenBy(g => g.Key)
            .Select(g => $"{ComplexityText.ToDisplay(g.Key) ?? "ölçülemedi"}: {g.Count()}"));
    }

    private static string FitText(Complexity? expected, IReadOnlyList<Complexity?> measured)
        => expected is null || measured.Count == 0
            ? None
            : $"{measured.Count(m => Grader.MeetsExpectation(expected.Value, m))}/{measured.Count}";
}
