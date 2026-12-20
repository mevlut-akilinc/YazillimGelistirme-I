# Lab Sınav Sistemi

Yazılım Geliştirme I (2026-27 Güz). C# / .NET 10 / WPF, MVVM.

## Mimari: iki exe + ortak kütüphane

| Proje | Çıktı | Nerede çalışır | İçinde ne var |
|---|---|---|---|
| `SinavSistemi.Egitmen` | **Egitmen.exe** | Sunucu (eğitmen) bilgisayarı | Eğitmen paneli + LAN sunucusu + PostgreSQL erişimi + puanlama |
| `SinavSistemi.Ogrenci` | **Ogrenci.exe** | Öğrenci bilgisayarları | Giriş, sınav ekranı, yerel "Derle ve test et" |
| `SinavSistemi.Shared` | DLL | İkisi de kullanır | Modeller, tema, mesaj protokolü, gcc çalıştırıcı |

Alınan kararlar:
1. Sunucu ile eğitmen paneli **aynı exe**. Eğitmen "Sunucuyu başlat"a basar. Sınav sürerken pencere kapatılırsa uyarı çıkar.
2. **Hibrit derleme:** "Derle ve test et" öğrencinin bilgisayarında, sadece görünür testlerle çalışır. Gizli testler, puanlama ve karmaşıklık ölçümü teslimden sonra Egitmen.exe'de yapılır.
3. **Öğrenci girişi sunucu üzerinden:** Ogrenci.exe veritabanını bilmez. Numara ve şifre TCP ile Egitmen.exe'ye gider, orada doğrulanır.
4. PostgreSQL yalnızca `localhost`'u dinler (`listen_addresses = 'localhost'`), internet gerekmez.

## Çalıştırma (geliştirme)
1. `SinavSistemi.sln` dosyasını Visual Studio 2026'da açın (.NET 10 SDK gerekir).
2. Solution'a sağ tıklayın → *Configure Startup Projects* → *Multiple startup projects* → Egitmen ve Ogrenci için **Start** seçin. F5 ile ikisi birlikte açılır.
3. **Veritabanı:** Egitmen.exe varsayılan olarak PostgreSQL ile çalışır (`"UseDatabase": true`). Kurulum, `db/` betikleri ve şifre ayarı için **[KURULUM.md](KURULUM.md)**'yi izleyin.
   Veritabanı olmadan denemek için `src/SinavSistemi.Egitmen/appsettings.json` (veya `appsettings.Local.json`) içinde `"UseDatabase": false` yapın; kullanıcılar, sorular ve teslimler bellekte (mock) tutulur.
4. Ağ iletişimi **gerçek TCP** ile çalışır:
   - Egitmen.exe: `egitmen` / `1234` → Canlı Sınav → **Sunucuyu başlat** → öğrenciler bağlanınca **Sınavı dağıt**
   - Ogrenci.exe: demo öğrenci numaralarından biri (`230201001`, `230201014`, … bkz. KURULUM.md; mock modda herhangi bir numara) / `1234`, sunucu IP'si `127.0.0.1` (aynı bilgisayar) veya Canlı Sınav ekranında yazan IP
   - Öğrenciler teslim edince puanlar **Sonuçlar** ekranına düşer (veritabanında `submissions` + soru bazlı `answers`).
   - Ağ olmadan yalnızca arayüzü denemek için `ServiceLocator.Initialize` içinde `MockExamServer`, Ogrenci'nin `ServiceLocator.cs` dosyasında `MockExamClient` satırını açın.
5. Kodlama sorusunda "Derle ve test et" **gerçek gcc** kullanır. `gcc --version` çalışmıyorsa `ServiceLocator.CodeRunner.GccPath` değerine tam yol verin.

## İki laptopla test
- İki bilgisayarı **telefon hotspot'una** bağlayın. Okul Wi-Fi'ı cihazların birbirini görmesini çoğu zaman engeller.
- Egitmen.exe ilk port açışında Windows Güvenlik Duvarı izin isteyecek: **Özel ağlar**'ı işaretleyin.
- Öğrenci girişinde Canlı Sınav ekranındaki IP'yi kullanın. Olmazsa altındaki "Bağlanamayan olursa" adreslerini deneyin
  (VPN veya mobil etkin nokta açıkken birden fazla adres olur; sıralama `Services/Network/NetworkInfo.cs`).
- Adım adım deneme listesi: [docs/sinif-denemesi.md](docs/sinif-denemesi.md)

## Servisler ve veritabanı

**Egitmen.exe** (`Services/IServices.cs`). `App.OnStartup` ayarları okur, `UseDatabase=true` ise bağlantıyı test eder,
sonra `ServiceLocator.Initialize(config)` servisleri oluşturur:

| Arayüz | `UseDatabase: true` (`Services/Data/`) | `UseDatabase: false` |
|---|---|---|
| `IAuthService` (eğitmen girişi) | `PgAuthService`: `users`, BCrypt, sadece `Egitmen` rolü | `MockAuthService` |
| `IStudentAuthenticator` (öğrenci LOGIN'i) | `PgStudentAuthenticator`: öğrenci no + BCrypt | `MockStudentAuthenticator` |
| `IStudentService` (Öğrenciler ekranı) | `PgStudentService`: ekleme, düzenleme, CSV'den toplu ekleme; teslimi olan silinmez | `MockStudentService` |
| `IQuestionService` (soru bankası) | `PgQuestionService`: soft delete, şıklar id bazlı güncellenir | `MockQuestionService` |
| `IExamService` (sınav, teslim, sonuç, log) | `PgExamService`: DB + log dosyası | `MockExamService` |
| `IExamServer` | **`Services/Network/TcpExamServer.cs`** (her iki modda) | — |

Veri erişimi:
- **Dapper + Npgsql**, EF Core yok. Uygulama boyunca tek `NpgsqlDataSource` (`Services/Data/Db.cs`); her işlem havuzdan bağlantı açar.
- Tüm sorgular **parametreli** ve **async**; çok adımlı yazmalar (soru, sınav, teslim) tek transaction.
- Enum'lar metin olarak saklanır, değerler C# enum adlarıyla aynıdır (`'Yayinda'`, `'ONLogN'`…). Şema: `db/01_schema.sql`, diyagram: `docs/diagrams/05-veritabani.svg`.
- Silinen sorular `is_deleted = true` olur; eski sınavlar ve cevaplar bozulmaz.

Ayarlar (`src/SinavSistemi.Egitmen/`):
- `appsettings.json` repoya girer, **şifre içermez**. `appsettings.Local.json` (git'te yok) gerçek şifreyi içerir ve onu ezer. Şablon: `appsettings.Local.example.json`.
- `UseDatabase=true` iken bağlantı açılamazsa uygulama mock'a düşmez; hatayı gösterip kapanır.

**TcpExamServer** (`TcpListener` :5050): Öğrenci LOGIN'ini `IStudentAuthenticator` ile doğrular, sınavı `Protocol.StripForStudent` ile gönderir,
SUBMIT'te süre kontrolü + `Grader` + `SaveSubmissionAsync` yapar. Soru bazlı sonuçlar (`IsCorrect`, `EarnedPoints`, `IsPending`)
sunucuda Grader'dan doldurulur; bu alanlar `[JsonIgnore]` olduğu için protokolde taşınmaz.

**Loglar** (PDF isteri 12): Sunucunun her logu hem `logs` tablosuna hem exe'nin yanındaki `logs/sinav-YYYYMMDD.log` dosyasına yazılır
(`zaman | seviye | kaynak | mesaj`), **Loglar** ekranında görüntülenir.

**Ogrenci.exe** → **`Services/TcpExamClient.cs`**: `TcpClient` + `MessageStream`. Login → okuma döngüsü (Exam, ExamEnded, SubmitOk/Rejected) → Submit.
Veritabanına hiç bağlanmaz.

### Sunucu kuralları
| Durum | Davranış |
|---|---|
| Aynı numara, **aynı IP**'den tekrar giriş | Öğrenci yeniden bağlanıyordur: eski bağlantı kapatılır, yenisi geçer |
| Aynı numara, **farklı IP**'den giriş | Reddedilir |
| Sınav başladıktan sonra giriş | Sınav hemen gönderilir, kalan süre herkesle aynıdır |
| Teslim etmiş öğrenci tekrar girerse | "Bu sınavı zaten teslim ettiniz" ile reddedilir |
| Egitmen.exe yeniden başlatılıp aynı sınav tekrar dağıtılırsa | Önceki teslimler veritabanından yüklenir; teslim etmiş öğrenci yine reddedilir (DB'de `UNIQUE (exam_id, student_id)`) |
| Bağlı öğrencinin sınıfı sınavınkinden farklıysa | Dağıtırken eğitmene sorulur: herkese veya yalnızca o sınıfa ("1-A" ve "1a" aynı sayılır) |
| Sınav dağıtılınca / bitince | `exams.status` → `Yayinda` (+ `started_at`) / `Bitti` |
| Süre doldu / eğitmen bitirdi | Öğrenci ekranları cevapları otomatik gönderir; `Protocol.SubmitGracePeriod` (15 sn) boyunca kabul edilir, sonra reddedilir |
| Kalan süre | Sunucu `ExamPayload.RemainingSeconds` gönderir; öğrenci bilgisayarının saati yanlış olsa da süre doğru biter |
| Teslim sırasında bağlantı kopmuşsa | İstemci aynı bilgilerle otomatik yeniden giriş yapıp gönderir |
| Ogrenci.exe veya bilgisayar kapanırsa | Cevaplar saniyede bir `%LOCALAPPDATA%\SinavSistemi\yedek` altına yazılır, aynı bilgisayardan girince geri gelir; teslim kabul edilince silinir (`Services/AnswerBackup.cs`) |

**Ortak protokol** (`Shared/Protocol/Protocol.cs`): Her mesaj tek satır JSON'dur. Mesaj türleri `MessageType` enum'unda tanımlı, gönderme/okuma `MessageStream` ile yapılır.

Ağdan gelen olayları arayüze iletirken `Application.Current.Dispatcher.Invoke` kullanın.

## Kod değerlendirme ve karmaşıklık analizi (final)

Teslim iki aşamalıdır (`TcpExamServer.HandleSubmitAsync`):
1. Çoktan seçmeli/klasik sorular hemen puanlanır, kaydedilir, öğrenciye `SubmitOk` gider. Kodlama cevapları `is_pending = true`.
2. Arka planda `Grading/CodeEvaluator` her kodlama cevabını **bir kez derler**, tüm testlerle (gizliler dahil) çalıştırır,
   soruda girdi şablonu varsa aynı programla `Grading/ComplexityAnalyzer`'ı çalıştırır. `Grader` yeniden puanlar,
   `UpdateCodeGradingAsync` `submissions`, `answers` ve `code_results`'ı günceller. Sonuç Loglar ekranına yazılır.

**Güvenlik:** Öğrenci programı (`Shared/Code/ProcessLimits.cs`, `GccRunner.LowerIntegrityAsync`) alt süreç açamaz, 1 GB'tan fazla bellek
ayıramaz, kendi geçici klasörü dışındaki dosyaları değiştiremez; süre dolunca kapatılır. Dosya okuması ve ağ erişimi **engellenmez**.

**Karmaşıklık ölçümü** (kaynak koda bakılmaz, program çalıştırılarak ölçülür):
- Eğitmen soruya **girdi şablonu** yazar (`{n}` + Enter + `{dizi}` gibi; yer tutucular `Shared/Code/InputTemplate.cs`'de) ve isterse n listesi verir
  (varsayılan 4.000 → 1.024.000, ikişer katlanarak). Aynı n için her öğrenci aynı girdiyi alır (sabit tohum).
- Her n için program 3 kez çalıştırılır: süre = en kısası, bellek = Windows'un verdiği tepe fiziksel bellek (peak working set).
  Süre aşımında (3 sn) daha büyük n denenmez. Analiz sırasında başka öğrenci kodu çalışmaz (süreler bozulmasın).
- `ComplexityFitter`: her aday için `değer ≈ a + b·f(n)` en küçük kareler; `a` süreç açılış maliyetini yakalar. En küçük hatalı aday
  seçilir, şüphede (hata ≤ 2×en iyi) daha basit olan. Bellekte ayrıca 600 KB ölçüm payı vardır: Windows kapanışta tepe belleğe
  ~430 KB ekler, bu yüzden `free()` çağıran doğru kodlar haksız puan kaybediyordu. Bellek için O(log n) aranmaz (ölçülemeyecek kadar küçük).
  **Bilinen kısıtlar:** O(n) ile O(n log n) ölçümle zor ayrılır; toplam artışı ~0,6 MB'ı geçmeyen bellek en kötü O(n) raporlanır; süre aşımıyla
  büyük n'ler ölçülemezse her adımda `malloc`/`free` yapan kodun belleği olduğundan kötü görünebilir; ölçülen programın tamamıdır
  (n sayı okuyan kod en az O(n) zaman alır).

**Test çıktıları:** Her testin altında beklenen çıktı ve kodun çıktısı gösterilir (`GccRunner.TestAsync`); uzun çıktılar kısaltılır. Öğrenci yalnızca
görünür testleri, eğitmen raporda hepsini görür. Program girdi ve çıktısı UTF-8'dir.

**Puan:** `puan × geçen test oranı × (test ağırlığı + karmaşıklık ağırlığı × uyum)`; uyum = beklenen her karmaşıklık (zaman, yer) için
ölçülen ≤ beklenen ise 1, ortalaması. Şablon yoksa `puan × geçen test oranı`. gcc sunucuda çalışmazsa cevap puanlanmaz, beklemede kalır.
Bekleyen soru 0 puan katar ama 100 üzerinden hesaba dahildir; Sonuçlar ekranı bu puanı "geçici" olarak işaretler.
Aynı ekrandaki **Bekleyenleri yeniden değerlendir** düğmesi (`Grading/SubmissionGrader`) yalnızca bekleyen kodlama sorularını
puanlar; önceden verilmiş puanlar değişmez.

**Raporlar** (Sonuçlar ekranı, hesap `Grading/ReportBuilder`): öğrenci satırındaki **Rapor** derleme, test ve karmaşıklık sonuçlarını
beklenen değerlerle birlikte tek pencerede gösterir. **Soru istatistikleri** sekmesi soru bazında doğru oranını, ortalama puanı ve
ölçülen karmaşıklıkların sınıftaki dağılımını verir; CSV çıktısına da eklenir.

## Yayınlama (demo günü gerekirse)
```
dotnet publish src/SinavSistemi.Egitmen -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
dotnet publish src/SinavSistemi.Ogrenci -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```
Kendi bilgisayarlarınızda denerken buna gerek yok.

## Diyagramlar
`docs/diagrams/` klasöründe her diyagramın SVG ve PNG hâli var; hepsi bir arada: `docs/diyagramlar.html`. Eski Mermaid dosyaları `docs/diagrams/eski/` altında ve güncel değil. Rapor için güncel bilgiler: [docs/rapor-notlari.md](docs/rapor-notlari.md)
