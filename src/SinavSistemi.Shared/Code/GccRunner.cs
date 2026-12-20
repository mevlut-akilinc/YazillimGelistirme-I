using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Shared.Code;

/// <summary>
/// C kodunu gcc ile derleyip çalıştırır.
/// Ogrenci.exe: "Derle ve test et" (yalnızca görünür testler) → CompileAndTestAsync.
/// Egitmen.exe: teslimden sonra CompileAsync ile bir kez derler; aynı program önce testlerle (TestAsync),
/// sonra karmaşıklık analizi için büyüyen girdilerle (CompiledProgram.RunAsync) çalıştırılır.
/// </summary>
public class GccRunner
{
    /// <summary>gcc PATH'te değilse tam yol verin (ör. C:\msys64\ucrt64\bin\gcc.exe).</summary>
    public string GccPath { get; set; } = "gcc";
    public TimeSpan CompileTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan RunTimeout { get; set; } = TimeSpan.FromSeconds(2);

    public async Task<bool> IsAvailableAsync()
    {
        try
        {
            var r = await ProcessRunner.RunAsync(GccPath, "--version", null, TimeSpan.FromSeconds(5));
            return r.ExitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Derle + testleri çalıştır + programı sil. Öğrenci ekranındaki "Derle ve test et".</summary>
    public async Task<CodeRunResult> CompileAndTestAsync(string code, IReadOnlyList<TestCase> tests)
    {
        var compile = await CompileAsync(code);
        if (compile.Program is null) return compile.ToFailedResult(tests.Count);

        using var program = compile.Program;
        return await TestAsync(program, tests);
    }

    /// <summary>
    /// Kodu geçici bir klasörde derler. Başarılıysa Program dolu döner; çağıran Dispose etmelidir (klasörü siler).
    /// </summary>
    public async Task<CompileResult> CompileAsync(string code)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SinavSistemi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        await LowerIntegrityAsync(dir);
        var src = Path.Combine(dir, "main.c");
        var exe = Path.Combine(dir, "main.exe");
        bool keep = false;

        try
        {
            await File.WriteAllTextAsync(src, code);

            ProgramRun gcc;
            try
            {
                gcc = await ProcessRunner.RunAsync(GccPath, $"-std=c11 -O0 \"{src}\" -o \"{exe}\" -lm", null, CompileTimeout);
            }
            catch (Exception ex)
            {
                // gcc hiç başlamadı: öğrencinin hatası değil, ortam sorunu (Egitmen.exe bunu puanlamaz, bekletir)
                return new CompileResult(false, true, "gcc çalıştırılamadı: " + ex.Message, null);
            }

            if (gcc.ExitCode != 0 || !File.Exists(exe))
                // Geçici klasör yolunu kısaltıp öğrenciye sade hata göster
                return new CompileResult(false, false,
                    (gcc.StdErr + gcc.StdOut).Replace(src, "main.c").Replace(src.Replace('\\', '/'), "main.c").Trim(), null);

            keep = true;
            return new CompileResult(true, false, "", new CompiledProgram(dir, exe));
        }
        finally
        {
            if (!keep) CompiledProgram.TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// Klasörü "düşük bütünlük" düzeyine alır. İçinde derlenen program da bu düzeyde çalışır: kendi klasörü dışında
    /// hiçbir dosyayı değiştiremez veya silemez (okumayı engellemez).
    /// </summary>
    private static async Task LowerIntegrityAsync(string dir)
    {
        var icacls = Path.Combine(Environment.SystemDirectory, "icacls.exe");
        await ProcessRunner.RunAsync(icacls, $"\"{dir}\" /setintegritylevel (OI)(CI)L", null, TimeSpan.FromSeconds(5));
    }

    /// <summary>Derlenmiş programı her test case'in girdisiyle çalıştırıp çıktıyı karşılaştırır.</summary>
    public async Task<CodeRunResult> TestAsync(CompiledProgram program, IReadOnlyList<TestCase> tests)
    {
        int passed = 0;
        var details = new List<string>();
        foreach (var (t, i) in tests.Select((t, i) => (t, i + 1)))
        {
            var run = await program.RunAsync(t.Input, RunTimeout);
            bool ok = run.Finished && Normalize(run.StdOut) == Normalize(t.ExpectedOutput);
            if (ok) passed++;
            var status = run.TimedOut ? "süre aşımı"
                : run.OutputTooLarge ? "çok fazla çıktı"
                : ok ? "geçti"
                : "yanlış çıktı";
            details.Add($"Test {i}: {status}\n{DescribeOutputs(t.ExpectedOutput, run.StdOut)}");
        }

        return new CodeRunResult
        {
            Compiled = true,
            CompilerOutput = string.Join("\n\n", details),
            PassedTests = passed,
            TotalTests = tests.Count
        };
    }

    private const int MaxShownChars = 1000;
    private const int MaxShownLines = 20;

    /// <summary>Beklenen çıktı ile programın çıktısı alt alta. Biri çok satırlıysa ikisi de ayrı satırlardan başlar.</summary>
    private static string DescribeOutputs(string expected, string actual)
    {
        expected = Shorten(expected);
        actual = Shorten(actual);
        var start = expected.Contains('\n') || actual.Contains('\n') ? "\n    " : " ";
        return $"  Beklenen çıktı:{start}{expected.Replace("\n", "\n    ")}\n"
             + $"  Kodun çıktısı :{start}{actual.Replace("\n", "\n    ")}";
    }

    /// <summary>
    /// Çıktıyı ekranda ve veritabanında saklanabilir hale getirir: program MB'larca yazı veya PostgreSQL'in metin olarak
    /// kabul etmediği NUL karakteri yazdırabilir. Yalnızca gösterim içindir, karşılaştırma tam çıktıyla yapılır.
    /// </summary>
    private static string Shorten(string s)
    {
        bool cut = s.Length > MaxShownChars;
        if (cut) s = s[..(char.IsHighSurrogate(s[MaxShownChars - 1]) ? MaxShownChars - 1 : MaxShownChars)];

        var lines = Normalize(s).Split('\n');
        if (lines.Length > MaxShownLines) (lines, cut) = (lines[..MaxShownLines], true);

        var text = string.Concat(string.Join("\n", lines).Select(c => char.IsControl(c) && c is not ('\n' or '\t') ? '\uFFFD' : c));
        return cut ? text + " … (kısaltıldı)" : text.Length == 0 ? "(boş)" : text;
    }

    /// <summary>Satır sonu ve sondaki boşluk farklarını yok say.</summary>
    private static string Normalize(string s)
        => string.Join("\n", s.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd())).Trim();
}

/// <summary>Derleme sonucu. Success ise Program dolu.</summary>
public sealed record CompileResult(bool Success, bool RunnerFailed, string Output, CompiledProgram? Program)
{
    public CodeRunResult ToFailedResult(int totalTests) => new()
    {
        Compiled = false,
        RunnerFailed = RunnerFailed,
        CompilerOutput = Output,
        TotalTests = totalTests
    };
}

/// <summary>Programın bir kez çalıştırılmasının sonucu ve ölçümleri.</summary>
public sealed record ProgramRun(
    string StdOut,
    string StdErr,
    int ExitCode,
    bool TimedOut,
    bool OutputTooLarge,
    TimeSpan Elapsed,
    long PeakMemoryBytes)
{
    /// <summary>Süre veya çıktı sınırına takılmadan kendisi bitti.</summary>
    public bool Finished => !TimedOut && !OutputTooLarge;
}

/// <summary>Derlenmiş main.exe. Dispose geçici klasörü siler.</summary>
public sealed class CompiledProgram : IDisposable
{
    internal CompiledProgram(string directory, string exePath)
    {
        Directory = directory;
        ExePath = exePath;
    }

    public string Directory { get; }
    public string ExePath { get; }

    public Task<ProgramRun> RunAsync(string? stdin, TimeSpan timeout) => ProcessRunner.RunAsync(ExePath, "", stdin, timeout, untrustedIn: Directory);

    public void Dispose() => TryDeleteDirectory(Directory);

    internal static void TryDeleteDirectory(string dir)
    {
        try { System.IO.Directory.Delete(dir, true); } catch { /* dosya kilitliyse sonra silinir */ }
    }
}

/// <summary>
/// Süreç çalıştırma + ölçüm. Öğrenci kodu güvenilmez olduğu için:
///  - Süre sınırı stdin yazılırken de geçerlidir (girdiyi hiç okumayan program yazmayı sonsuza kadar kilitleyemez).
///  - Çıktı en fazla <see cref="MaxOutputChars"/> karakter okunur; aşılırsa program durdurulur
///    (sonsuz döngüde printf eğitmen bilgisayarının belleğini dolduramaz).
///  - Öğrenci programı <see cref="ProcessLimits"/> ile sınırlanır: alt süreç açamaz, bellek sınırı vardır.
/// </summary>
internal static class ProcessRunner
{
    public const int MaxOutputChars = 16_000_000;   // ~32 MB; sıralama gibi n sayı yazdıran programlar büyük n'de MB'larca çıktı üretir

    /// <summary>main.c UTF-8 yazılır, program da UTF-8 yazar. Belirtilmezse Windows'un kod sayfası kullanılır ve Türkçe çıktı yanlış sayılır.</summary>
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <param name="untrustedIn">Dolu ise çalıştırılan öğrenci programıdır: sınırlar uygulanır ve bu klasörde çalışır. gcc için boş (gcc alt süreç açar).</param>
    public static async Task<ProgramRun> RunAsync(string file, string args, string? stdin, TimeSpan timeout,
                                                    string? untrustedIn = null)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = untrustedIn ?? ""
        };

        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(file + " başlatılamadı");
        using var limits = untrustedIn is null ? null : ProcessLimits.Apply(p);
        using var cts = new CancellationTokenSource(timeout);

        bool tooLarge = false;
        void Overflow() { tooLarge = true; TryKill(p); }

        var outTask = ReadCappedAsync(p.StandardOutput, Overflow);
        var errTask = ReadCappedAsync(p.StandardError, Overflow);
        var inTask = WriteInputAsync(p, stdin, cts.Token);

        bool timedOut = false;
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            timedOut = true;
            TryKill(p);
            await p.WaitForExitAsync();
        }
        sw.Stop();

        await inTask;
        var stdout = await outTask;
        var stderr = await errTask;

        return new ProgramRun(stdout, stderr, timedOut || tooLarge ? -1 : p.ExitCode, timedOut, tooLarge,
                              sw.Elapsed, PeakWorkingSet(p));
    }

    private static async Task WriteInputAsync(Process p, string? stdin, CancellationToken ct)
    {
        try
        {
            if (stdin is not null) await p.StandardInput.WriteAsync(stdin.AsMemory(), ct);
            p.StandardInput.Close();
        }
        // Program girdiyi okumadan bitti (kırık boru) ya da süre doldu: önemli değil, sonuç çıkış durumundan anlaşılır
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException) { }
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, Action onOverflow)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0)
        {
            if (sb.Length + n > MaxOutputChars)
            {
                onOverflow();
                break;
            }
            sb.Append(buffer, 0, n);
        }
        return sb.ToString();
    }

    private static void TryKill(Process p)
    {
        try { p.Kill(true); } catch { /* zaten bitmiş */ }
    }

    // ---- bellek ölçümü
    // Process.PeakWorkingSet64 süreç bittikten sonra okunamaz. Süreç tutamacı (handle) ise açık kaldığı için
    // Windows'un GetProcessMemoryInfo'su bitmiş sürecin de en yüksek bellek kullanımını verir.

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCounters counters, uint size);

    /// <summary>En yüksek fiziksel bellek (peak working set), bayt. Okunamazsa 0.</summary>
    private static long PeakWorkingSet(Process p)
    {
        try
        {
            uint size = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
            return GetProcessMemoryInfo(p.Handle, out var c, size) ? (long)c.PeakWorkingSetSize : 0;
        }
        catch { return 0; }
    }
}
