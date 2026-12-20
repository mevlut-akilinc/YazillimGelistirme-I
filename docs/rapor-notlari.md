# Rapor için notlar

Raporu güncellerken bakılacak bilgiler. **Rapora aynen kopyalamayın:** ister belgesine göre içeriği öğrencilerin
hazırlamadığı ve doğrudan yapay zekâyla oluşturulduğu anlaşılan raporlar değerlendirilmiyor. Metni ve kaba kodu kendiniz yazın.

## 1. Artık doğru olmayan yerler

| Bölüm | Raporda yazan | Şu anki durum |
|---|---|---|
| Özet | Sunucuda derleme, gizli test ve karmaşıklık analizi "sonraki aşama" | Üçü de çalışıyor |
| Özet | Deneysel ölçüm raporlanmadı | Bölüm 3'teki ölçümler ve sizin sınıf denemeniz var |
| I. Giriş, son paragraf | Derleme ve karmaşıklık finalde yapılacak | Yapıldı |
| III-D | Cevaplar öğrenci bilgisayarında ayrı dosyaya kaydedilmeden iletilir | Sınav sürerken yerel yedek tutuluyor, teslim kabul edilince siliniyor |
| III-E | `code_results` yalnızca "oluşturuldu" | Derleme, test, ölçülen karmaşıklık ve ölçüm ayrıntısı yazılıyor |
| V-B | Sunucu tarafı derleme finalde planlanıyor | Çalışıyor |
| V-C, Tablo III | Yalnızca beklenen sonuçlar, test kaydı yok | Gerçek sonuç sütunu eklenebilir |
| VI. Sonuç, son paragraf | Derleme, gizli test, karmaşıklık planlanıyor | Gelecek çalışma olarak bölüm 5'teki kısıtlar yazılabilir |
| Şekil 2, 4 | Eski akış ve sınıf diyagramı | `docs/diagrams/` altında güncelleri var (03, 04, 08, 09) |

Raporda hiç anlatılmayanlar: kod değerlendirme akışı, karmaşıklık yöntemi, kodlama puan formülü, öğrenci raporu,
soru istatistikleri, Öğrenciler ekranı.

## 2. Eksik zorunlu bölüm: kaba kod

Raporda kaba kod yok. Yazmaya en uygun üç algoritma ve kodu:

| Algoritma | Nerede |
|---|---|
| Teslim kontrolü ve iki aşamalı puanlama | `Services/Network/TcpExamServer.cs` → `HandleSubmitAsync`, `CheckCanSubmit` |
| Karmaşıklık ölçümü (büyüyen n ile çalıştırma) | `Grading/ComplexityAnalyzer.cs` → `AnalyzeAsync` |
| En uygun karmaşıklık sınıfını seçme | `Grading/ComplexityAnalyzer.cs` → `ComplexityFitter.Fit`, `FitLine` |

Sunumda kodun herhangi bir yeri sorulabilir; bu üç yöntemi kendi cümlelerinizle anlatabilmelisiniz.

## 3. Geliştirme bilgisayarında ölçülen sonuçlar

Tek bilgisayarda, gerçek TCP sunucusu, gcc 16.2 ve PostgreSQL 18 ile, sıralama sorusunda (40 puan) altı örnek öğrenci:

| Teslim edilen kod | Sonuç | Sınav puanı |
|---|---|---|
| Birleştirmeli sıralama | Tüm testler geçti | 100 |
| Kabarcık sıralama | Tüm testler geçti, zaman O(n²), beklenenden kötü | 94 |
| Derleme hatalı | Derlenmedi | 60 |
| Sonsuz döngü (diğer sorular da yanlış) | Süre aşımı | 0 |
| Bazı girdilerde yanlış | Kısmen doğru | 87 |
| gcc yokken teslim, sonra yeniden değerlendirme | Önce beklemede, sonra puanlandı | 100 |

Süre sınırı: bitişten 5 sn sonra gelen teslim kabul edildi (15 sn ek süre), 18 sn sonra gelen reddedildi, ikinci teslim reddedildi.

Bunlar sınıf denemesinin yerine geçmez; o sonuçlar için [sinif-denemesi.md](sinif-denemesi.md).

## 4. Kontrol listesi

- [ ] Özet, giriş, yöntem, akış diyagramı, UML, sınıf diyagramı, **kaba kod**, sonuç
- [ ] IEEE biçimi, en az 4 sayfa
- [ ] Grup 3 veya 4 kişi (raporda iki isim var; hocaya sorun)
- [ ] Sunumda bütün grup üyeleri hazır

## 5. Yazılması gereken kısıtlar

- O(n) ile O(n log n) ölçümle zor ayrılır; birleştirmeli sıralama çoğu zaman O(n) raporlanır. Beklenen O(n log n) ise puan değişmez.
- Ölçülen, programın tamamıdır: n sayı okuyan kod en az O(n) zaman alır.
- Toplam artışı yaklaşık 0,6 MB'ı geçmeyen bellek en kötü O(n) raporlanır.
- Öğrenci kodu alt süreç açamaz, 1 GB'tan fazla bellek ayıramaz ve kendi klasörü dışındaki dosyaları değiştiremez;
  ancak dosya **okuması** ve ağa erişmesi engellenmez.
- Sınav sırasındaki yerel yedek şifrelenmez; teslimden sonra silinir, yarım kalanlar 6 saat sonra temizlenir.
