using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Services;

// Egitmen.exe'nin servisleri. Arayüz sadece bu interface'leri bilir;
// hangi implementasyonun (Pg* veya Mock*) kullanılacağını ServiceLocator.Initialize, appsettings.json'daki UseDatabase'e göre seçer.

/// <summary>
/// Eğitmen girişi. Veritabanı aynı bilgisayarda olduğu için doğrudan PostgreSQL'e sorar (ağ yok).
/// Öğrenci girişi bu servisi DEĞİL, IExamServer içindeki LOGIN mesajı işleyicisini kullanır
/// (aynı şifre-hash kontrol fonksiyonu paylaşılabilir).
/// </summary>
public interface IAuthService
{
    Task<Session?> LoginAsync(string username, string password);
    Task LogoutAsync();
    Session? CurrentSession { get; }
}

/// <summary>
/// Öğrenci girişini doğrular. IExamServer, ağdan gelen LOGIN mesajında bunu çağırır.
/// Gerçek implementasyon: PostgreSQL'den öğrenciyi bulup şifre hash'ini (BCrypt) karşılaştırır.
/// </summary>
public interface IStudentAuthenticator
{
    /// <returns>Bilgiler doğruysa öğrenci, değilse null.</returns>
    Task<User?> ValidateAsync(string studentNumber, string password);
}

/// <summary>Eklenecek öğrenci. Password düz metindir; yalnızca hash'i saklanır.</summary>
public record NewStudent(string Number, string FullName, string ClassName, string Password);

/// <summary>Öğrenci hesaplarının yönetimi (Öğrenciler ekranı).</summary>
public interface IStudentService
{
    Task<IReadOnlyList<User>> GetAllAsync();

    /// <summary>Zaten kayıtlı numaralar atlanır, mevcut hesaplar değişmez.</summary>
    /// <returns>Eklenen öğrenci numaraları.</returns>
    Task<IReadOnlyList<string>> AddAsync(IReadOnlyList<NewStudent> students);

    /// <param name="newPassword">Boşsa şifre değişmez.</param>
    Task UpdateAsync(int id, string fullName, string className, string? newPassword);

    /// <returns>Öğrencinin teslimi varsa silinmez, false döner (sonuçlar bozulmasın).</returns>
    Task<bool> DeleteAsync(int id);
}

/// <summary>Soru bankası CRUD + kategoriler (PostgreSQL).</summary>
public interface IQuestionService
{
    Task<IReadOnlyList<Question>> GetAllAsync();
    Task<IReadOnlyList<string>> GetCategoriesAsync();
    Task<Question> AddAsync(Question question);
    Task UpdateAsync(Question question);
    Task DeleteAsync(int questionId);
}

/// <summary>Sınav kaydı, sonuçlar ve log kayıtları (PostgreSQL + log dosyaları).</summary>
public interface IExamService
{
    Task<IReadOnlyList<Exam>> GetExamsAsync();
    Task<Exam> SaveAsync(Exam exam);
    Task SaveSubmissionAsync(Submission submission);

    /// <summary>
    /// Kod değerlendirmesi bittikten sonra, daha önce SaveSubmissionAsync ile kaydedilmiş teslimi günceller:
    /// submissions toplamları, kodlama cevaplarının answers satırları (is_correct, earned_points, is_pending)
    /// ve CodeResult'u olan her cevap için code_results satırı. submission.Id dolu olmalı. Tek transaction.
    /// </summary>
    Task UpdateCodeGradingAsync(Submission submission);

    /// <summary>Sınavın tüm teslimleri: öğrenci, cevaplar, kayıtlı puanlar ve kodlama sonuçları (rapor ve yeniden değerlendirme için).</summary>
    Task<IReadOnlyList<Submission>> GetSubmissionsAsync(int examId);

    Task<IReadOnlyList<ResultRow>> GetResultsAsync(int examId);
    Task<IReadOnlyList<LogEntry>> GetLogsAsync(int? examId = null);

    /// <summary>
    /// Sadece durum ve başlama zamanını günceller (sınavın sorularına dokunmaz).
    /// startedAt null ise mevcut değer korunur (sınav bitirilirken başlama zamanı silinmesin).
    /// </summary>
    Task UpdateStatusAsync(int examId, ExamStatus status, DateTime? startedAt);

    /// <summary>Logu kalıcı yazar (veritabanı + günlük log dosyası). Sunucu thread'lerinden aynı anda çağrılabilir.</summary>
    Task AddLogAsync(LogEntry entry, int? examId);

    /// <summary>Bu sınavı teslim etmiş öğrenci numaraları (sunucu yeniden başlatılınca çift teslimi engellemek için).</summary>
    Task<IReadOnlyCollection<string>> GetSubmittedStudentNumbersAsync(int examId);
}

/// <summary>
/// LAN sunucusu (TcpListener). Görevleri:
/// - Öğrenci LOGIN mesajını DB'den doğrulamak, token vermek, aynı numarayla ikinci girişi reddetmek
/// - Sınavı Protocol.StripForStudent ile cevapsız halde tüm öğrencilere göndermek
/// - SUBMIT geldiğinde süre kontrolü + puanlama (kodlama: GccRunner ile tüm testler) + log
/// Olaylar arka plan thread'inden geliyorsa Application.Current.Dispatcher.Invoke ile tetiklenmeli.
/// </summary>
public interface IExamServer
{
    bool IsRunning { get; }
    string LocalAddress { get; }

    /// <summary>LocalAddress'e ulaşılamazsa denenebilecek diğer adresler (etkin nokta, VPN, ikinci ağ).</summary>
    IReadOnlyList<string> OtherAddresses { get; }
    int Port { get; }

    Task StartAsync(int port);
    Task StopAsync();

    /// <param name="onlyOwnClass">true ise sınav, sınıfı sınavınkiyle eşleşmeyen öğrencilere gönderilmez (sonradan bağlananlar dahil).</param>
    Task BroadcastExamAsync(Exam exam, bool onlyOwnClass = false);
    Task EndExamAsync(int examId);

    event EventHandler<ConnectedStudent>? StudentConnected;
    event EventHandler<ConnectedStudent>? StudentChanged;
    event EventHandler<LogEntry>? LogWritten;
}
