using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace Admissions.Web.Registration;

public sealed record ConsentRecord(string Semester, DateTimeOffset AcceptedAt, string Version);

public static class ConsentFlow
{
    public const string Version = "privacy-1";
    public static string Create(ISession session, string semester)
    {
        var flow = Guid.NewGuid().ToString("N");
        session.SetString("consent:" + flow, JsonSerializer.Serialize(new ConsentRecord(semester, DateTimeOffset.UtcNow, Version)));
        return flow;
    }

    public static bool IsValid(ISession session, string? flow, string semester)
    {
        if (flow is null || !Guid.TryParseExact(flow, "N", out _)) return false;
        var json = session.GetString("consent:" + flow);
        if (json is null) return false;
        var record = JsonSerializer.Deserialize<ConsentRecord>(json);
        return record is not null && record.Version == Version && record.Semester == semester &&
            record.AcceptedAt <= DateTimeOffset.UtcNow && record.AcceptedAt > DateTimeOffset.UtcNow.AddHours(-2);
    }
}
