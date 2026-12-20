using SinavSistemi.Shared.Mock;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Services.Mock;

/// <summary>UseDatabase=false iken öğrenci listesi bellekte tutulur. Demo öğrencilerinin şifresi 1234.</summary>
internal class MockStudentService : IStudentService
{
    private readonly object _lock = new();
    private readonly List<(User User, string Password)> _students = MockData.Students
        .Select((s, i) => (NewUser(100 + i, s.No, s.Name, "1-A"), "1234")).ToList();
    private int _nextId = 1000;

    public Task<IReadOnlyList<User>> GetAllAsync()
    {
        lock (_lock)
            return Task.FromResult<IReadOnlyList<User>>(_students.Select(s => s.User)
                .OrderBy(u => u.ClassName).ThenBy(u => u.StudentNumber).ToList());
    }

    public Task<IReadOnlyList<string>> AddAsync(IReadOnlyList<NewStudent> students)
    {
        lock (_lock)
        {
            var added = new List<string>();
            foreach (var s in students.Where(s => _students.All(x => x.User.StudentNumber != s.Number)).ToList())
            {
                _students.Add((NewUser(_nextId++, s.Number, s.FullName, s.ClassName), s.Password));
                added.Add(s.Number);
            }
            return Task.FromResult<IReadOnlyList<string>>(added);
        }
    }

    public Task UpdateAsync(int id, string fullName, string className, string? newPassword)
    {
        lock (_lock)
        {
            int i = _students.FindIndex(s => s.User.Id == id);
            if (i >= 0)
                _students[i] = (NewUser(id, _students[i].User.StudentNumber!, fullName, className),
                                string.IsNullOrEmpty(newPassword) ? _students[i].Password : newPassword);
        }
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(int id)
    {
        lock (_lock) return Task.FromResult(_students.RemoveAll(s => s.User.Id == id) > 0);
    }

    /// <summary>Numara listede yoksa Known=false döner (demo girişi herhangi bir numarayı kabul eder).</summary>
    public (bool Known, User? User) Check(string number, string password)
    {
        lock (_lock)
        {
            int i = _students.FindIndex(s => s.User.StudentNumber == number);
            return i < 0 ? (false, null) : (true, _students[i].Password == password ? _students[i].User : null);
        }
    }

    private static User NewUser(int id, string number, string fullName, string className) => new()
    {
        Id = id, Username = number, StudentNumber = number, FullName = fullName,
        ClassName = className, Role = UserRole.Ogrenci
    };
}
