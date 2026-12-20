using Dapper;
using Npgsql;
using SinavSistemi.Shared.Converters;
using SinavSistemi.Shared.Models;

namespace SinavSistemi.Egitmen.Services.Data;

/// <summary>Sınavlar, teslimler, sonuçlar ve loglar (PostgreSQL + log dosyası).</summary>
public sealed class PgExamService(NpgsqlDataSource dataSource, IAuthService auth, LogFileWriter logFile) : IExamService
{
    /// <summary>logs.source VARCHAR(50): daha uzun kaynak adı INSERT'i patlatmasın.</summary>
    private const int MaxSourceLength = 50;

    // ------------------------------------------------------------------ sınavlar

    /// <summary>
    /// Sınavlar + soruları (order_no sırasıyla), her soru şık ve testleriyle.
    /// Silinmiş (is_deleted) sorular da yüklenir: geçmiş sınavın parçasıdır.
    /// N+1 yok: 1) sınavlar + exam_questions, 2) tüm soruların tam hali (= ANY(@ids)).
    /// </summary>
    public async Task<IReadOnlyList<Exam>> GetExamsAsync()
    {
        await using var conn = await dataSource.OpenConnectionAsync();

        List<ExamRow> examRows;
        List<ExamQuestionRow> links;
        await using (var grid = await conn.QueryMultipleAsync(
            """
            SELECT id, title, COALESCE(class_name, '') AS class_name, duration_minutes, status,
                   test_case_weight, complexity_weight, started_at
            FROM exams
            ORDER BY created_at DESC, id DESC;

            SELECT exam_id, question_id, order_no AS "order", points
            FROM exam_questions
            ORDER BY exam_id, order_no;
            """))
        {
            examRows = (await grid.ReadAsync<ExamRow>()).ToList();
            links = (await grid.ReadAsync<ExamQuestionRow>()).ToList();
        }

        var questions = await QuestionData.GetByIdsAsync(conn, links.Select(l => l.QuestionId).Distinct().ToArray());
        var linksByExam = links.ToLookup(l => l.ExamId);

        return examRows.Select(r =>
        {
            var exam = r.ToExam();
            exam.Questions = linksByExam[r.Id]
                .Select(l => new ExamQuestion { Question = questions[l.QuestionId], Order = l.Order, Points = l.Points })
                .ToList();
            return exam;
        }).ToList();
    }

    /// <summary>
    /// Tek transaction. Id == 0 → INSERT, değilse UPDATE.
    /// exam_questions satırları silinip yeniden eklenir (bu tabloya dışarıdan referans yok).
    /// </summary>
    public async Task<Exam> SaveAsync(Exam exam)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var p = new
        {
            id = exam.Id,
            title = exam.Title,
            className = exam.ClassName,
            durationMinutes = exam.DurationMinutes,
            status = exam.Status.ToString(),
            testCaseWeight = exam.TestCaseWeight,
            complexityWeight = exam.ComplexityWeight,
            startedAt = exam.StartedAt,
            createdBy = auth.CurrentSession?.User.Id
        };

        if (exam.Id == 0)
        {
            // Boş sınıf adı NULL saklanır (NULLIF), okurken COALESCE ile "" olur
            exam.Id = await conn.QuerySingleAsync<int>(
                """
                INSERT INTO exams (title, class_name, duration_minutes, status, test_case_weight,
                                   complexity_weight, started_at, created_by)
                VALUES (@title, NULLIF(@className, ''), @durationMinutes, @status, @testCaseWeight,
                        @complexityWeight, @startedAt, @createdBy)
                RETURNING id
                """, p, tx);
        }
        else
        {
            int affected = await conn.ExecuteAsync(
                """
                UPDATE exams
                SET title = @title, class_name = NULLIF(@className, ''), duration_minutes = @durationMinutes,
                    status = @status, test_case_weight = @testCaseWeight, complexity_weight = @complexityWeight,
                    started_at = @startedAt
                WHERE id = @id
                """, p, tx);
            if (affected == 0) throw new InvalidOperationException($"Sınav #{exam.Id} bulunamadı.");
        }

        await conn.ExecuteAsync("DELETE FROM exam_questions WHERE exam_id = @examId", new { examId = exam.Id }, tx);
        // Dapper, liste verilince komutu her eleman için çalıştırır
        await conn.ExecuteAsync(
            "INSERT INTO exam_questions (exam_id, question_id, order_no, points) VALUES (@examId, @questionId, @order, @points)",
            exam.Questions.Select(q => new { examId = exam.Id, questionId = q.Question.Id, order = q.Order, points = q.Points }),
            tx);

        await tx.CommitAsync();
        return exam;
    }

    public async Task UpdateStatusAsync(int examId, ExamStatus status, DateTime? startedAt)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        // COALESCE: startedAt null gelirse (ör. sınav bitirilirken) mevcut başlama zamanı korunur
        await conn.ExecuteAsync(
            "UPDATE exams SET status = @status, started_at = COALESCE(@startedAt, started_at) WHERE id = @examId",
            new { examId, status = status.ToString(), startedAt });
    }

    // ------------------------------------------------------------------ teslimler ve sonuçlar

    /// <summary>
    /// Tek transaction: submissions (+ RETURNING id) ve her cevap için answers.
    /// Çift teslimde uq_submissions_exam_student ihlali → PostgresException (SqlState 23505) fırlar; çağıran yakalar.
    /// </summary>
    public async Task SaveSubmissionAsync(Submission submission)
    {
        if (submission.Student.Id == 0)
            throw new InvalidOperationException(
                $"Teslim kaydedilemedi: öğrencinin veritabanı id'si yok ({submission.Student.StudentNumber}). " +
                "Öğrenci PgStudentAuthenticator ile doğrulanmış olmalı.");

        await using var conn = await dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        submission.Id = await conn.QuerySingleAsync<int>(
            """
            INSERT INTO submissions (exam_id, student_id, submitted_at, client_ip, earned_points, max_points,
                                     correct_count, graded_count, score)
            VALUES (@examId, @studentId, @submittedAt, @ipAddress, @earnedPoints, @maxPoints,
                    @correctCount, @gradedCount, @score)
            RETURNING id
            """,
            new
            {
                examId = submission.ExamId,
                studentId = submission.Student.Id,
                submittedAt = submission.SubmittedAt,
                ipAddress = submission.IpAddress,
                earnedPoints = submission.EarnedPoints,
                maxPoints = submission.MaxPoints,
                correctCount = submission.CorrectCount,
                gradedCount = submission.GradedCount,
                score = submission.Score
            }, tx);

        await conn.ExecuteAsync(
            """
            INSERT INTO answers (submission_id, question_id, selected_option_id, answer_text, code,
                                 is_correct, earned_points, is_pending)
            VALUES (@submissionId, @questionId, @selectedOptionId, @text, @code, @isCorrect, @earnedPoints, @isPending)
            """,
            submission.Answers.Select(a => new
            {
                submissionId = submission.Id,
                questionId = a.QuestionId,
                selectedOptionId = a.SelectedOptionId,
                text = a.Text,
                code = a.Code,
                isCorrect = a.IsCorrect,
                earnedPoints = a.EarnedPoints,
                isPending = a.IsPending
            }), tx);

        await tx.CommitAsync();
    }

    /// <summary>
    /// Tek transaction: submissions toplamları + kodlama cevaplarının answers satırları + code_results.
    /// answers satırı (submission_id, question_id) ile bulunur (uq_answers_submission_question).
    /// code_results ON CONFLICT ile yazılır: aynı teslim yeniden değerlendirilirse eski sonuç ezilir.
    /// </summary>
    public async Task UpdateCodeGradingAsync(Submission submission)
    {
        if (submission.Id == 0)
            throw new InvalidOperationException("Kod puanı güncellenemedi: teslim henüz kaydedilmemiş (Id = 0).");

        var coded = submission.Answers.Where(a => a.CodeResult is not null || a.IsPending).ToList();

        await using var conn = await dataSource.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await conn.ExecuteAsync(
            """
            UPDATE submissions
            SET earned_points = @earnedPoints, max_points = @maxPoints,
                correct_count = @correctCount, graded_count = @gradedCount, score = @score
            WHERE id = @id
            """,
            new
            {
                id = submission.Id,
                earnedPoints = submission.EarnedPoints,
                maxPoints = submission.MaxPoints,
                correctCount = submission.CorrectCount,
                gradedCount = submission.GradedCount,
                score = submission.Score
            }, tx);

        await conn.ExecuteAsync(
            """
            UPDATE answers
            SET is_correct = @isCorrect, earned_points = @earnedPoints, is_pending = @isPending
            WHERE submission_id = @submissionId AND question_id = @questionId
            """,
            coded.Select(a => new
            {
                submissionId = submission.Id,
                questionId = a.QuestionId,
                isCorrect = a.IsCorrect,
                earnedPoints = a.EarnedPoints,
                isPending = a.IsPending
            }), tx);

        await conn.ExecuteAsync(
            """
            INSERT INTO code_results (answer_id, compiled, compiler_output, passed_tests, total_tests,
                                      measured_time, measured_space, analysis_detail)
            SELECT a.id, @compiled, @compilerOutput, @passedTests, @totalTests, @measuredTime, @measuredSpace,
                   @analysisDetail
            FROM answers a
            WHERE a.submission_id = @submissionId AND a.question_id = @questionId
            ON CONFLICT (answer_id) DO UPDATE
            SET compiled = EXCLUDED.compiled, compiler_output = EXCLUDED.compiler_output,
                passed_tests = EXCLUDED.passed_tests, total_tests = EXCLUDED.total_tests,
                measured_time = EXCLUDED.measured_time, measured_space = EXCLUDED.measured_space,
                analysis_detail = EXCLUDED.analysis_detail
            """,
            coded.Where(a => a.CodeResult is not null).Select(a => new
            {
                submissionId = submission.Id,
                questionId = a.QuestionId,
                compiled = a.CodeResult!.Compiled,
                compilerOutput = a.CodeResult.CompilerOutput,
                passedTests = a.CodeResult.PassedTests,
                totalTests = a.CodeResult.TotalTests,
                // Enum adı ('ONLogN'), questions.expected_*_complexity ile aynı biçim. Ölçülemediyse NULL.
                measuredTime = a.CodeResult.MeasuredTime?.ToString(),
                measuredSpace = a.CodeResult.MeasuredSpace?.ToString(),
                analysisDetail = a.CodeResult.ComplexityDetail
            }), tx);

        await tx.CommitAsync();
    }

    public async Task<IReadOnlyList<Submission>> GetSubmissionsAsync(int examId)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        await using var grid = await conn.QueryMultipleAsync(
            """
            SELECT s.id, s.submitted_at, COALESCE(s.client_ip, '') AS ip_address,
                   COALESCE(s.earned_points, 0) AS earned_points, COALESCE(s.max_points, 0) AS max_points,
                   COALESCE(s.correct_count, 0) AS correct_count, COALESCE(s.graded_count, 0) AS graded_count,
                   COALESCE(s.score, 0) AS score,
                   u.id AS student_id, u.username, u.full_name, u.student_number, u.class_name
            FROM submissions s
            JOIN users u ON u.id = s.student_id
            WHERE s.exam_id = @examId
            ORDER BY s.submitted_at, s.id;

            SELECT a.submission_id, a.question_id, a.selected_option_id, a.answer_text AS text, a.code,
                   a.is_correct, a.earned_points, a.is_pending,
                   (c.answer_id IS NOT NULL) AS has_code_result,
                   COALESCE(c.compiled, false) AS compiled, COALESCE(c.compiler_output, '') AS compiler_output,
                   COALESCE(c.passed_tests, 0) AS passed_tests, COALESCE(c.total_tests, 0) AS total_tests,
                   c.measured_time, c.measured_space, c.analysis_detail
            FROM answers a
            JOIN submissions s ON s.id = a.submission_id
            LEFT JOIN code_results c ON c.answer_id = a.id
            WHERE s.exam_id = @examId
            ORDER BY a.submission_id, a.id;
            """, new { examId });

        var submissions = (await grid.ReadAsync<SubmissionRow>()).ToList();
        var answers = (await grid.ReadAsync<AnswerRow>()).ToLookup(a => a.SubmissionId);
        return submissions.Select(s => s.ToSubmission(examId, answers[s.Id])).ToList();
    }

    public async Task<IReadOnlyList<ResultRow>> GetResultsAsync(int examId)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        // Zaman/yer karmaşıklığı: öğrencinin kodlama cevaplarının ölçülen değerleri (soru sırasıyla, virgülle).
        // Enum adları ('ONLogN') burada okunur, ekranda gösterilecek biçime ("O(n log n)") C#'ta çevrilir.
        var rows = await conn.QueryAsync<ResultRow>(
            """
            SELECT COALESCE(u.student_number, u.username) AS student_number,
                   u.full_name,
                   COALESCE(u.class_name, '')     AS class_name,
                   COALESCE(s.correct_count, 0)   AS correct_count,
                   an.total_questions,
                   an.pending_count,
                   COALESCE(s.score, 0)           AS score,
                   s.submitted_at,
                   cx.time_complexity,
                   cx.space_complexity
            FROM submissions s
            JOIN users u ON u.id = s.student_id
            -- Teslimde sınavın her sorusu için bir answers satırı vardır (cevaplanmamış olsa da)
            CROSS JOIN LATERAL (
                SELECT count(*)::int                             AS total_questions,
                       (count(*) FILTER (WHERE a.is_pending))::int AS pending_count
                FROM answers a
                WHERE a.submission_id = s.id
            ) an
            LEFT JOIN LATERAL (
                SELECT string_agg(COALESCE(c.measured_time, '?'), ', ' ORDER BY eq.order_no)  AS time_complexity,
                       string_agg(COALESCE(c.measured_space, '?'), ', ' ORDER BY eq.order_no) AS space_complexity
                FROM answers a
                JOIN code_results c    ON c.answer_id = a.id
                JOIN exam_questions eq ON eq.exam_id = s.exam_id AND eq.question_id = a.question_id
                WHERE a.submission_id = s.id
                  AND (c.measured_time IS NOT NULL OR c.measured_space IS NOT NULL)
            ) cx ON true
            WHERE s.exam_id = @examId
            ORDER BY s.score DESC NULLS LAST, s.submitted_at
            """, new { examId });

        var list = rows.ToList();
        foreach (var r in list)
        {
            r.TimeComplexity = ComplexityText.ToDisplayList(r.TimeComplexity);
            r.SpaceComplexity = ComplexityText.ToDisplayList(r.SpaceComplexity);
        }
        return list;
    }

    public async Task<IReadOnlyCollection<string>> GetSubmittedStudentNumbersAsync(int examId)
    {
        await using var conn = await dataSource.OpenConnectionAsync();
        var numbers = await conn.QueryAsync<string>(
            """
            SELECT COALESCE(u.student_number, u.username)
            FROM submissions s
            JOIN users u ON u.id = s.student_id
            WHERE s.exam_id = @examId
            """, new { examId });
        return numbers.ToList();
    }

    // ------------------------------------------------------------------ loglar

    /// <summary>En yeni üstte. examId verilirse sadece o sınavın logları.</summary>
    public async Task<IReadOnlyList<LogEntry>> GetLogsAsync(int? examId = null)
    {
        const string allSql = """
            SELECT created_at AS time, level, source, message
            FROM logs
            ORDER BY created_at DESC, id DESC
            """;
        const string byExamSql = """
            SELECT created_at AS time, level, source, message
            FROM logs
            WHERE exam_id = @examId
            ORDER BY created_at DESC, id DESC
            """;

        await using var conn = await dataSource.OpenConnectionAsync();
        var rows = examId is null
            ? await conn.QueryAsync<LogRow>(allSql)
            : await conn.QueryAsync<LogRow>(byExamSql, new { examId });
        return rows.Select(r => r.ToEntry()).ToList();
    }

    /// <summary>
    /// Önce dosyaya, sonra veritabanına yazar. Biri başarısız olsa da diğeri denenir;
    /// hata varsa sonunda fırlatılır (TcpExamServer yakalar, sunucu durmaz).
    /// </summary>
    public async Task AddLogAsync(LogEntry entry, int? examId)
    {
        Exception? fileError = null;
        try { await logFile.AppendAsync(entry); }
        catch (Exception ex) { fileError = ex; }

        var source = entry.Source.Length > MaxSourceLength ? entry.Source[..MaxSourceLength] : entry.Source;
        await using (var conn = await dataSource.OpenConnectionAsync())
        {
            await conn.ExecuteAsync(
                "INSERT INTO logs (exam_id, created_at, level, source, message) VALUES (@examId, @time, @level, @source, @message)",
                new { examId, time = entry.Time, level = entry.Level.ToString(), source, message = entry.Message });
        }

        if (fileError is not null) throw fileError;
    }

    // ------------------------------------------------------------------ satır sınıfları

    private sealed class ExamRow
    {
        public int Id { get; set; }
        public string Title { get; set; } = "";
        public string ClassName { get; set; } = "";
        public int DurationMinutes { get; set; }
        public string Status { get; set; } = "";
        public double TestCaseWeight { get; set; }
        public double ComplexityWeight { get; set; }
        public DateTime? StartedAt { get; set; }

        public Exam ToExam() => new()
        {
            Id = Id,
            Title = Title,
            ClassName = ClassName,
            DurationMinutes = DurationMinutes,
            Status = Enum.Parse<ExamStatus>(Status),
            TestCaseWeight = TestCaseWeight,
            ComplexityWeight = ComplexityWeight,
            StartedAt = StartedAt
        };
    }

    private sealed class ExamQuestionRow
    {
        public int ExamId { get; set; }
        public int QuestionId { get; set; }
        public int Order { get; set; }
        public int Points { get; set; }
    }

    private sealed class SubmissionRow
    {
        public int Id { get; set; }
        public DateTime SubmittedAt { get; set; }
        public string IpAddress { get; set; } = "";
        public int EarnedPoints { get; set; }
        public int MaxPoints { get; set; }
        public int CorrectCount { get; set; }
        public int GradedCount { get; set; }
        public double Score { get; set; }
        public int StudentId { get; set; }
        public string Username { get; set; } = "";
        public string FullName { get; set; } = "";
        public string? StudentNumber { get; set; }
        public string? ClassName { get; set; }

        public Submission ToSubmission(int examId, IEnumerable<AnswerRow> answers) => new()
        {
            Id = Id,
            ExamId = examId,
            SubmittedAt = SubmittedAt,
            IpAddress = IpAddress,
            EarnedPoints = EarnedPoints,
            MaxPoints = MaxPoints,
            CorrectCount = CorrectCount,
            GradedCount = GradedCount,
            Score = Score,
            Student = new User
            {
                Id = StudentId, Username = Username, FullName = FullName,
                StudentNumber = StudentNumber, ClassName = ClassName, Role = UserRole.Ogrenci
            },
            Answers = answers.Select(a => a.ToAnswer()).ToList()
        };
    }

    private sealed class AnswerRow
    {
        public int SubmissionId { get; set; }
        public int QuestionId { get; set; }
        public int? SelectedOptionId { get; set; }
        public string? Text { get; set; }
        public string? Code { get; set; }
        public bool? IsCorrect { get; set; }
        public int? EarnedPoints { get; set; }
        public bool IsPending { get; set; }
        public bool HasCodeResult { get; set; }
        public bool Compiled { get; set; }
        public string CompilerOutput { get; set; } = "";
        public int PassedTests { get; set; }
        public int TotalTests { get; set; }
        public string? MeasuredTime { get; set; }
        public string? MeasuredSpace { get; set; }
        public string? AnalysisDetail { get; set; }

        public StudentAnswer ToAnswer() => new()
        {
            QuestionId = QuestionId, SelectedOptionId = SelectedOptionId, Text = Text, Code = Code,
            IsCorrect = IsCorrect, EarnedPoints = EarnedPoints, IsPending = IsPending,
            CodeResult = !HasCodeResult ? null : new CodeRunResult
            {
                Compiled = Compiled, CompilerOutput = CompilerOutput, PassedTests = PassedTests, TotalTests = TotalTests,
                MeasuredTime = QuestionData.ParseComplexity(MeasuredTime),
                MeasuredSpace = QuestionData.ParseComplexity(MeasuredSpace),
                // Ayrı kolon yok: analiz yapıldıysa (başarısız olsa da) analysis_detail her zaman yazılır
                ComplexityAnalyzed = AnalysisDetail is not null,
                ComplexityDetail = AnalysisDetail
            }
        };
    }

    private sealed class LogRow
    {
        public DateTime Time { get; set; }
        public string Level { get; set; } = "";
        public string Source { get; set; } = "";
        public string Message { get; set; } = "";

        public LogEntry ToEntry() => new()
        {
            Time = Time,
            Level = Enum.Parse<LogLevel>(Level),
            Source = Source,
            Message = Message
        };
    }
}
