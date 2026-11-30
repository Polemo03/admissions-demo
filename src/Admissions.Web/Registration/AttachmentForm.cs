namespace Admissions.Web.Registration;

public sealed record AttachmentForm(bool IsExam, bool IsResident = false, bool IsForeign = false, bool IsResumeFile = true)
{
    public Func<long, string?>? DocumentUrl { get; init; }
    public Dictionary<string, SubmittedAttachment> SubmittedFiles { get; } = [];
}

public sealed record SubmittedAttachment(long Id, string? Filename, string ReviewStatus, string ContentType);
