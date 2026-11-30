namespace MC.Erp.Common.Files;

/// <summary>
/// 圖片檔頭判定：只認 JPEG / PNG，不看副檔名，也不信瀏覽器給的 Content-Type。
/// 票據原圖與考勤卡原本各寫一份同樣的判斷，改上限或加格式時容易只改一邊，統一收在這裡。
/// </summary>
public static class ImageContent
{
    private static readonly byte[] PngHeader = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>按內容開頭的位元組判斷 MIME；認不出回 null，由呼叫方決定拒絕還是當普通文件。</summary>
    public static string? Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return "image/jpeg";
        if (head.Length >= PngHeader.Length && head[..PngHeader.Length].SequenceEqual(PngHeader)) return "image/png";
        return null;
    }

    /// <summary>從流讀檔頭判斷；流可 Seek 時讀完還原到原位，呼叫方可以接著用同一個流。</summary>
    public static async Task<string?> DetectAsync(Stream stream, CancellationToken ct = default)
    {
        var head = new byte[PngHeader.Length];
        var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        if (stream.CanSeek) stream.Position = 0;
        return Detect(head.AsSpan(0, read));
    }
}
