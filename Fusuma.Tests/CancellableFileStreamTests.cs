using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Fusuma.Tests;

/// <summary>
/// 取り消せる読み出しと、圧縮ファイルの開き直しのテスト。
/// ネットワークドライブの「返ってこない読み出し」や「切れた接続」は、読み出しを差し替えて作る（実際のネットワークは使わない）。
/// </summary>
public sealed class CancellableFileStreamTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private readonly List<SafeFileHandle> _handles = new();
    private static readonly LoadLimits Limits = new(256L * 1024 * 1024, 100_000_000);
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(150);

    public CancellableFileStreamTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var handle in _handles) handle.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ---------------------------------------------------------------
    // ストリーム
    // ---------------------------------------------------------------

    [Fact]
    public void ふつうに読める_位置を変えても同じ中身()
    {
        var data = new byte[300_000];
        new Random(1).NextBytes(data);
        string path = Path.Combine(_dir, "data.bin");
        File.WriteAllBytes(path, data);

        using var stream = new CancellableFileStream(path);
        Assert.Equal(data.Length, stream.Length);
        var all = new MemoryStream();
        stream.CopyTo(all, 1000); // 小さく何度も読む（先読みを通る）
        Assert.Equal(data, all.ToArray());

        var random = new Random(2);
        for (int i = 0; i < 50; i++)
        {
            long position = random.Next(data.Length);
            int count = random.Next(1, 100_000); // 先読みより大きいものも
            stream.Position = position;
            var buffer = new byte[count];
            int read = stream.ReadAtLeast(buffer, count, throwOnEndOfStream: false);
            Assert.Equal(Math.Min(count, data.Length - (int)position), read);
            Assert.Equal(data.AsSpan((int)position, read).ToArray(), buffer.AsSpan(0, read).ToArray());
        }
    }

    [Fact]
    public void 時間内に返ってこなければ取り消す()
    {
        // 取り消しに応じる読み出し（ふつうのネットワークドライブ）
        using var stream = new CancellableFileStream(
            async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return 0; }, 100, Short, Short);
        var watch = Stopwatch.StartNew();
        var ex = Assert.Throws<ReadTimeoutException>(() => stream.ReadByte());
        Assert.False(ex.Stuck);
        Assert.False(stream.Stuck);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void 取り消しに応じなくても_待つのをやめる()
    {
        var never = new TaskCompletionSource<int>();
        using var stream = new CancellableFileStream((_, _, _) => new ValueTask<int>(never.Task), 100, Short, Short);
        var watch = Stopwatch.StartNew();
        Assert.True(Assert.Throws<ReadTimeoutException>(() => stream.ReadByte()).Stuck);
        Assert.True(stream.Stuck);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        // もう読まない（止まった読み出しを増やさない）
        watch.Restart();
        Assert.Throws<ReadTimeoutException>(() => stream.ReadByte());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
        never.SetResult(0);
    }

    [Fact]
    public void 中止の合図で読み出しをやめる()
    {
        using var cancel = new CancellationTokenSource();
        using var stream = new CancellableFileStream(
            async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return 0; }, 100, TimeSpan.FromMinutes(1), Short);
        stream.OperationToken = cancel.Token;
        cancel.CancelAfter(100);
        var watch = Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => stream.ReadByte());
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void 読み出しのエラーはそのまま伝える()
    {
        using var stream = new CancellableFileStream(
            (_, _, _) => ValueTask.FromException<int>(new IOException("切断")), 100, Short, Short);
        Assert.Equal("切断", Assert.Throws<IOException>(() => stream.ReadByte()).Message);
    }

    // ---------------------------------------------------------------
    // 圧縮ファイルの開き直し
    // ---------------------------------------------------------------

    // 中のファイルは、名前の後ろに圧縮の効かない 100KB ほどを付ける（開いたときの先読みに全部が入らず、読むたびにファイルを読むように）
    private string MakeZip(string name, params string[] entries)
    {
        string path = Path.Combine(_dir, name);
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var random = new Random(name.Length);
        foreach (var entry in entries)
        {
            var padding = new byte[100_000];
            random.NextBytes(padding);
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(entry + "\n" + Convert.ToBase64String(padding));
        }
        return path;
    }

    /// <summary>開くたびに数を数え、読み出しを途中から差し替えられる開き方</summary>
    private sealed class Opener(CancellableFileStreamTests owner)
    {
        public int Count;
        /// <summary>何回目に開いたストリームか、を受け取って、本物の代わりの読み出しを返す（null なら本物）</summary>
        public Func<int, CancellableFileStream.ReadAt?> Fake = _ => null;

        public CancellableFileStream Open(string path)
        {
            int number = ++Count;
            var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous);
            owner._handles.Add(handle);
            CancellableFileStream.ReadAt real = (buffer, position, token) => RandomAccess.ReadAsync(handle, buffer, position, token);
            return new CancellableFileStream(
                (buffer, position, token) => (Fake(number) ?? real)(buffer, position, token),
                RandomAccess.GetLength(handle), Short, Short);
        }
    }

    // 中のファイルの名前の部分（1 行目）
    private static string Text(MemoryStream stream) => Encoding.UTF8.GetString(stream.ToArray()).Split('\n')[0];

    [Fact]
    public void しばらく読まなければ閉じて_次に読むときに開き直す()
    {
        string path = MakeZip("book.zip", "1.jpg", "2.jpg");
        var opener = new Opener(this);
        using var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMilliseconds(200));
        Assert.Equal("1.jpg", Text(source.ReadEntry(0, CancellationToken.None)));

        Assert.True(SpinWait.SpinUntil(() => !source.IsArchiveOpen, TimeSpan.FromSeconds(5)));
        Assert.Equal("2.jpg", Text(source.ReadEntry(1, CancellationToken.None)));
        Assert.True(source.IsArchiveOpen);
        Assert.Equal(2, opener.Count);
    }

    [Fact]
    public void 読めなくなったら開き直して読む()
    {
        string path = MakeZip("book.zip", "1.jpg", "2.jpg");
        var opener = new Opener(this);
        using var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMinutes(5));
        // 最初に開いたものだけ、接続が切れたことにする
        opener.Fake = n => n == 1 ? (_, _, _) => ValueTask.FromException<int>(new IOException("切断")) : null;
        Assert.Equal("2.jpg", Text(source.ReadEntry(1, CancellationToken.None)));
        Assert.Equal(2, opener.Count);
    }

    [Fact]
    public void 返ってこない読み出しは_取り消して開き直す()
    {
        string path = MakeZip("book.zip", "1.jpg");
        var opener = new Opener(this);
        using var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMinutes(5));
        opener.Fake = n => n == 1 ? async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return 0; } : null;
        Assert.Equal("1.jpg", Text(source.ReadEntry(0, CancellationToken.None)));
        Assert.Equal(2, opener.Count);
    }

    [Fact]
    public void 取り消しに応じない読み出しが続いたら_それ以上開き直さない()
    {
        string path = MakeZip("book.zip", "1.jpg");
        var opener = new Opener(this);
        using var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMinutes(5));
        var never = new TaskCompletionSource<int>();
        opener.Fake = _ => (_, _, _) => new ValueTask<int>(never.Task);

        var ex = Assert.Throws<PageLoadException>(() => source.ReadEntry(0, CancellationToken.None));
        Assert.Contains("返ってきません", ex.Message);
        Assert.Equal(2, opener.Count); // 開き直しは 1 回まで

        var watch = Stopwatch.StartNew();
        Assert.Throws<PageLoadException>(() => source.ReadEntry(0, CancellationToken.None));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1)); // もう読もうとしない
        Assert.Equal(2, opener.Count);
        never.SetResult(0);
    }

    [Fact]
    public void 開き直したら中身が変わっていた()
    {
        string path = MakeZip("book.zip", "1.jpg", "2.jpg");
        var opener = new Opener(this);
        using var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMilliseconds(200));
        Assert.True(SpinWait.SpinUntil(() => !source.IsArchiveOpen, TimeSpan.FromSeconds(5)));
        foreach (var handle in _handles) handle.Dispose(); // テストの側で持っているハンドルも離して、作り直す
        MakeZip("book.zip", "1.jpg", "3.jpg");
        Assert.Contains("中身が変わりました", Assert.Throws<PageLoadException>(() => source.ReadEntry(0, CancellationToken.None)).Message);
    }

    [Fact]
    public void 閉じるときは読み出し中のものを取り消す()
    {
        string path = MakeZip("book.zip", "1.jpg");
        var opener = new Opener(this);
        var source = new ArchivePageSource(path, Limits, opener.Open, TimeSpan.FromMinutes(5));
        var started = new ManualResetEventSlim();
        opener.Fake = _ => async (_, _, token) => { started.Set(); await Task.Delay(Timeout.Infinite, token); return 0; };
        // 制限時間（Short）より前に閉じても、すぐ終わること
        var reading = Task.Run(() => source.ReadEntry(0, CancellationToken.None));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        var watch = Stopwatch.StartNew();
        source.Dispose();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2));
        Assert.ThrowsAny<OperationCanceledException>(() => reading.GetAwaiter().GetResult());
    }
}
