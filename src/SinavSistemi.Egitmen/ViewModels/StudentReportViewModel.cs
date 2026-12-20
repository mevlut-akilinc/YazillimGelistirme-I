using SinavSistemi.Shared.Models;
using SinavSistemi.Egitmen.Grading;

namespace SinavSistemi.Egitmen.ViewModels;

/// <summary>Bir öğrencinin sınav raporu: soru bazında cevap, derleme, test ve karmaşıklık sonuçları.</summary>
public class StudentReportViewModel
{
    public StudentReportViewModel(Exam exam, Submission submission)
    {
        var s = submission.Student;
        StudentLine = string.Join(" · ",
            new[] { s.StudentNumber ?? s.Username, s.FullName, s.ClassName }.Where(x => !string.IsNullOrEmpty(x)));
        ExamLine = $"{exam.Title} · teslim {submission.SubmittedAt:dd.MM.yyyy HH:mm:ss}";
        Questions = ReportBuilder.ForSubmission(exam, submission);

        bool pending = submission.Answers.Any(a => a.IsPending);
        ScoreText = submission.Score.ToString("0.0");
        ScoreCaption = $"{(pending ? "Geçici puan" : "Puan")} · {submission.EarnedPoints} / {exam.TotalPoints}";
    }

    public string StudentLine { get; }
    public string ExamLine { get; }
    public string ScoreText { get; }
    public string ScoreCaption { get; }
    public IReadOnlyList<QuestionReport> Questions { get; }
}
