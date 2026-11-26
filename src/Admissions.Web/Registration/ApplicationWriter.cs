using System.Text;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.DataProtection;
using Npgsql;

namespace Admissions.Web.Registration;

internal static class ApplicationWriter
{
    internal static async Task<(long Id, byte[] Fingerprint)?> FindSubmissionAsync(NpgsqlDataSource database,
        SubmissionAttempt attempt, CancellationToken cancellationToken)
    {
        await using var command = database.CreateCommand("""
            SELECT id, submission_fingerprint FROM applications WHERE submission_flow = $1 AND submission_key = $2
            """);
        command.Parameters.AddWithValue(attempt.Flow);
        command.Parameters.AddWithValue(attempt.Key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetInt64(0), reader.GetFieldValue<byte[]>(1)) : null;
    }

    internal static async Task<long> SaveAsync(NpgsqlDataSource database, PrivateFileStore storage, IDataProtectionProvider protection,
        ILogger logger, string semester, SubmissionAttempt attempt, IReadOnlyDictionary<string, string> data,
        IFormFileCollection files, byte[] mergedTranscript, CancellationToken cancellationToken)
    {
        string Value(string field) => data.GetValueOrDefault(field, "").Trim();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var storedKeys = new List<string>();
        var commitStarted = false;

        // 先取得報名 ID；既有的同學期證號唯一約束會在任何附件落盤前攔下重複建檔。
        const string insertApplication = """
            INSERT INTO applications (
                smtr, identity_type, identity_number, applicant_name, sex, birth_date,
                telephone, mobile, email, city, district, postal_code, address,
                emergency_name, emergency_relation, emergency_telephone, emergency_mobile,
                education_type, qualification_code, school_name, school_department, leaving_month,
                resume_mode, resume_text1, resume_text2, resume_text3, submission_flow, submission_key, submission_fingerprint,
                query_code_hash, query_code_protected, query_code_visible_until)
            VALUES (
                @smtr, @identity_type, @identifier, @applicant_name, @sex, CAST(@birth_date AS date),
                NULLIF(@telephone, ''), @mobile, @email, @city, @district, @postal_code, @address,
                @emergency_name, @emergency_relation, @emergency_telephone, @emergency_mobile,
                @education_type, @qualification, NULLIF(@school_name, ''), NULLIF(@school_department, ''),
                CAST(NULLIF(@leaving_month, '') AS date),
                @resume_mode, NULLIF(@resume_1, ''), NULLIF(@resume_2, ''), NULLIF(@resume_3, ''),
                @submission_flow, @submission_key, @submission_fingerprint,
                @query_code_hash, @query_code_protected, clock_timestamp() + interval '10 minutes')
            RETURNING id
            """;
        await using var application = new NpgsqlCommand(insertApplication, connection, transaction);
        application.Parameters.AddWithValue("smtr", semester);
        application.Parameters.AddWithValue("submission_flow", attempt.Flow);
        application.Parameters.AddWithValue("submission_key", attempt.Key);
        application.Parameters.AddWithValue("submission_fingerprint", attempt.Fingerprint);
        var queryCode = ApplicationQueryCode.Issue(protection, attempt.Key);
        application.Parameters.AddWithValue("query_code_hash", queryCode.Hash);
        application.Parameters.AddWithValue("query_code_protected", queryCode.ProtectedValue);
        var identifier = Value("identifier").ToUpperInvariant();
        application.Parameters.AddWithValue("identifier", identifier);
        application.Parameters.AddWithValue("identity_type", RegistrationValidator.ClassifyIdentifier(identifier)!.Value.Type);
        foreach (var field in new[] { "applicant-name", "sex", "birth-date", "telephone", "mobile", "email",
            "city", "district", "postal-code", "address", "emergency-name", "emergency-relation", "emergency-telephone",
            "emergency-mobile", "education-type", "qualification", "resume-mode" })
            application.Parameters.AddWithValue(field.Replace('-', '_'), Value(field));

        // 只保存這次報考資格與自傳模式實際使用的欄位。
        var hasEducation = RegistrationValidator.RequiresEducationDetails(Value("qualification"));
        application.Parameters.AddWithValue("school_name", hasEducation ? Value("school-name") : "");
        application.Parameters.AddWithValue("school_department", hasEducation ? Value("school-department") : "");
        application.Parameters.AddWithValue("leaving_month", hasEducation ? Value("leaving-month") + "-01" : "");
        for (var index = 1; index <= 3; index++)
            application.Parameters.AddWithValue($"resume_{index}", Value("resume-mode") == "text" ? Value($"resume-{index}") : "");
        var applicationId = (long)(await application.ExecuteScalarAsync(cancellationToken))!;

        for (short order = 1; order <= 3; order++)
        {
            var code = Value($"preference-{order}");
            if (code.Length == 0) break;
            await using var choice = new NpgsqlCommand("""
                INSERT INTO application_choices (application_id, smtr, department_id, choice_order)
                SELECT $1, smtr, id, $2 FROM departments WHERE smtr = $3 AND code = $4 AND is_active
                """, connection, transaction);
            choice.Parameters.AddWithValue(applicationId);
            choice.Parameters.AddWithValue(order);
            choice.Parameters.AddWithValue(semester);
            choice.Parameters.AddWithValue(code);
            if (await choice.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("報考系所在寫入前已停止開放。");
        }

        try
        {
            foreach (var file in files.Where(file => file.Name != "transcript"))
            {
                var kind = file.Name switch
                {
                    "resume-file" => "resume",
                    "signature" => "statement_signature",
                    _ => file.Name.Replace('-', '_')
                };
                using var stream = file.OpenReadStream();
                var header = new byte[5];
                await stream.ReadExactlyAsync(header, cancellationToken);
                stream.Position = 0;
                var contentType = header.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
                    : header[0] == 0xff ? "image/jpeg" : "image/png";
                var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Replace("\0", "");
                name = string.Concat(name.EnumerateRunes().Take(255));
                await SaveDocumentAsync(kind, name, contentType, stream, AttachmentValidator.MaxResumeMb * AttachmentValidator.BytesPerMegabyte);
            }
            using var transcript = new MemoryStream(mergedTranscript, writable: false);
            await SaveDocumentAsync("transcript", "transcript.pdf", "application/pdf", transcript, maximumBytes: null);
            commitStarted = true;
            await transaction.CommitAsync(cancellationToken);
            return applicationId;
        }
        catch
        {
            // 只有在尚未嘗試提交且已確認回滾時，才刪除本次新建的檔案。
            if (!commitStarted && storedKeys.Count > 0)
                await RollbackFilesAsync();
            else if (storedKeys.Count > 0)
                logger.LogWarning("報名 {ApplicationId} 的檔案待核對：{StorageKeys}", applicationId, string.Join(", ", storedKeys));
            throw;
        }

        async Task RollbackFilesAsync()
        {
            try
            {
                // 學生可能已斷線，仍要完成回滾再清理私有檔案。
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
            {
                logger.LogWarning(ex, "報名 {ApplicationId} 無法確認回滾，檔案待核對：{StorageKeys}",
                    applicationId, string.Join(", ", storedKeys));
                return;
            }

            foreach (var key in storedKeys)
            {
                try
                {
                    storage.Delete(key);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "報名 {ApplicationId} 的檔案清理失敗：{StorageKey}", applicationId, key);
                }
            }
        }

        async Task SaveDocumentAsync(string kind, string name, string contentType, Stream stream, long? maximumBytes)
        {
            var stored = await storage.SaveAsync(stream, cancellationToken, maximumBytes);
            storedKeys.Add(stored.Key);
            await using var document = new NpgsqlCommand("""
                INSERT INTO application_documents
                    (application_id, kind, version, storage_key, original_name, content_type, size_bytes, sha256, uploaded_by)
                VALUES ($1, $2, 1, $3, $4, $5, $6, $7, 'applicant')
                """, connection, transaction);
            document.Parameters.AddWithValue(applicationId);
            document.Parameters.AddWithValue(kind);
            document.Parameters.AddWithValue(stored.Key);
            document.Parameters.AddWithValue(name);
            document.Parameters.AddWithValue(contentType);
            document.Parameters.AddWithValue(stored.Size);
            document.Parameters.AddWithValue(stored.Sha256);
            await document.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
