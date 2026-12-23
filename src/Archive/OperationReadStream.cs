namespace Alexish.Archive;

// Reports bytes accepted from an HTTP upload without buffering another copy.
internal sealed class OperationReadStream(Stream inner,Action<long> report):Stream
{
    private long read;
    public override bool CanRead=>true;
    public override bool CanSeek=>false;
    public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush(){}
    public override int Read(byte[] buffer,int offset,int count)
    {
        var n=inner.Read(buffer,offset,count);if(n>0)report(read+=n);return n;
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
    {
        var n=await inner.ReadAsync(buffer,cancellationToken);if(n>0)report(read+=n);return n;
    }
    public override Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken cancellationToken)
        =>ReadAsync(buffer.AsMemory(offset,count),cancellationToken).AsTask();
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
}
