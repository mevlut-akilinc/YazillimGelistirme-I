using SinavSistemi.Shared.Core;
using SinavSistemi.Shared.Models;
using SinavSistemi.Egitmen.ViewModels;
using SinavSistemi.Egitmen.Views;

namespace SinavSistemi.Egitmen.Core;

public static class ReportDialog
{
    /// <summary>Öğrencinin sınav raporunu salt okunur pencerede gösterir.</summary>
    public static void Show(Exam exam, Submission submission)
        => new StudentReportWindow { DataContext = new StudentReportViewModel(exam, submission), Owner = Dialogs.Owner }.ShowDialog();
}
