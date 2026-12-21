using System.IO;
using Microsoft.Win32.SafeHandles;

namespace Fusuma;

/// <summary>読み出しが制限時間内に返ってこなかった（ネットワークドライブの接続が切れたなど）</summary>
public sealed class ReadTimeoutException(bool stuck)
    : IOException(stuck ? "ファイルの読み出しが返ってきません" : "ファイルの読み出しが時間内に終わりませんでした")
{
    /// <summary>取り消しを頼んでも返ってこなかったか（Windows・ドライバが取り消しに応じなかった）</summary>
    public bool Stuck { get; } = stuck;
}

/// <summary>
/// 読み出しを途中で取り消せるファイルのストリーム（読むだけ）。
/// ふつうの FileStream の読み出しは、返ってくるまでスレッドが止まり、中止も届かない。
/// ネットワークドライブの接続が切れていると、それがいつまでも終わらないことがあるので、
/// ファイルを非同期 I/O で開き、1 回の読み出しごとに制限時間を付けて、過ぎたら Windows に取り消しを頼む（CancelIoEx）。
/// 取り消しに応じなかったときも、スレッドは待つのをやめて <see cref="ReadTimeoutException"/>（Stuck）を返す
/// （残るのはカーネルの中の読み出し 1 つだけで、スレッドは止まったままにならない）。
/// SharpCompress は小さな単位で何度も読むので、ひとまとまりずつ先読みしておく。
/// </summary>
public sealed class CancellableFileStream : Stream
{
    /// <summary>1 回の読み出しの制限時間の初期値</summary>
    public static readonly TimeSpan DefaultReadTimeout = TimeSpan.FromSeconds(20);

    /// <summary>取り消しを頼んでから、返ってくるのを待つ時間</summary>
    public static readonly TimeSpan CancelGrace = TimeSpan.FromSeconds(5);

    private const int BufferSize = 64 * 1024;

    /// <summary>ファイルの position から読む（読んだバイト数を返す）。テストでは差し替える</summary>
    public delegate ValueTask<int> ReadAt(Memory<byte> buffer, long position, CancellationToken token);

    private readonly SafeFileHandle? _handle;
    private readonly ReadAt _readAt;
    private readonly long _length;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan _grace;

    private readonly byte[] _buffer = new byte[BufferSize];
    private long _bufferStart; // _buffer[0] のファイル上の位置
    private int _bufferCount;
    private long _position;
    private bool _disposed;

    /// <summary>ファイルを、取り消せる読み出しで開く（ほかのアプリの読み書き・移動・削除を妨げない共有モードで）</summary>
    public CancellableFileStream(string path, TimeSpan? readTimeout = null)
    {
        _handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
        try
        {
            _length = RandomAccess.GetLength(_handle);
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
        var handle = _handle;
        _readAt = (buffer, position, token) => RandomAccess.ReadAsync(handle, buffer, position, token);
        _timeout = readTimeout ?? DefaultReadTimeout;
        _grace = CancelGrace;
    }

    /// <summary>テスト用：読み出しを差し替える</summary>
    public CancellableFileStream(ReadAt readAt, long length, TimeSpan readTimeout, TimeSpan cancelGrace)
    {
        _readAt = readAt;
        _length = length;
        _timeout = readTimeout;
        _grace = cancelGrace;
    }

    /// <summary>
    /// 今の読み出しを中止するための合図（読み出しの前に設定する。ページの読み込みの中止や、閉じるときに使う）。
    /// 中止されたら OperationCanceledException になる
    /// </summary>
    public CancellationToken OperationToken { get; set; }

    /// <summary>取り消しに応じない読み出しが残っているか（このストリームはもう使わない）</summary>
    public bool Stuck { get; private set; }

    public override bool CanRead => !_disposed;
    public override bool CanSeek => !_disposed;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        return _position;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Stuck) throw new ReadTimeoutException(stuck: true);
        if (destination.Length == 0 || _position >= _length) return 0;

        // 先読みしてある範囲なら、そこから渡す
        if (_position < _bufferStart || _position >= _bufferStart + _bufferCount)
        {
            if (destination.Length >= BufferSize)
            {
                // 大きく読むときは先読みを通さずに直接
                byte[] direct = new byte[(int)Math.Min(destination.Length, _length - _position)];
                int n = ReadFromFile(direct, _position);
                direct.AsSpan(0, n).CopyTo(destination);
                _position += n;
                return n;
            }
            _bufferStart = _position;
            _bufferCount = ReadFromFile(_buffer, _position);
            if (_bufferCount == 0) return 0;
        }
        int offsetInBuffer = (int)(_position - _bufferStart);
        int count = Math.Min(destination.Length, _bufferCount - offsetInBuffer);
        _buffer.AsSpan(offsetInBuffer, count).CopyTo(destination);
        _position += count;
        return count;
    }

    /// <summary>制限時間付きで 1 回読む</summary>
    private int ReadFromFile(byte[] buffer, long position)
    {
        var operation = OperationToken;
        operation.ThrowIfCancellationRequested();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(operation);
        cancel.CancelAfter(_timeout);

        Task<int> task;
        try
        {
            task = _readAt(buffer, position, cancel.Token).AsTask();
        }
        catch (OperationCanceledException) when (!operation.IsCancellationRequested)
        {
            throw new ReadTimeoutException(stuck: false);
        }

        // 終わるのを待つための、失敗しない Task（task が失敗・取り消しで終わっても、待つ側で例外にしない）
        var finished = task.ContinueWith(t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            // 読み終わるか、制限時間・中止で取り消しを頼むまで待つ
            finished.Wait(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            // 取り消しを頼んだ（cancel.Token が取り消されたので、Windows には CancelIoEx が伝わっている）。少しだけ返ってくるのを待つ
            if (!finished.Wait(_grace))
            {
                // 応じなかった。スレッドは待つのをやめて、このストリームはもう使わない
                Stuck = true;
                throw new ReadTimeoutException(stuck: true);
            }
        }

        if (task.IsCanceled)
        {
            operation.ThrowIfCancellationRequested();
            throw new ReadTimeoutException(stuck: false);
        }
        return task.GetAwaiter().GetResult(); // 失敗していれば、その IOException がそのまま出る
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _disposed = true;
            // 読み出しが残っていても閉じてよい（非同期 I/O のハンドルを閉じると、残った読み出しも取り消される）
            _handle?.Dispose();
        }
        base.Dispose(disposing);
    }
}
