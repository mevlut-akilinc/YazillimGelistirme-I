using SinavSistemi.Shared.Code;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>
/// Teslim edilen kodlama cevaplarını sunucuda, sorunun TÜM test senaryolarıyla (gizliler dahil) çalıştırır.
///
/// Öğrencinin "Derle ve test et" sonucuna güvenilmez: öğrenci yalnızca görünür testleri görür ve
/// sonuç istemcide üretildiği için değiştirilebilir. Puan her zaman buradaki sonuçtan hesaplanır.
///
/// Aynı anda en fazla <see cref="MaxParallel"/> gcc/öğrenci programı çalışır. Sınav sonunda 30 öğrenci
/// birlikte teslim ettiğinde eğitmen bilgisayarının tıkanmasını (ve ölçülen sürelerin bozulmasını) önler;
/// fazlası sırada bekler.
/// </summary>
public sealed class CodeEvaluator
{
    private readonly GccRunner _runner;
    private readonly SemaphoreSlim _slots;

    public CodeEvaluator(GccRunner runner, int? maxParallel = null)
    {
        _runner = runner;
        MaxParallel = maxParallel ?? Math.Max(1, Environment.ProcessorCount / 2);
        _slots = new SemaphoreSlim(MaxParallel, MaxParallel);
    }

    public int MaxParallel { get; }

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

    private async Task<CodeRunResult> EvaluateOneAsync(Question q, string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return new CodeRunResult { Compiled = false, CompilerOutput = "Kod gönderilmedi.", TotalTests = q.TestCases.Count };

        if (q.TestCases.Count == 0)
            // Eğitmen test eklememiş: puanlanamaz. Öğrenciyi cezalandırmamak için bekletilir.
            return new CodeRunResult { RunnerFailed = true, CompilerOutput = "Soruda test senaryosu yok." };

        await _slots.WaitAsync(ct);
        try
        {
            var result = await _runner.CompileAndTestAsync(code, q.TestCases);
            // Derlenmeyen kodda GccRunner test sayısını 0 bırakır; raporda "0/0" değil "0/4" görünsün
            if (!result.Compiled) result.TotalTests = q.TestCases.Count;
            return result;
        }
        catch (Exception ex)
        {
            // Beklenmeyen hata (disk, izin vb.): öğrencinin hatası sayılmaz
            return new CodeRunResult { RunnerFailed = true, CompilerOutput = "Değerlendirme hatası: " + ex.Message };
        }
        finally
        {
            _slots.Release();
        }
    }
}
