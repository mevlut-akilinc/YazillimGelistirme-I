namespace SinavSistemi.Shared.Core;

/// <summary>
/// Beklenmeden başlatılan (fire-and-forget) görevler için.
/// "_ = LoadAsync();" yazılırsa görevin hatası kimseye ulaşmaz, ekran sessizce boş kalır.
/// Bunun yerine "LoadAsync().ShowErrors("...");" yazılır: hata olursa kullanıcıya mesaj kutusu gösterilir.
/// </summary>
public static class TaskExtensions
{
    // Aynı anda birden fazla sayfa yüklenirken (ör. veritabanı şeması eski) üst üste onlarca kutu açılmasın.
    private static bool _isShowing;

    /// <param name="context">Mesajın başına yazılır: "Soru bankası yüklenemedi" gibi.</param>
    public static async void ShowErrors(this Task task, string context)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            if (_isShowing) return;
            _isShowing = true;
            try { Dialogs.Error($"{context}:\n\n{ex.Message}"); }
            finally { _isShowing = false; }
        }
    }
}
