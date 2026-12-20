using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Input;
using SinavSistemi.Shared.Converters;
using SinavSistemi.Shared.Core;
using SinavSistemi.Shared.Models;
using SinavSistemi.Egitmen.Core;
using SinavSistemi.Egitmen.Grading;
using SinavSistemi.Egitmen.Services;

namespace SinavSistemi.Egitmen.ViewModels;

/// <summary>Öğrenci bazında puanlar + sınıf istatistikleri.</summary>
public class ResultsViewModel : ObservableObject, IPageLifecycle
{
    private Exam? _selectedExam;
    private ResultRow? _selectedRow;
    private bool _showQuestions;
    private IReadOnlyList<Submission> _submissions = Array.Empty<Submission>();
    private IReadOnlyList<QuestionStats> _questionStats = Array.Empty<QuestionStats>();
    private string _regradeText = RegradeDefaultText;
    private const string RegradeDefaultText = "Bekleyenleri yeniden değerlendir";

    public ResultsViewModel()
    {
        ExportCommand = new RelayCommand(Export, () => Rows.Count > 0);
        RegradeCommand = new AsyncRelayCommand(RegradeAsync, () => SelectedExam is not null && Rows.Any(r => r.PendingCount > 0));
        OpenReportCommand = new RelayCommand(p => OpenReport(p as ResultRow));
        OnNavigatedToAsync().ShowErrors("Sonuçlar yüklenemedi");
    }

    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<ResultRow> Rows { get; } = new();

    public Exam? SelectedExam
    {
        get => _selectedExam;
        set { if (SetProperty(ref _selectedExam, value)) LoadAsync().ShowErrors("Sınav sonuçları yüklenemedi"); }
    }

    public ResultRow? SelectedRow { get => _selectedRow; set => SetProperty(ref _selectedRow, value); }

    /// <summary>Alt bölümdeki sekme: öğrenci listesi veya soru bazında sınıf istatistikleri.</summary>
    public bool ShowQuestions
    {
        get => _showQuestions;
        set { if (SetProperty(ref _showQuestions, value)) OnPropertyChanged(nameof(ShowStudents)); }
    }
    public bool ShowStudents { get => !ShowQuestions; set => ShowQuestions = !value; }

    public IReadOnlyList<QuestionStats> QuestionStats { get => _questionStats; private set => SetProperty(ref _questionStats, value); }

    public int Participants => Rows.Count;
    public string Average => Rows.Count == 0 ? "—" : Rows.Average(r => r.Score).ToString("0.0");
    public string Highest => Rows.Count == 0 ? "—" : Rows.Max(r => r.Score).ToString("0.0");
    public string Lowest => Rows.Count == 0 ? "—" : Rows.Min(r => r.Score).ToString("0.0");
    public string AvgCorrect => Rows.Count == 0 ? "—" : $"{Rows.Average(r => r.CorrectCount):0.0} / {Rows[0].TotalQuestions}";

    /// <summary>Bekleyen kodlama sorusu varsa uyarı; yoksa boş (ekranda gizlenir).</summary>
    public string PendingNotice
    {
        get
        {
            int n = Rows.Count(r => r.PendingCount > 0);
            return n == 0 ? "" : $"{n} öğrencinin kodlama sorusu henüz puanlanmadı. Bu öğrencilerin puanı ve sınıf istatistikleri geçicidir.";
        }
    }

    public ICommand ExportCommand { get; }
    public ICommand RegradeCommand { get; }
    public ICommand OpenReportCommand { get; }
    /// <summary>Düğme yazısı; işlem sürerken ilerlemeyi gösterir.</summary>
    public string RegradeText { get => _regradeText; private set => SetProperty(ref _regradeText, value); }

    public async Task OnNavigatedToAsync()
    {
        var id = SelectedExam?.Id;
        Exams.Clear();
        foreach (var e in await ServiceLocator.Exams.GetExamsAsync()) Exams.Add(e);
        SelectedExam = Exams.FirstOrDefault(e => e.Id == id) ?? Exams.FirstOrDefault();
    }

    private async Task LoadAsync()
    {
        // Önce oku, sonra listeyi değiştir: iki yükleme üst üste binerse satırlar tekrarlanmasın
        var exam = SelectedExam;
        var rows = exam is null ? Array.Empty<ResultRow>() : await ServiceLocator.Exams.GetResultsAsync(exam.Id);
        var submissions = exam is null ? Array.Empty<Submission>() : await ServiceLocator.Exams.GetSubmissionsAsync(exam.Id);
        if (!ReferenceEquals(exam, SelectedExam)) return;   // bu arada başka sınav seçildi

        Rows.Clear();
        foreach (var r in rows.OrderByDescending(r => r.Score)) Rows.Add(r);
        _submissions = submissions;
        QuestionStats = exam is null ? Array.Empty<QuestionStats>() : ReportBuilder.ForExam(exam, submissions);

        OnPropertyChanged(nameof(Participants));
        OnPropertyChanged(nameof(Average));
        OnPropertyChanged(nameof(Highest));
        OnPropertyChanged(nameof(Lowest));
        OnPropertyChanged(nameof(AvgCorrect));
        OnPropertyChanged(nameof(PendingNotice));
        CommandManager.InvalidateRequerySuggested();
    }

    private void OpenReport(ResultRow? row)
    {
        if (row is null || SelectedExam is not { } exam) return;
        var submission = _submissions.FirstOrDefault(s => (s.Student.StudentNumber ?? s.Student.Username) == row.StudentNumber);
        if (submission is not null) ReportDialog.Show(exam, submission);
    }

    /// <summary>Seçili sınavın bekleyen kodlama cevaplarını yeniden değerlendirir, listeyi yeniler ve özeti gösterir.</summary>
    private async Task RegradeAsync()
    {
        if (SelectedExam is not { } exam) return;

        RegradeText = "Değerlendiriliyor…";
        RegradeSummary summary;
        try
        {
            var progress = new Progress<(int Done, int Total)>(p =>
                RegradeText = p.Done < p.Total ? $"Değerlendiriliyor… {p.Done}/{p.Total}" : RegradeDefaultText);
            summary = await ServiceLocator.SubmissionGrader.RegradePendingAsync(exam, progress);
        }
        finally
        {
            RegradeText = RegradeDefaultText;
        }
        await LoadAsync();

        var lines = new List<string> { $"\"{exam.Title}\": {summary.Completed} teslim puanlandı." };
        if (summary.InProgress > 0) lines.Add($"{summary.InProgress} teslim şu anda zaten değerlendiriliyor.");
        if (summary.StillPending > 0) lines.Add($"{summary.StillPending} teslim beklemede kaldı.\nSebep: {summary.Problem}");
        var message = string.Join("\n", lines);
        if (summary.StillPending > 0) Dialogs.Error(message, "Yeniden değerlendirme");
        else Dialogs.Info(message, "Yeniden değerlendirme");
    }

    /// <summary>Excel "2/3" değerini tarih (2 Mart) sanmasın.</summary>
    private static string CsvRatio(string ratio) => ratio.Contains('/') ? $"=\"{ratio}\"" : ratio;

    private void Export()
    {
        var path = Dialogs.SaveFile("CSV dosyası (*.csv)|*.csv", $"sonuclar_{SelectedExam?.Id}.csv");
        if (path is null) return;

        var sb = new StringBuilder();
        sb.AppendLine("Öğrenci No;Ad Soyad;Sınıf;Doğru;Toplam Soru;Puan;Teslim Zamanı;Zaman K.;Yer K.;Durum");
        foreach (var r in Rows)
            sb.AppendLine($"{r.StudentNumber};{r.FullName};{r.ClassName};{r.CorrectCount};{r.TotalQuestions};{r.Score:0.0};{r.SubmittedAt:dd.MM.yyyy HH:mm:ss};{r.TimeComplexity};{r.SpaceComplexity};{r.StatusText}");
        sb.AppendLine();
        sb.AppendLine($"Sınıf ortalaması;{Average}");
        if (PendingNotice.Length > 0) sb.AppendLine(PendingNotice);

        sb.AppendLine();
        sb.AppendLine("Soru;Tür;Doğru Oranı;Ortalama Puan;Bekleyen;Derlenen;Test Başarısı;Beklenen Zaman;Ölçülen Zaman;Zamana Uyan;Beklenen Yer;Ölçülen Yer;Yere Uyan");
        foreach (var q in QuestionStats)
            sb.AppendLine($"{q.Order};{EnumDisplayConverter.ToDisplay(q.Type)};{q.CorrectText};{q.AverageText};{q.PendingCount};{CsvRatio(q.CompiledText)};{q.TestRateText};" +
                          $"{q.ExpectedTime};{q.TimeDistribution};{CsvRatio(q.TimeFitText)};{q.ExpectedSpace};{q.SpaceDistribution};{CsvRatio(q.SpaceFitText)}");

        // Excel'in Türkçe karakterleri doğru açması için UTF-8 BOM
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        Dialogs.Info("Rapor kaydedildi:\n" + path);
    }
}
