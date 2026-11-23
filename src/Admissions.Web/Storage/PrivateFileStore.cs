using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Admissions.Web.Storage;

public sealed record StoredFile(string Key, long Size, string Sha256);

// 這是私有檔案儲存層，不負責授權或檔案解碼；只能接收上層已驗證的內容。
public sealed class PrivateFileStore
{
    public const long MaxBytes = 10 * 1024 * 1024;
    private readonly string root;

    public PrivateFileStore(string rootPath)
    {
        root = Path.GetFullPath(rootPath);
        Directory.CreateDirectory(root);
    }

    public async Task<StoredFile> SaveAsync(Stream source, CancellationToken cancellationToken = default, long? maximumBytes = MaxBytes)
    {
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant() + ".bin";
        var path = Resolve(key);
        // CreateNew 不覆蓋舊檔；即使發生極低機率的檔名碰撞，也讓操作失敗。
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long size = 0;
            int count;
            while ((count = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                size += count;
                if (maximumBytes is long limit && size > limit)
                    throw new InvalidDataException($"檔案不得超過 {limit} 位元組。");
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
            }
            if (size == 0) throw new InvalidDataException("檔案不得為空白。");
            await output.FlushAsync(cancellationToken);
            return new StoredFile(key, size, Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch
        {
            // Windows 需先關閉串流才能刪除；取消或寫入失敗不能留下半份檔案。
            await output.DisposeAsync();
            File.Delete(path);
            throw;
        }
    }

    public Stream OpenRead(string key) => new FileStream(Resolve(key), FileMode.Open, FileAccess.Read, FileShare.Read);
    public void Delete(string key) => File.Delete(Resolve(key));

    private string Resolve(string key)
    {
        // 只接受本系統產生的儲存鍵，拒絕絕對路徑及 ../ 等路徑內容。
        if (!Regex.IsMatch(key, @"\A[a-f0-9]{32}\.bin\z")) throw new ArgumentException("無效的檔案儲存鍵。", nameof(key));
        return Path.Combine(root, key);
    }
}
