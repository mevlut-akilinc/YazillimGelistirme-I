using Dapper;
using Npgsql;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Services.Data;

/// <summary>Öğrenci hesapları: users tablosunda role = 'Ogrenci' olan satırlar. Kullanıcı adı = öğrenci numarası.</summary>
public sealed class PgStudentService(NpgsqlDataSource dataSource) : IStudentService
{
    public async Task<IReadOnlyList<User>> GetAllAsync()
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        var rows = await conn.QueryAsync<UserRow>(
            """
            SELECT id, username, full_name, role, student_number, class_name
            FROM users
            WHERE role = 'Ogrenci'
            ORDER BY class_name NULLS LAST, student_number
            """);
        return rows.Select(r => r.ToUser()).ToList();
    }

    public async Task<IReadOnlyList<string>> AddAsync(IReadOnlyList<NewStudent> students)
    {
        // BCrypt kasıtlı yavaştır; hash'ler transaction açılmadan, paralel hesaplanır
        var hashed = await Task.Run(() => students.AsParallel().AsOrdered()
            .Select(s => (Student: s, Hash: PasswordCheck.Hash(s.Password))).ToList());

        var added = new List<string>();
        await using var conn = await dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        foreach (var (s, hash) in hashed)
        {
            int rows = await conn.ExecuteAsync(
                """
                INSERT INTO users (username, password_hash, full_name, role, student_number, class_name)
                VALUES (@Number, @hash, @FullName, 'Ogrenci', @Number, NULLIF(@ClassName, ''))
                ON CONFLICT DO NOTHING
                """,
                new { s.Number, hash, s.FullName, s.ClassName }, tx);
            if (rows == 1) added.Add(s.Number);
        }
        await tx.CommitAsync();
        return added;
    }

    public async Task UpdateAsync(int id, string fullName, string className, string? newPassword)
    {
        var hash = string.IsNullOrEmpty(newPassword) ? null : await Task.Run(() => PasswordCheck.Hash(newPassword));
        await using var conn = await dataSource.OpenConnectionAsync();
        await conn.ExecuteAsync(
            """
            UPDATE users
            SET full_name = @fullName, class_name = NULLIF(@className, ''), password_hash = COALESCE(@hash, password_hash)
            WHERE id = @id AND role = 'Ogrenci'
            """,
            new { id, fullName, className, hash });
    }

    public async Task<bool> DeleteAsync(int id)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        return await conn.ExecuteAsync(
            """
            DELETE FROM users u
            WHERE u.id = @id AND u.role = 'Ogrenci'
              AND NOT EXISTS (SELECT 1 FROM submissions s WHERE s.student_id = u.id)
            """,
            new { id }) == 1;
    }
}
