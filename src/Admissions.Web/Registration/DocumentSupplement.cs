using System.Text;
using Admissions.Web.Storage;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Admissions.Web.Registration;

internal sealed class DocumentSupplement(NpgsqlDataSource database, PrivateFileStore storage, ILogger logger)
{
    internal async Task<IActionResult> SaveAsync(HttpRequest request, long applicationId, string period,
        string kind, long? expectedId, long? actorId, CancellationToken cancellationToken)
    {
        if (actorId.HasValue && kind == "statement_signature")
            return Reply(400, "此欄位不開放代收補件。");

        var field = kind switch
        {
            "id_front" or "id_back" or "entry_exit" or "verified_education" => kind.Replace('_', '-'),
            "resume" or "resume_switch" => "resume-file",
            "statement_signature" => SignatureValidator.Field,
            "transcript" or "financial" or "chinese" => kind,
            _ => null
        };
        if (field is null || expectedId is null or < 0 || !request.HasFormContentType)
            return Reply(400, "補件資料無效，請重新整理。");

        StoredFile? stored = null;
        try
        {
            var form = await request.ReadFormAsync(cancellationToken);
            var files = form.Files.GetFiles(field);
            if (files.Count != form.Files.Count) return Reply(400, "每次只能補交一個文件欄位。");
            var error = field == SignatureValidator.Field
                ? await SignatureValidator.ValidateAsync(files, cancellationToken)
                : await AttachmentValidator.ValidateFilesAsync(field, files, cancellationToken);
            if (error is not null) return Reply(422, error);

            var filename = "transcript.pdf";
            var contentType = "application/pdf";
            if (field != "transcript")
            {
                using var source = files[0].OpenReadStream();
                var header = new byte[5];
                await source.ReadExactlyAsync(header, cancellationToken);
                filename = Path.GetFileName(files[0].FileName.Replace('\\', '/')).Replace("\0", "");
                filename = string.Concat(filename.EnumerateRunes().Take(255));
                contentType = header.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf"
                    : header[0] == 0xff ? "image/jpeg" : "image/png";
            }

            await using (var content = field == "transcript"
                ? new MemoryStream((await TranscriptPdfMerger.MergeAsync(files, cancellationToken)).Content, writable: false)
                : files[0].OpenReadStream())
            {
                stored = await storage.SaveAsync(content, cancellationToken,
                    field == "transcript" ? null : AttachmentValidator.MaxResumeMb * AttachmentValidator.BytesPerMegabyte);
            }

            var studentSwitchingResume = kind == "resume_switch" && !actorId.HasValue;
            await using var command = database.CreateCommand(studentSwitchingResume
                ? "SELECT public.save_student_resume($1,$2,$3,NULL,$4,$5,$6,$7,$8)"
                : actorId.HasValue
                    ? "SELECT public.receive_application_document($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)"
                    : "SELECT public.supplement_student_document($1,$2,$3,$4,$5,$6,$7,$8,$9)");
            command.Parameters.AddWithValue(applicationId);
            command.Parameters.AddWithValue(period);
            if (!studentSwitchingResume) command.Parameters.AddWithValue(kind);
            command.Parameters.AddWithValue(expectedId.Value);
            command.Parameters.AddWithValue(stored.Key);
            command.Parameters.AddWithValue(filename);
            command.Parameters.AddWithValue(contentType);
            command.Parameters.AddWithValue(stored.Size);
            command.Parameters.AddWithValue(stored.Sha256);
            if (actorId is long adminId) command.Parameters.AddWithValue(adminId);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return new NoContentResult();

            // 資料庫明確拒絕時，新檔無任何版本引用。
            storage.Delete(stored.Key);
            return Reply(409, "附件已鎖定、版本已更新，或欄位不適用。請重新整理後確認。");
        }
        catch (InvalidDataException ex)
        {
            return Reply(422, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NpgsqlException or OperationCanceledException)
        {
            // 連線中斷時可能已提交。交由既有未引用附件維護流程核對新檔。
            logger.LogWarning(ex, "補件未能確認結果，報名 {ApplicationId}，檔案 {StorageKey}", applicationId, stored?.Key);
            return Reply(503, "暫時無法確認補件結果，請重新整理後查看目前版本。");
        }
    }

    private static ObjectResult Reply(int status, string message) => new(message) { StatusCode = status };
}
