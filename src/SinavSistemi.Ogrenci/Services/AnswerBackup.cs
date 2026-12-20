using System.IO;
using System.Text.Json;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Ogrenci.Services;

/// <summary>
/// Sınav sırasında cevapların bu bilgisayardaki yedeği (%LOCALAPPDATA%\SinavSistemi\yedek).
/// Uygulama veya bilgisayar kapanırsa öğrenci yeniden girince cevapları geri gelir. Teslim kabul edilince silinir.
/// Öğrenci numarası ve soru metinleri de karşılaştırılır: başka öğrencinin veya başka sınavın yedeği açılmaz.
/// </summary>
public sealed class AnswerBackup
{
    /// <summary>Bundan eski yedekler (yarım kalmış sınavlar) silinir; lab bilgisayarında kod birikmesin.</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);

    public static string Folder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SinavSistemi", "yedek");

    private record Content(string StudentNumber, int ExamId, List<string> Questions, List<StudentAnswer> Answers);

    private readonly string _studentNumber;
    private readonly Exam _exam;
    private readonly string _path;

    public AnswerBackup(string studentNumber, Exam exam)
    {
        _studentNumber = studentNumber;
        _exam = exam;
        var safeNumber = string.Concat(studentNumber.Where(char.IsLetterOrDigit));
        _path = Path.Combine(Folder, $"{safeNumber}_{exam.Id}.json");
    }

    /// <summary>Önce geçici dosyaya yazılır; yazma yarıda kesilirse eski yedek bozulmaz.</summary>
    public void Save(List<StudentAnswer> answers)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Content(_studentNumber, _exam.Id, QuestionKeys(), answers)));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* yedek yazılamadı; sınav yine devam eder */ }
    }

    /// <returns>Bu öğrencinin bu sınava ait yedeği, yoksa null.</returns>
    public List<StudentAnswer>? Load()
    {
        DeleteOldFiles();
        try
        {
            if (!File.Exists(_path)) return null;
            var c = JsonSerializer.Deserialize<Content>(File.ReadAllText(_path));
            bool same = c is not null && c.StudentNumber == _studentNumber && c.ExamId == _exam.Id && c.Questions.SequenceEqual(QuestionKeys());
            return same ? c!.Answers : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public void Delete()
    {
        try { File.Delete(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private List<string> QuestionKeys() => _exam.Questions.OrderBy(q => q.Question.Id).Select(q => $"{q.Question.Id}:{q.Question.Text}").ToList();

    private static void DeleteOldFiles()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var file in Directory.GetFiles(Folder, "*.json").Where(f => DateTime.Now - File.GetLastWriteTime(f) > MaxAge))
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
