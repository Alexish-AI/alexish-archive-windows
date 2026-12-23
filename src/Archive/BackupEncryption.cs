using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Alexish.Archive;

internal static class BackupEncryption
{
    private const int ChunkSize=1024*1024;
    private const int HeaderSize=28;
    private const int TagSize=16;
    private static ReadOnlySpan<byte> Magic=>"ALEXBK01"u8;

    public static byte[] ParseKey(string value)
    {
        var key=new byte[32];
        if(!Convert.TryFromBase64String(value,key,out var size) || size!=key.Length)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new ArgumentException("Ключ восстановления должен содержать 32 случайных байта в Base64.");
        }
        return key;
    }

    public static long EncryptedSize(long plainSize)=>checked(HeaderSize+plainSize+Math.Max(1L,(plainSize+ChunkSize-1)/ChunkSize)*TagSize);

    public static async Task Write(Stream input,Stream output,byte[] recoveryKey,string identity,CancellationToken cancel)
    {
        var header=new byte[HeaderSize];
        Magic.CopyTo(header);
        RandomNumberGenerator.Fill(header.AsSpan(8,12));
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(20),input.Length);
        await output.WriteAsync(header,cancel);
        await Transform(input,output,recoveryKey,header,identity,true,cancel);
    }

    public static async Task Read(Stream input,long encryptedSize,Stream output,byte[] recoveryKey,string identity,long maximum,CancellationToken cancel)
    {
        var header=new byte[HeaderSize];
        await input.ReadExactlyAsync(header,cancel);
        var length=BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(20));
        if(!header.AsSpan(0,8).SequenceEqual(Magic) || length<0 || length>maximum || encryptedSize!=EncryptedSize(length))
            throw new InvalidDataException("Некорректный зашифрованный файл резервной копии.");
        await Transform(input,output,recoveryKey,header,identity,false,cancel);
    }

    private static async Task Transform(Stream input,Stream output,byte[] recoveryKey,byte[] header,string identity,bool encrypt,CancellationToken cancel)
    {
        var derived=HKDF.DeriveKey(HashAlgorithmName.SHA256,recoveryKey,32,header[8..20],"Alexish Archive backup file v1"u8.ToArray());
        using var aes=new AesGcm(derived,TagSize);
        CryptographicOperations.ZeroMemory(derived);
        var aad=header.Concat(Encoding.UTF8.GetBytes(identity)).ToArray();
        var remaining=BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(20));
        var plain=new byte[(int)Math.Min(remaining,ChunkSize)];
        var cipher=new byte[plain.Length];
        var tag=new byte[TagSize];
        var nonce=new byte[12];
        try
        {
            ulong chunk=0;
            do
            {
                var count=(int)Math.Min(remaining,ChunkSize);
                BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4),chunk++);
                if(encrypt)
                {
                    await input.ReadExactlyAsync(plain.AsMemory(0,count),cancel);
                    aes.Encrypt(nonce,plain.AsSpan(0,count),cipher.AsSpan(0,count),tag,aad);
                    await output.WriteAsync(cipher.AsMemory(0,count),cancel);
                    await output.WriteAsync(tag,cancel);
                }
                else
                {
                    await input.ReadExactlyAsync(cipher.AsMemory(0,count),cancel);
                    await input.ReadExactlyAsync(tag,cancel);
                    aes.Decrypt(nonce,cipher.AsSpan(0,count),tag,plain.AsSpan(0,count),aad);
                    await output.WriteAsync(plain.AsMemory(0,count),cancel);
                }
                remaining-=count;
            } while(remaining>0);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}

internal sealed class BackupDigest:Stream
{
    private readonly IncrementalHash hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private long size;
    public override bool CanRead=>false;
    public override bool CanSeek=>false;
    public override bool CanWrite=>true;
    public override long Length=>size;
    public override long Position {get=>size;set=>throw new NotSupportedException();}
    public string Finish()=>Convert.ToHexStringLower(hash.GetHashAndReset());
    public override void Flush() { }
    public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>Write(buffer.AsSpan(offset,count));
    public override void Write(ReadOnlySpan<byte> buffer){hash.AppendData(buffer);size+=buffer.Length;}
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken cancel=default)
    {
        cancel.ThrowIfCancellationRequested();Write(buffer.Span);return ValueTask.CompletedTask;
    }
    protected override void Dispose(bool disposing){if(disposing)hash.Dispose();base.Dispose(disposing);}
}
