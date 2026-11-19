using Admissions.Web.Storage;
using System.Security.Cryptography;

var root = Path.Combine(Path.GetTempPath(), "admissions-storage-check-" + Guid.NewGuid().ToString("N"));
try
{
    var store = new PrivateFileStore(root);
    var bytes = new byte[] { 1, 2, 3, 4 };
    var file = await store.SaveAsync(new MemoryStream(bytes));
    using (var read = store.OpenRead(file.Key))
    {
        using var copy = new MemoryStream();
        await read.CopyToAsync(copy);
        if (!copy.ToArray().SequenceEqual(bytes) || file.Size != bytes.Length || file.Sha256 != Convert.ToHexString(SHA256.HashData(bytes))) throw new Exception("儲存與讀回不一致。");
    }
    try { store.OpenRead("../outside"); throw new Exception("接受不合法路徑。"); }
    catch (ArgumentException) { }
    var before = Directory.GetFiles(root).Length;
    try { await store.SaveAsync(new FailingStream(bytes)); throw new Exception("串流失敗未傳遞。"); }
    catch (IOException) { }
    try { await store.SaveAsync(new MemoryStream()); throw new Exception("接受空白檔案。"); }
    catch (InvalidDataException) { }
    try { await store.SaveAsync(new MemoryStream(new byte[PrivateFileStore.MaxBytes + 1])); throw new Exception("接受超大檔案。"); }
    catch (InvalidDataException) { }
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    try { await store.SaveAsync(new MemoryStream(bytes), cancellation.Token); throw new Exception("取消未生效。"); }
    catch (OperationCanceledException) { }
    if (Directory.GetFiles(root).Length != before) throw new Exception("失敗操作留下檔案。");
    store.Delete(file.Key);
    if (Directory.GetFiles(root).Length != 0) throw new Exception("刪除失敗。");
    Console.WriteLine("私有儲存測試通過：讀寫、摘要、路徑限制、空檔、超限、取消及清理。");
}

finally
{
    // 只移除本測試用 Guid 產生的暫存目錄，不處理 uploads 或使用者資料。
    if (Directory.Exists(root))
    {
        foreach (var file in Directory.GetFiles(root)) File.Delete(file);
        Directory.Delete(root);
    }
}

sealed class FailingStream(byte[] bytes) : MemoryStream(bytes)
{
    private bool readOnce;
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (readOnce) throw new IOException("模擬讀取中途失敗。");
        readOnce = true;
        return base.ReadAsync(buffer, cancellationToken);
    }
}
