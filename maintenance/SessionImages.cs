using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace JustCode;

internal sealed record ImageRequest(string Id)
{
    internal bool Valid => Regex.IsMatch(Id, @"\Aimg-[0-9a-f]{16}\z");
}

internal sealed record ImageAnswer(bool Ok, string Message, string? MimeType = null, byte[]? Data = null);

internal sealed record EncodedImage(string MimeType, byte[] Data);

// Images the user attached to one terminal session. Memory only, used on the UI thread.
// The model can read an image by its random ID, and only after the user sent it.
internal sealed class SessionImages
{
    internal const int MaxPending = 6;
    internal const int MaxTotal = 40;
    internal const int MaxSourceBytes = 20 * 1024 * 1024;
    internal const int MaxEncodedBytes = 1024 * 1024;
    internal const int MaxSide = 1568;
    private const long MaxPixels = 50_000_000;

    private readonly Dictionary<string, EncodedImage> sent = new(StringComparer.Ordinal);
    private readonly List<KeyValuePair<string, EncodedImage>> pending = [];
    internal IReadOnlyList<KeyValuePair<string, EncodedImage>> Pending => pending;

    internal void Add(EncodedImage image)
    {
        if (pending.Count >= MaxPending) throw new SetupException($"每条消息最多附加 {MaxPending} 张图片。");
        if (pending.Count + sent.Count >= MaxTotal) throw new SetupException($"每个会话最多附加 {MaxTotal} 张图片，请新建会话。");
        pending.Add(new("img-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), image));
    }

    internal void Remove(string id) => pending.RemoveAll(item => item.Key == id);

    internal string Compose(string text)
    {
        if (pending.Count == 0) return text;
        string note = $"[附加图片 {string.Join("、", pending.Select(item => item.Key))}，请用 justcode 的 view_image 工具逐张查看]";
        return text.Length == 0 ? note : text + "\n" + note;
    }

    internal void MarkSent()
    {
        foreach (var item in pending) sent[item.Key] = item.Value;
        pending.Clear();
    }

    // Unsent images only. IDs stay the same and still cannot be read before sending.
    internal void MovePendingTo(SessionImages other)
    {
        other.pending.AddRange(pending);
        pending.Clear();
    }

    internal ImageAnswer Find(ImageRequest request) => sent.TryGetValue(request.Id, out var image)
        ? new ImageAnswer(true, "", image.MimeType, image.Data)
        : new ImageAnswer(false, "Unknown image");

    internal void Clear()
    {
        pending.Clear();
        sent.Clear();
    }

    internal static byte[] ReadFile(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > MaxSourceBytes) throw new SetupException("图片为空或超过 20 MB。");
        var data = new byte[(int)input.Length];
        input.ReadExactly(data);
        return data;
    }

    private static bool Supported(ReadOnlySpan<byte> data) =>
        data.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) ||
        data.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }) ||
        data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8) ||
        (data.Length > 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8));

    // Always decode and encode again: this bounds the size and drops EXIF such as location.
    // Animated images keep their first frame.
    internal static EncodedImage Normalize(byte[] raw)
    {
        if (raw.Length is 0 or > MaxSourceBytes) throw new SetupException("图片为空或超过 20 MB。");
        if (!Supported(raw)) throw new SetupException("仅支持 PNG、JPEG、GIF 和 WebP 图片。");
        try
        {
            using var stream = new MemoryStream(raw, false);
            var frame = BitmapDecoder.Create(stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > MaxPixels) throw new SetupException("图片像素过大，请先缩小。");
            BitmapSource source = frame;
            double scale = Math.Min(1, (double)MaxSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
            if (scale < 1)
                source = new TransformedBitmap(source, new ScaleTransform(
                    Math.Max(scale, 1.0 / frame.PixelWidth), Math.Max(scale, 1.0 / frame.PixelHeight)));
            int angle = Rotation(frame);
            if (angle != 0) source = new TransformedBitmap(source, new RotateTransform(angle));
            source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int width = source.PixelWidth, height = source.PixelHeight, stride = width * 4;
            var pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);

            var png = Encode(new PngBitmapEncoder(), pixels, width, height, PixelFormats.Bgra32);
            if (png.Length <= MaxEncodedBytes) return new EncodedImage("image/png", png);
            // JPEG has no transparency. Blend onto white first.
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int alpha = pixels[i + 3];
                for (int c = i; c < i + 3; c++) pixels[c] = (byte)((pixels[c] * alpha + 255 * (255 - alpha)) / 255);
            }
            foreach (int quality in new[] { 85, 70, 50, 30 })
            {
                var jpeg = Encode(new JpegBitmapEncoder { QualityLevel = quality }, pixels, width, height, PixelFormats.Bgr32);
                if (jpeg.Length <= MaxEncodedBytes) return new EncodedImage("image/jpeg", jpeg);
            }
        }
        catch (SetupException) { throw; }
        catch { throw new SetupException("无法解码图片。文件可能已损坏，或系统缺少对应解码器（WebP 需要 Windows 扩展）。"); }
        throw new SetupException("图片压缩后仍然过大，请先缩小。");
    }

    private static int Rotation(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") switch
            {
                (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0
            };
        }
        catch { return 0; } // Only JPEG has this query path.
    }

    private static byte[] Encode(BitmapEncoder encoder, byte[] pixels, int width, int height, PixelFormat format)
    {
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, format, null, pixels, width * 4)));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
