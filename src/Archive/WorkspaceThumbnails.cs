using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace Alexish.Archive;

internal sealed class WorkspaceThumbnails(ArchiveStore store, string root, long capacity = 64L * 1024 * 1024)
{
    private const int LongEdge = 384;
    internal const long MaxInput = 48L * 1024 * 1024;
    private const long MaxPixels = 32_000_000;
    private const long MaxOutput = 1024 * 1024;
    private readonly string directory = Path.Combine(root, "thumbnail-cache", "v1");
    private readonly SemaphoreSlim gate = new(1,1);
    private readonly Dictionary<string,CacheEntry> entries = [];
    private long size;
    private bool ready;

    private sealed record CacheEntry(long Bytes, DateTime Used);

    public async Task<byte[]?> Read(Guid id,CancellationToken cancel)
    {
        var attachment = await store.FileInfo(ArchiveStore.Human,id);
        if (attachment is null || attachment.Mime is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp") ||
            attachment.Size is < 1 or > MaxInput) return null;

        await gate.WaitAsync(cancel);
        try
        {
            Prepare();
            var key = attachment.Sha256;
            var original = Path.Combine(store.BlobDirectory,key);
            if (!File.Exists(original) || new FileInfo(original).Length != attachment.Size) return null;
            var thumbnail = Path.Combine(directory,key+".png");
            if (entries.TryGetValue(key,out var entry))
            {
                if (File.Exists(thumbnail) && new FileInfo(thumbnail).Length==entry.Bytes)
                {
                    var bytes = await File.ReadAllBytesAsync(thumbnail,cancel);
                    var used = DateTime.UtcNow;
                    try
                    {
                        using var cache=GuardedDirectory.Pin(directory,"обновление метки кеша эскизов");
                        using var handle=cache.OpenExistingFile(key+".png",FileAccess.Write,FileShare.Read,"обновление метки кеша эскизов");
                        File.SetLastWriteTimeUtc(handle.SafeFileHandle,used);
                    }
                    catch(IOException){}
                    catch(UnauthorizedAccessException){}
                    entries[key] = entry with { Used=used };
                    return bytes;
                }
                Remove(key);
            }

            var generated = await Create(original,attachment,cancel);
            if (generated is null || generated.LongLength > capacity) return generated;
            Trim(capacity-generated.LongLength);
            GuardedFiles.WriteAllBytesAtomic(thumbnail,generated,"сохранение эскиза");
            entries.Add(key,new(generated.LongLength,DateTime.UtcNow));
            size += generated.LongLength;
            return generated;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            return null;
        }
        finally { gate.Release(); }
    }

    internal async Task<byte[]?> ModelImage(AttachmentInfo attachment,CancellationToken cancel)
    {
        if(attachment.Size is <1 or > MaxInput)return null;
        await gate.WaitAsync(cancel);
        try { return await Create(Path.Combine(store.BlobDirectory,attachment.Sha256),attachment,cancel); }
        catch(Exception failure) when(failure is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.Runtime.InteropServices.ExternalException) { return null; }
        finally { gate.Release(); }
    }

    private void Prepare()
    {
        if (ready) return;
        GuardedFiles.EnsureDirectory(directory,"подготовка кеша эскизов");
        entries.Clear();
        size = 0;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            var key = Path.GetFileNameWithoutExtension(file.Name);
            if (file.Extension==".tmp" && IsHash(Path.GetFileNameWithoutExtension(key)))
            {
                _=GuardedFiles.TryDelete(file.FullName,"очистка кеша эскизов");
                continue;
            }
            if (file.Extension!=".png" || !IsHash(key)) continue;
            if (file.Length is < 1 or > MaxOutput) { _=GuardedFiles.TryDelete(file.FullName,"очистка кеша эскизов"); continue; }
            entries[key] = new(file.Length,file.LastWriteTimeUtc);
            size += file.Length;
        }
        Trim(capacity);
        ready = true;
    }

    private static bool IsHash(string key) => key.Length==64 && key.All(Uri.IsHexDigit);

    private void Trim(long maximum)
    {
        if (size<=maximum) return;
        foreach (var key in entries.OrderBy(item=>item.Value.Used).Select(item=>item.Key).ToArray())
        {
            Remove(key);
            if (size<=maximum) break;
        }
    }

    private void Remove(string key)
    {
        _=GuardedFiles.TryDelete(Path.Combine(directory,key+".png"),"очистка кеша эскизов");
        if (entries.Remove(key,out var item)) size -= item.Bytes;
    }

    private static async Task<byte[]?> Create(string original,AttachmentInfo attachment,CancellationToken cancel)
    {
        await using var input = File.OpenRead(original);
        if (input.Length != attachment.Size ||
            Convert.ToHexStringLower(await SHA256.HashDataAsync(input,cancel)) != attachment.Sha256) return null;
        input.Position = 0;
        cancel.ThrowIfCancellationRequested();
        return attachment.Mime=="image/webp" ? Webp(input) : DrawThumbnail(input);
    }

    private static byte[]? DrawThumbnail(Stream stream)
    {
        using var image = Image.FromStream(stream,false,false);
        if (!AllowedDimensions(image.Width,image.Height)) return null;
        var fit = Math.Min(1d,LongEdge/(double)Math.Max(image.Width,image.Height));
        using var bitmap = new Bitmap(Math.Max(1,(int)Math.Round(image.Width*fit)),
            Math.Max(1,(int)Math.Round(image.Height*fit)),PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(image,0,0,bitmap.Width,bitmap.Height);
        }
        using var output = new MemoryStream();
        bitmap.Save(output,ImageFormat.Png);
        return output.Length<=MaxOutput ? output.ToArray() : null;
    }

    private static byte[]? Webp(Stream stream)
    {
        // Windows Imaging Component handles WebP when the system codec is available.
        // Decode one frame and keep the original out of the browser grid.
        var decoder = BitmapDecoder.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        if (decoder.Frames.Count==0) return null;
        var frame = decoder.Frames[0];
        if (!AllowedDimensions(frame.PixelWidth,frame.PixelHeight)) return null;
        var fit = Math.Min(1d,LongEdge/(double)Math.Max(frame.PixelWidth,frame.PixelHeight));
        var scaled = new TransformedBitmap(frame,new System.Windows.Media.ScaleTransform(fit,fit));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(scaled));
        using var output = new MemoryStream();
        png.Save(output);
        return output.Length<=MaxOutput ? output.ToArray() : null;
    }

    private static bool AllowedDimensions(int width,int height) => width>0 && height>0 && (long)width*height<=MaxPixels;
}
