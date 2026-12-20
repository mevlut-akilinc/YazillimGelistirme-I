using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows.Data;
using System.Windows.Input;
using SinavSistemi.Egitmen.Core;
using SinavSistemi.Egitmen.Services;
using SinavSistemi.Shared.Core;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.ViewModels;

/// <summary>Öğrenci hesapları: tek tek ekleme/düzenleme, CSV listesinden toplu ekleme, silme.</summary>
public class StudentsViewModel : ObservableObject, IPageLifecycle
{
    private string _search = "", _number = "", _fullName = "", _className = "", _password = "", _error = "";
    private User? _editing;

    public StudentsViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Students);
        View.Filter = o => o is User u
                           && (string.IsNullOrWhiteSpace(Search)
                               || $"{u.StudentNumber} {u.FullName} {u.ClassName}".Contains(Search.Trim(), StringComparison.CurrentCultureIgnoreCase));

        SaveCommand = new AsyncRelayCommand(SaveAsync);
        CancelCommand = new RelayCommand(ClearForm);
        EditCommand = new RelayCommand(p => { if (p is User u) BeginEdit(u); });
        DeleteCommand = new AsyncRelayCommand(p => DeleteAsync(p as User));
        ImportCommand = new AsyncRelayCommand(ImportAsync);
        OnNavigatedToAsync().ShowErrors("Öğrenci listesi yüklenemedi");
    }

    public ObservableCollection<User> Students { get; } = new();
    public ICollectionView View { get; }
    public int TotalCount => Students.Count;

    public string Search { get => _search; set { if (SetProperty(ref _search, value)) View.Refresh(); } }
    public string Number { get => _number; set => SetProperty(ref _number, value); }
    public string FullName { get => _fullName; set => SetProperty(ref _fullName, value); }
    public string ClassName { get => _className; set => SetProperty(ref _className, value); }
    public string Password { get => _password; set => SetProperty(ref _password, value); }
    public string Error { get => _error; set => SetProperty(ref _error, value); }

    public bool IsEditing => _editing is not null;
    public string FormTitle => IsEditing ? "Öğrenciyi düzenle" : "Yeni öğrenci";
    public string PasswordLabel => IsEditing ? "YENİ ŞİFRE (BOŞSA DEĞİŞMEZ)" : "ŞİFRE";

    public ICommand SaveCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand EditCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand ImportCommand { get; }

    public async Task OnNavigatedToAsync()
    {
        var all = await ServiceLocator.Students.GetAllAsync();
        Students.Clear();
        foreach (var s in all) Students.Add(s);
        OnPropertyChanged(nameof(TotalCount));
    }

    private void BeginEdit(User user)
    {
        SetEditing(user);
        Number = user.StudentNumber ?? "";
        FullName = user.FullName;
        ClassName = user.ClassName ?? "";
        Password = Error = "";
    }

    private void ClearForm()
    {
        SetEditing(null);
        // Sınıf bilerek kalır: aynı sınıftan öğrenciler art arda eklenir
        Number = FullName = Password = Error = "";
    }

    private void SetEditing(User? user)
    {
        _editing = user;
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(FormTitle));
        OnPropertyChanged(nameof(PasswordLabel));
    }

    private async Task SaveAsync()
    {
        string number = Number.Trim(), name = FullName.Trim(), className = ClassName.Trim();
        Error = StudentListParser.Validate(number, name, className) ?? "";
        if (Error.Length == 0 && !IsEditing && Password.Length == 0) Error = "Şifre girin.";
        if (Error.Length > 0) return;

        if (_editing is { } user)
            await ServiceLocator.Students.UpdateAsync(user.Id, name, className, Password);
        else if ((await ServiceLocator.Students.AddAsync([new NewStudent(number, name, className, Password)])).Count == 0)
        {
            Error = $"{number} numarası zaten kayıtlı.";
            return;
        }
        ClearForm();
        await OnNavigatedToAsync();
    }

    private async Task DeleteAsync(User? user)
    {
        if (user is null || !Dialogs.Confirm($"{user.StudentNumber} · {user.FullName} silinsin mi?")) return;
        if (!await ServiceLocator.Students.DeleteAsync(user.Id))
            Dialogs.Error("Bu öğrencinin teslim ettiği sınav var. Sonuçlar bozulmasın diye silinmedi.");
        if (_editing?.Id == user.Id) ClearForm();
        await OnNavigatedToAsync();
    }

    private async Task ImportAsync()
    {
        var path = Dialogs.OpenFile("Öğrenci listesi (*.csv;*.txt)|*.csv;*.txt");
        if (path is null) return;

        StudentListParser.Result list;
        try { list = StudentListParser.ParseFile(path); }
        catch (IOException ex) { Dialogs.Error("Dosya okunamadı (Excel'de açıksa kapatın):\n" + ex.Message); return; }

        if (list.Students.Count == 0)
        {
            Dialogs.Error("Dosyada geçerli öğrenci bulunamadı.\nHer satır şöyle olmalı: numara;ad soyad;sınıf;şifre\n\n" + Summarize(list.Errors));
            return;
        }

        var added = (await ServiceLocator.Students.AddAsync(list.Students)).ToHashSet();
        await OnNavigatedToAsync();

        var message = $"{added.Count} öğrenci eklendi.";
        if (added.Count < list.Students.Count) message += $"\n{list.Students.Count - added.Count} öğrenci zaten kayıtlıydı, değiştirilmedi.";
        if (list.Errors.Count > 0) message += $"\n{list.Errors.Count} satır atlandı:\n{Summarize(list.Errors)}";

        // Üretilen şifreler veritabanında yalnızca hash olarak durur; liste şimdi kaydedilmezse bir daha görülemez
        if (list.GeneratedCount > 0 && added.Count > 0)
        {
            Dialogs.Info(message + "\n\nŞifresi olmayanlara rastgele şifre verildi. Öğrencilere dağıtmak için listeyi kaydedin; şifreler daha sonra görüntülenemez.");
            SavePasswords(list.Students.Where(s => added.Contains(s.Number)));
        }
        else Dialogs.Info(message);
    }

    private static void SavePasswords(IEnumerable<NewStudent> students)
    {
        var path = Dialogs.SaveFile("CSV (*.csv)|*.csv", "ogrenci_sifreleri.csv");
        if (path is null) return;
        var lines = students.Select(s => $"{s.Number};{s.FullName};{s.ClassName};{s.Password}").Prepend("Öğrenci No;Ad Soyad;Sınıf;Şifre");
        File.WriteAllLines(path, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Summarize(IReadOnlyList<string> errors) =>
        string.Join("\n", errors.Take(8)) + (errors.Count > 8 ? $"\n… ve {errors.Count - 8} satır daha" : "");
}
