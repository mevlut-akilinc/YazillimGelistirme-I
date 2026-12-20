using System.Collections.Concurrent;
using SinavSistemi.Egitmen.Services;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Grading;

/// <summary>Bir teslimin değerlendirme sonucu. Results: soru id → derleme/test/karmaşıklık sonucu.</summary>
public record GradingOutcome(Submission Updated, IReadOnlyDictionary<int, CodeRunResult> Results);

/// <summary>Toplu yeniden değerlendirmenin özeti. Problem: beklemede kalanlar varsa ilk sebep.</summary>
public record RegradeSummary(int Completed, int StillPending, int InProgress, string? Problem);

/// <summary>
/// Teslimdeki BEKLEYEN kodlama sorularını değerlendirir, puanı günceller ve kaydeder. İki yerden çağrılır:
///  - TcpExamServer: teslim alındıktan hemen sonra, arka planda.
///  - Sonuçlar ekranı: "Bekleyenleri yeniden değerlendir" (gcc sonradan kuruldu, Egitmen.exe değerlendirme bitmeden kapandı vb.).
///
/// Daha önce puanlanmış sorulara dokunulmaz: cevap anahtarı sınavdan sonra değiştirilmiş olsa bile
/// öğrencinin çoktan seçmeli/klasik puanı değişmez.
/// </summary>
public sealed class SubmissionGrader(CodeEvaluator evaluator, IExamService exams)
{
    /// <summary>Şu an değerlendirilen teslimler. Aynı teslim sunucu ve Sonuçlar ekranı tarafından aynı anda değerlendirilmesin.</summary>
    private readonly ConcurrentDictionary<int, byte> _inProgress = new();

    /// <summary>
    /// saved nesnesi değiştirilmez, yeni bir kopya kaydedilir (Mock servis aynı nesneyi Sonuçlar ekranı için okuyabilir).
    /// </summary>
    /// <returns>Teslim zaten değerlendiriliyorsa null.</returns>
    public async Task<GradingOutcome?> GradePendingAsync(Exam exam, Submission saved)
    {
        if (!_inProgress.TryAdd(saved.Id, 0)) return null;
        try
        {
            var pendingIds = saved.Answers.Where(a => a.IsPending).Select(a => a.QuestionId).ToHashSet();
            var pendingPart = new Exam
            {
                Id = exam.Id,
                TestCaseWeight = exam.TestCaseWeight,
                ComplexityWeight = exam.ComplexityWeight,
                Questions = exam.Questions
                    .Where(eq => eq.Question.Type == QuestionType.Kodlama && pendingIds.Contains(eq.Question.Id))
                    .ToList()
            };

            var results = await evaluator.EvaluateAsync(pendingPart, saved.Answers);
            var grades = Grader.Grade(pendingPart, saved.Answers, results).Details.ToDictionary(d => d.QuestionId);

            var answers = saved.Answers
                .Select(a => grades.TryGetValue(a.QuestionId, out var g) ? WithGrade(a, g, results[a.QuestionId]) : a)
                .ToList();
            int earned = answers.Sum(a => a.EarnedPoints ?? 0);

            var updated = new Submission
            {
                Id = saved.Id,
                ExamId = saved.ExamId,
                Student = saved.Student,
                SubmittedAt = saved.SubmittedAt,
                IpAddress = saved.IpAddress,
                Answers = answers,
                EarnedPoints = earned,
                MaxPoints = exam.TotalPoints,
                CorrectCount = answers.Count(a => a.IsCorrect == true),
                GradedCount = answers.Count(a => !a.IsPending),
                Score = GradeResult.ToPercentage(earned, exam.TotalPoints)
            };
            await exams.UpdateCodeGradingAsync(updated);
            return new GradingOutcome(updated, results);
        }
        finally
        {
            _inProgress.TryRemove(saved.Id, out _);
        }
    }

    /// <summary>
    /// Sınavın bekleyen tüm teslimlerini sırayla değerlendirir. Bir teslimdeki hata diğerlerini durdurmaz.
    /// gcc çalışmıyorsa hiçbir teslime dokunmaz ve sebebini döndürür.
    /// </summary>
    public async Task<RegradeSummary> RegradePendingAsync(Exam exam, IProgress<(int Done, int Total)>? progress = null)
    {
        var pending = (await exams.GetSubmissionsAsync(exam.Id)).Where(s => s.Answers.Any(a => a.IsPending)).ToList();
        if (pending.Count == 0) return new RegradeSummary(0, 0, 0, null);
        if (!await evaluator.IsCompilerAvailableAsync())
            return new RegradeSummary(0, pending.Count, 0,
                "gcc çalıştırılamadı. Kurulu ve PATH'te mi? Değilse appsettings.json → GccPath ayarına tam yolunu yazın.");

        int completed = 0, stillPending = 0, inProgress = 0, done = 0;
        string? problem = null;

        foreach (var submission in pending)
        {
            var number = submission.Student.StudentNumber ?? submission.Student.Username;
            try
            {
                // Task.Run: büyük girdilerin üretilmesi ve süreç başlatma arayüzü dondurmasın
                var outcome = await Task.Run(() => GradePendingAsync(exam, submission));
                if (outcome is null)
                {
                    inProgress++;
                }
                else if (outcome.Updated.Answers.Any(a => a.IsPending))
                {
                    stillPending++;
                    var reason = outcome.Results.Values.FirstOrDefault(r => r.RunnerFailed)?.CompilerOutput ?? "Soru değerlendirilemedi.";
                    problem ??= $"{number}: {reason}";
                    await LogAsync(exam.Id, LogLevel.Uyari, $"{number} yeniden değerlendirildi ama beklemede kaldı: {reason}");
                }
                else
                {
                    completed++;
                    await LogAsync(exam.Id, LogLevel.Bilgi, $"{number} yeniden değerlendirildi, puan {outcome.Updated.Score:0.0}");
                }
            }
            catch (Exception ex)
            {
                stillPending++;
                problem ??= $"{number}: {ex.Message}";
                await LogAsync(exam.Id, LogLevel.Hata, $"{number} yeniden değerlendirilemedi: {ex.Message}");
            }
            progress?.Report((++done, pending.Count));
        }

        return new RegradeSummary(completed, stillPending, inProgress, problem);
    }

    private static StudentAnswer WithGrade(StudentAnswer a, QuestionGrade g, CodeRunResult run) => new()
    {
        QuestionId = a.QuestionId,
        SelectedOptionId = a.SelectedOptionId,
        Text = a.Text,
        Code = a.Code,
        IsCorrect = g.IsPending ? null : g.IsCorrect,
        EarnedPoints = g.IsPending ? null : g.EarnedPoints,
        IsPending = g.IsPending,
        // gcc çalışamadıysa eklenmez: code_results'a "derlenmedi" yazmak öğrencinin hatasıymış gibi görünür
        CodeResult = run.RunnerFailed ? null : run
    };

    /// <summary>Log yazılamaması değerlendirmeyi durdurmaz (puan zaten kaydedildi).</summary>
    private async Task LogAsync(int examId, LogLevel level, string message)
    {
        try
        {
            await exams.AddLogAsync(new LogEntry { Time = DateTime.Now, Level = level, Source = "Sonuçlar", Message = message }, examId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Log kalıcı yazılamadı: {ex.Message}");
        }
    }
}
