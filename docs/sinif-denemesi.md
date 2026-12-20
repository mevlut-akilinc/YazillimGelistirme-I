# Sınıf denemesi (final isteri 9)

## Hazırlık

1. Eğitmen bilgisayarı: PostgreSQL ve gcc kurulu, Egitmen.exe açılıyor (bkz. [KURULUM.md](../KURULUM.md)).
2. Öğrenci bilgisayarları: Ogrenci.exe ve "Derle ve test et" için gcc. gcc yoksa öğrenci yine kod teslim edebilir, yalnızca deneyemez.
3. **Öğrenciler** ekranından hesapları ekleyin. Toplu ekleme için CSV: `numara;ad soyad;sınıf;şifre` (şifre boşsa üretilir).
4. Sınavı oluştururken sınıf adını öğrencilerinkiyle aynı yazın.
5. Hepsini aynı ağa bağlayın. Okul Wi-Fi'ı cihazların birbirini görmesini engelliyorsa telefon hotspot'u kullanın.
6. Canlı Sınav → **Başlat**. Güvenlik duvarı sorarsa kullandığınız ağ türüne izin verin.
7. Öğrenciler paneldeki IP'yi yazar; bağlanamayan olursa altındaki diğer adresler denenir.

## Denenecekler

| # | Adım | Beklenen | Sonuç |
|---|---|---|---|
| 1 | Bütün öğrenciler aynı anda girer | Hepsi listede "Bağlı" | |
| 2 | Yanlış şifre | Giriş reddedilir, log yazılır | |
| 3 | Aynı numarayla ikinci bilgisayardan giriş | Reddedilir | |
| 4 | Sınavı dağıt | Sınav herkeste açılır, süre aynı | |
| 5 | Başka sınıftan bir öğrenci bağlıyken dağıt | Panel sorar | |
| 6 | Derleme hatalı, sonra doğru kod dene | Hata, ardından geçen test sayısı görünür | |
| 7 | Bir öğrencinin Wi-Fi'ını kapatıp aç, gönder | Cevaplar kaybolmaz, teslim gider | |
| 8 | Ogrenci.exe'yi kapatıp yeniden gir | Cevaplar geri yüklenir | |
| 9 | Birkaç öğrenci aynı anda teslim eder | Hepsi kabul edilir, kodlar sırayla değerlendirilir | |
| 10 | Süre dolsun | Cevaplar kendiliğinden gönderilir | |
| 11 | Sonuçlar, Rapor, Soru istatistikleri, Log Kayıtları | Puanlar ve saatler doğru | |

## Rapora yazılacak ölçümler

| Bilgi | Değer |
|---|---|
| Tarih, yer, ağ türü | |
| Öğrenci ve bilgisayar sayısı | |
| Dağıtımın herkese ulaşma süresi (log saatleri) | |
| Son teslimden son kod değerlendirmesine kadar geçen süre (log) | |
| Kopan bağlantı, kaybolan cevap | |
| Karşılaşılan sorunlar | |
