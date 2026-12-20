using Microsoft.Extensions.Configuration;
using SinavSistemi.Egitmen.Grading;
using SinavSistemi.Egitmen.Services.Data;
using SinavSistemi.Egitmen.Services.Mock;
using SinavSistemi.Egitmen.Services.Network;
using SinavSistemi.Shared.Code;

namespace SinavSistemi.Egitmen.Services;

/// <summary>
/// Servislerin tek kayıt noktası. App.OnStartup → Initialize(config) ile doldurulur.
/// appsettings.json'daki "UseDatabase" anahtarı PostgreSQL (Pg*) ile bellek içi (Mock*) servisler arasında seçim yapar.
/// </summary>
public static class ServiceLocator
{
    public static IAuthService Auth { get; set; } = null!;
    public static IStudentAuthenticator StudentAuth { get; set; } = null!;
    public static IStudentService Students { get; set; } = null!;
    public static IQuestionService Questions { get; set; } = null!;
    public static IExamService Exams { get; set; } = null!;

    /// <summary>Gerçek LAN sunucusu. Arayüzü öğrencisiz denemek için Initialize içinde: new MockExamServer()</summary>
    public static IExamServer Server { get; set; } = null!;

    /// <summary>Teslimlerdeki C kodlarını tüm testlerle değerlendirip puanlar (sunucu ve Sonuçlar ekranı ortak kullanır).</summary>
    public static SubmissionGrader SubmissionGrader { get; set; } = null!;

    public const int DefaultPort = 5050;

    /// <summary>
    /// Servisleri oluşturur. Sıra önemli: Server, StudentAuth ve Exams'ı constructor'da aldığı için en son oluşturulur.
    /// UseDatabase=true ise Db.ConnectAsync daha önce başarıyla çağrılmış olmalı.
    /// </summary>
    public static void Initialize(IConfiguration config)
    {
        bool useDb = Db.UseDatabase(config);
        if (useDb && Db.DataSource is null)
            throw new InvalidOperationException("UseDatabase=true ama veritabanı bağlantısı kurulmadı (Db.ConnectAsync).");

        var ds = Db.DataSource!;   // yalnızca useDb ise kullanılır

        Auth = useDb ? new PgAuthService(ds) : new MockAuthService();
        var mockStudents = new MockStudentService();
        Students = useDb ? new PgStudentService(ds) : mockStudents;
        StudentAuth = useDb ? new PgStudentAuthenticator(ds) : new MockStudentAuthenticator(mockStudents);
        Questions = useDb ? new PgQuestionService(ds, Auth) : new MockQuestionService();
        Exams = useDb
            ? new PgExamService(ds, Auth, new LogFileWriter(Db.GetLogDirectory(config)))
            : new MockExamService();

        // appsettings "GccPath": gcc PATH'te değilse tam yol, JSON'da ters bölü çift yazılır:
        // "C:\\msys64\\ucrt64\\bin\\gcc.exe". Anahtar yoksa "gcc".
        var gcc = new GccRunner { GccPath = config.GetValue("GccPath", "gcc")! };
        SubmissionGrader = new SubmissionGrader(new CodeEvaluator(gcc), Exams);

        Server = new TcpExamServer(StudentAuth, Exams, SubmissionGrader);
    }
}
