using Npgsql;

namespace Admissions.Web.Registration;

internal sealed class QueryCodeDeliveryCleanup(
    NpgsqlDataSource database, ILogger<QueryCodeDeliveryCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                // 啟動時先補清；清除交付資料後，登入所需的雜湊仍留在原報名。
                await using var command = database.CreateCommand("""
                    UPDATE applications
                    SET query_code_protected = NULL, query_code_visible_until = NULL
                    WHERE query_code_visible_until <= CURRENT_TIMESTAMP
                    """);
                await command.ExecuteNonQueryAsync(stoppingToken);
            }
            catch (NpgsqlException ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "首次查詢碼副本清理失敗，下次將重試");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
