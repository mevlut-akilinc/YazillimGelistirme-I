namespace SinavSistemi.Egitmen.Core;

/// <summary>Sınıf adı karşılaştırması: "1-A", "1a" ve "1 / A" aynı sınıftır.</summary>
public static class ClassNames
{
    /// <summary>Öğrenci bu sınavın sınıfında mı? Sınavın sınıfı boşsa sınav herkese açıktır.</summary>
    public static bool Matches(string? examClass, string? studentClass)
    {
        var exam = Normalize(examClass);
        return exam.Length == 0 || exam == Normalize(studentClass);
    }

    private static string Normalize(string? name) =>
        new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
