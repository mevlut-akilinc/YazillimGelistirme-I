using SinavSistemi.Shared.Code;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>
/// Teslim edilen kodlama cevaplarını sunucuda değerlendirir:
///   1. Bir kez derler.
///   2. Sorunun TÜM test senaryolarıyla (gizliler dahil) çalıştırır.
///   3. Soruda girdi şablonu ve beklenen karmaşıklık varsa, en az bir test geçtiyse, aynı programla
///      ComplexityAnalyzer'ı çalıştırıp zaman ve yer karmaşıklığını ölçer.
///
/// Öğrencinin "Derle ve test et" sonucuna güvenilmez: öğrenci yalnızca görünür testleri görür ve
/// sonuç istemcide üretildiği için değiştirilebilir. Puan her zaman buradaki sonuçtan hesaplanır.
///
/// Eşzamanlılık:
///  - Testler: aynı anda en fazla <see cref="MaxParallel"/> program (30 öğrenci birlikte teslim edince sunucu tıkanmasın).
///  - Karmaşıklık analizi süre ölçtüğü için YALNIZ çalışır: tüm test yuvalarını alır, o sırada başka öğrenci kodu
///    çalışmaz (yoksa işlemci paylaşımı ölçülen süreleri bozar). Analizler sıra ile yapılır.
/// </summary>
public sealed class CodeEvaluator
{
    private readonly GccRunner _runner;
    private readonly ComplexityAnalyzer _analyzer;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _analysisLock = new(1, 1);

    public CodeEvaluator(GccRunner runner, ComplexityAnalyzer? analyzer = null, int? maxParallel = null)
    {
        _runner = runner;
        _analyzer = analyzer ?? new ComplexityAnalyzer();
        MaxParallel = maxParallel ?? Math.Max(1, Environment.ProcessorCount / 2);
        _slots = new SemaphoreSlim(MaxParallel, MaxParallel);
    }

    public int MaxParallel { get; }

    public Task<bool> IsCompilerAvailableAsync() => _runner.IsAvailableAsync();

    /// <summary>
    /// Sınavdaki her kodlama sorusu için öğrencinin kodunu değerlendirir.
    /// Dönüş: soru id → sonuç. Cevaplanmamış (boş) kod derlenmeden "derlenmedi, 0 test" sonucu alır.
    /// </summary>
    public async Task<Dictionary<int, CodeRunResult>> EvaluateAsync(
        Exam exam, IReadOnlyList<StudentAnswer> answers, CancellationToken ct = default)
    {
        // Grader ile aynı kural: aynı soruya birden fazla cevap geldiyse sonuncusu geçerli
        var codeByQuestion = answers
            .GroupBy(a => a.QuestionId)
            .ToDictionary(g => g.Key, g => g.Last().Code);

        var tasks = exam.Questions
            .Select(eq => eq.Question)
            .Where(q => q.Type == QuestionType.Kodlama)
            .Select(async q =>
            {
                codeByQuestion.TryGetValue(q.Id, out var code);
                return (q.Id, Result: await EvaluateOneAsync(q, code, ct));
            });

        return (await Task.WhenAll(tasks)).ToDictionary(x => x.Id, x => x.Result);
    }

    /// <summary>Soruda karmaşıklık ölçülecek mi? (Şablon + en az bir beklenen karmaşıklık)</summary>
    public static bool ShouldAnalyze(Question q)
        => !string.IsNullOrWhiteSpace(q.InputTemplate)
           && (q.ExpectedTimeComplexity is not null || q.ExpectedSpaceComplexity is not null);

    private async Task<CodeRunResult> EvaluateOneAsync(Question q, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return new CodeRunResult { Compiled = false, CompilerOutput = "Kod gönderilmedi.", TotalTests = q.TestCases.Count };

        if (q.TestCases.Count == 0)
            // Eğitmen test eklememiş: puanlanamaz. Öğrenciyi cezalandırmamak için bekletilir.
            return new CodeRunResult { RunnerFailed = true, CompilerOutput = "Soruda test senaryosu yok." };

        CompiledProgram? program = null;
        try
        {
            CodeRunResult result;
            await _slots.WaitAsync(ct);
            try
            {
                var compile = await _runner.CompileAsync(code);
                if (compile.Program is null) return compile.ToFailedResult(q.TestCases.Count);
                program = compile.Program;
                result = await _runner.TestAsync(program, q.TestCases);
            }
            finally
            {
                _slots.Release();
            }

            // Hiç test geçmediyse karmaşıklık puanı zaten 0 (Grader geçen test oranıyla çarpar): boşuna ölçme
            if (ShouldAnalyze(q) && result.PassedTests > 0)
                await AnalyzeExclusiveAsync(program, q, result, ct);

            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // Beklenmeyen hata (disk, izin vb.): öğrencinin hatası sayılmaz
            return new CodeRunResult { RunnerFailed = true, CompilerOutput = "Değerlendirme hatası: " + ex.Message };
        }
        finally
        {
            program?.Dispose();
        }
    }

    private async Task AnalyzeExclusiveAsync(CompiledProgram program, Question q, CodeRunResult result, CancellationToken ct)
    {
        await _analysisLock.WaitAsync(ct);
        int taken = 0;
        try
        {
            // Tüm test yuvalarını al: analiz sürerken başka öğrenci kodu çalışmasın
            for (; taken < MaxParallel; taken++) await _slots.WaitAsync(ct);

            var analysis = await _analyzer.AnalyzeAsync(program, q, ct);
            result.ComplexityAnalyzed = true;
            result.MeasuredTime = analysis.Time;
            result.MeasuredSpace = analysis.Space;
            result.ComplexityDetail = analysis.Detail;
        }
        finally
        {
            if (taken > 0) _slots.Release(taken);
            _analysisLock.Release();
        }
    }
}
