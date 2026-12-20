using System.IO;
using System.Security.Cryptography;
using System.Text;
using SinavSistemi.Egitmen.Services;

namespace SinavSistemi.Egitmen.Core;

/// <summary>
/// Öğrenci listesini CSV/metin dosyasından okur. Her satır: numara ; ad soyad ; sınıf ; şifre
/// (ayraç ; , veya sekme). Sınıf ve şifre boş bırakılabilir; boş şifre için rastgele şifre üretilir.
/// </summary>
public static class StudentListParser
{
    /// <param name="GeneratedCount">Dosyada şifresi olmadığı için şifresi üretilen öğrenci sayısı.</param>
    public record Result(IReadOnlyList<NewStudent> Students, IReadOnlyList<string> Errors, int GeneratedCount);

    /// <summary>Excel'in Türkçe CSV'si Windows-1254, yeni sürümlerin "CSV UTF-8"i ise UTF-8 kaydeder; ikisi de okunur.</summary>
    public static Result ParseFile(string path) => Parse(Decode(File.ReadAllBytes(path)));

    public static Result Parse(string text)
    {
        var students = new List<NewStudent>();
        var errors = new List<string>();
        var seen = new HashSet<string>();
        int generated = 0, lineNo = 0;

        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim('\r', ' ', '\uFEFF');
            if (line.Length == 0) continue;

            char separator = line.Contains(';') ? ';' : line.Contains('\t') ? '\t' : ',';
            var cells = line.Split(separator).Select(c => c.Trim().Trim('"').Trim()).ToArray();
            string Cell(int i) => i < cells.Length ? cells[i] : "";

            // İlk satır başlık olabilir ("Öğrenci No;Ad Soyad;...")
            if (lineNo == 1 && !Cell(0).Any(char.IsDigit)) continue;

            if (Validate(Cell(0), Cell(1), Cell(2)) is { } error) { errors.Add($"{lineNo}. satır: {error}"); continue; }
            if (!seen.Add(Cell(0))) { errors.Add($"{lineNo}. satır: {Cell(0)} dosyada iki kez var."); continue; }

            var password = Cell(3);
            if (password.Length == 0) { password = GeneratePassword(); generated++; }
            students.Add(new NewStudent(Cell(0), Cell(1), Cell(2), password));
        }
        return new Result(students, errors, generated);
    }

    /// <returns>Bilgiler uygunsa null, değilse hata metni. Sınırlar users tablosundaki kolon uzunluklarıdır.</returns>
    public static string? Validate(string number, string fullName, string className)
    {
        if (number.Length == 0 || number.Length > 20 || !number.All(char.IsAsciiLetterOrDigit))
            return "Öğrenci numarası yalnızca rakam ve harf içermeli, en fazla 20 karakter olmalı.";
        if (fullName.Length is 0 or > 100) return "Ad soyad boş olamaz, en fazla 100 karakter olmalı.";
        if (className.Length > 20) return "Sınıf en fazla 20 karakter olmalı.";
        return null;
    }

    public static string GeneratePassword() => RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString();

    private static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1254)!.GetString(bytes);
        }
    }
}
