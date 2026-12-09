using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Fusuma;

/// <summary>
/// サムネイルをバックグラウンドで作る。
/// ・まずディスクに保存したサムネイルを探す（手元のディスクを読むだけなので、作るのを待たずに別の枠で行う）
/// ・なければ作る。同時に作るのは少数に限る（ディスクやネットワーク、CPU を占有しない）
/// ・最後に頼まれたものから処理する（素早くスクロールしたとき、今見えている項目が先にできる）
/// ・作ったサムネイルはメモリにも一定数まで覚えておく
/// ・止めているあいだ（ファイルを開いている最中など）は作らない。作りかけのものは中止し、再開したら作り直す
/// </summary>
public sealed class ThumbnailLoader
{
    private const int MaxParallelDisk = 4;
    private const int MaxCached = 500;

    private readonly Func<LoadLimits> _limits;
    private readonly Dispatcher _dispatcher;
    private readonly ThumbnailDiskCache? _disk;
    private readonly object _lock = new();
    // ディスクに保存したものを探す依頼と、作る依頼
    private readonly List<Job> _pendingDisk = new();
    private readonly List<Job> _pending = new();
    private int _runningDisk;
    private int _running;
    // 今作っているもののパス（作り始めた順）
    private readonly List<string> _creatingPaths = new();
    private int _notifyScheduled;
    private CancellationTokenSource _cts = new();
    private readonly int _maxParallel;
    // 止めている数（Pause の数だけ Resume されたら再開する）と、止めたときに作りかけのものを中止する印
    private int _pauseCount;
    private CancellationTokenSource _pauseCts = new();

    // 作ったサムネイル（失敗も覚えて、何度も作り直さない）。古いものから捨てる。UI スレッドだけで使う
    private readonly Dictionary<(string, DateTime, int), (BitmapSource? Bitmap, string? Error)> _cache = new();
    private readonly LinkedList<(string, DateTime, int)> _cacheOrder = new();

    private readonly TimingLog _log;

    // Requested は頼まれた時刻（Stopwatch のタイムスタンプ。順番待ちの時間を記録するため）
    private sealed record Job(BrowserItem Item, int Box, CancellationToken Token, long Requested);

    /// <param name="maxParallel">同時に作る数（保存したものを探すのは別枠）</param>
    /// <param name="log">かかった時間の記録（null なら記録しない）</param>
    public ThumbnailLoader(Func<LoadLimits> limits, Dispatcher dispatcher, ThumbnailDiskCache? disk = null, int maxParallel = 2,
        TimingLog? log = null)
    {
        _limits = limits;
        _dispatcher = dispatcher;
        _disk = disk;
        _maxParallel = Math.Max(1, maxParallel);
        _log = log ?? TimingLog.Disabled;
        // 前回までに溜まった分が上限を超えていれば減らす
        _disk?.PruneInBackground();
    }

    /// <summary>今の様子が変わったとき（UI スレッドで、まとめて呼ぶ）</summary>
    public event Action<ThumbnailActivity>? ActivityChanged;

    /// <summary>今の様子（探している・作っている・待っている数）</summary>
    public ThumbnailActivity Activity
    {
        get
        {
            lock (_lock)
                return new ThumbnailActivity(_pendingDisk.Count + _runningDisk, _running, _pending.Count,
                    _creatingPaths.Count > 0 ? _creatingPaths[^1] : null, _pauseCount > 0);
        }
    }

    /// <summary>
    /// サムネイル作りを止める（ファイルを開いている最中に読み込みを取り合わないように）。
    /// 作りかけのものは中止し、再開したら作り直す。保存したサムネイルを探すのは手元のディスクだけなので続ける。
    /// 呼んだ数だけ Resume を呼ぶこと。
    /// </summary>
    public void Pause()
    {
        lock (_lock)
        {
            if (_pauseCount++ == 0) _pauseCts.Cancel();
        }
        NotifyActivity();
    }

    /// <summary>Pause で止めたサムネイル作りを再開する。</summary>
    public void Resume()
    {
        lock (_lock)
        {
            if (_pauseCount == 0) return;
            if (--_pauseCount == 0) _pauseCts = new CancellationTokenSource();
        }
        Pump();
    }

    /// <summary>サムネイルを頼む（UI スレッドから呼ぶ）。box は長いほうの辺のピクセル数。</summary>
    public void Request(BrowserItem item, int box)
    {
        var key = (item.Path, item.LastWrite, box);
        if (_cache.TryGetValue(key, out var cached))
        {
            item.SetThumbnail(cached.Bitmap, cached.Error);
            return;
        }

        lock (_lock)
        {
            var request = new Job(item, box, _cts.Token, Stopwatch.GetTimestamp());
            if (_disk != null) _pendingDisk.Add(request);
            else _pending.Add(request);
        }
        Pump();
    }

    /// <summary>まだ済んでいない依頼を取り消す（別のフォルダへ移ったとき）。</summary>
    public void CancelPending()
    {
        lock (_lock)
        {
            _pendingDisk.Clear();
            _pending.Clear();
            _cts.Cancel();
            _cts = new CancellationTokenSource();
        }
        NotifyActivity();
    }

    private void Pump()
    {
        lock (_lock)
        {
            while (_runningDisk < MaxParallelDisk && TakeLatest(_pendingDisk) is { } request)
            {
                _runningDisk++;
                Task.Run(() => DiskWork(request));
            }
            while (_pauseCount == 0 && _running < _maxParallel && TakeLatest(_pending) is { } request)
            {
                _running++;
                _creatingPaths.Add(request.Item.Path);
                var limits = _limits();
                var pauseToken = _pauseCts.Token;
                Task.Run(() => Work(request, limits, pauseToken));
            }
        }
        NotifyActivity();
    }

    // 様子の変化は細かく起きるので、UI スレッドが手すきのときにまとめて 1 回知らせる
    private void NotifyActivity()
    {
        if (Interlocked.Exchange(ref _notifyScheduled, 1) == 1) return;
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            Volatile.Write(ref _notifyScheduled, 0);
            ActivityChanged?.Invoke(Activity);
        });
    }

    // 取り消されていない依頼のうち、最後に頼まれたものを取り出す
    private static Job? TakeLatest(List<Job> list)
    {
        while (list.Count > 0)
        {
            var request = list[^1];
            list.RemoveAt(list.Count - 1);
            if (!request.Token.IsCancellationRequested) return request;
        }
        return null;
    }

    private static string DiskKey(Job r) => ThumbnailDiskCache.KeyOf(r.Item.Path, r.Item.LastWrite, r.Item.Size, r.Box);

    private void DiskWork(Job request)
    {
        bool found = false;
        BitmapSource? bitmap = null;
        string? error = null;
        try
        {
            if (!request.Token.IsCancellationRequested)
            {
                long start = Stopwatch.GetTimestamp();
                found = _disk!.TryGet(DiskKey(request), out bitmap, out error);
                if (found && _log.Enabled)
                {
                    _log.Write("サムネイル(保存済み)",
                        $"待ち={TimingLog.Ms(Stopwatch.GetElapsedTime(request.Requested, start))} " +
                        $"読む={TimingLog.Ms(Stopwatch.GetElapsedTime(start))} 結果={(error == null ? "ok" : error)}",
                        request.Item.Path);
                }
            }
        }
        catch
        {
            // ディスクのキャッシュが使えなくても、作れば済む
        }
        finally
        {
            lock (_lock)
            {
                _runningDisk--;
                // 見つからなければ作る依頼に回す
                if (!found && !request.Token.IsCancellationRequested) _pending.Add(request);
            }
            Pump();
        }

        if (found) Deliver(request, bitmap, error);
    }

    private void Work(Job request, LoadLimits limits, CancellationToken pauseToken)
    {
        BitmapSource? bitmap = null;
        string? error = null;
        bool canceled = false;
        bool paused = false;
        bool permanent = false;
        long start = Stopwatch.GetTimestamp();
        var timing = new ThumbnailTiming { Wait = Stopwatch.GetElapsedTime(request.Requested, start) };
        try
        {
            // 別のフォルダへ移ったとき、または止めたときに中止する
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, pauseToken);
            linked.Token.ThrowIfCancellationRequested();
            // 圧縮ファイルを開いて一覧を作る処理は途中で中止できないので、その後の区切りで中止する（Create の中）
            bitmap = Create(request.Item, request.Box, limits, linked.Token, timing);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
            // 止めたために中止したものは、再開したら作り直す
            paused = pauseToken.IsCancellationRequested && !request.Token.IsCancellationRequested;
            timing.Result = paused ? "中止(ファイルを開くため。後で作り直す)" : "中止(別のフォルダへ移ったため)";
        }
        catch (PageLoadException ex)
        {
            // 画像が入っていない・大きすぎる・画像として読めない、など。作り直しても同じなのでディスクにも記録する
            error = ex.Message;
            permanent = true;
            timing.Result = ex.Message;
        }
        catch (Exception ex)
        {
            // 壊れたファイルなどは、アイコンを警告に変えて理由をツールチップに出す。
            // ネットワークが切れたなど一時的なこともあるので、ディスクには記録しない（次に起動したとき作り直す）
            error = ex.Message;
            timing.Result = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            timing.Total = Stopwatch.GetElapsedTime(start);
            if (_log.Enabled) _log.Write("サムネイル(作成)", timing.Describe(), request.Item.Path);

            lock (_lock)
            {
                _running--;
                _creatingPaths.Remove(request.Item.Path);
                if (paused) _pending.Add(request);
            }
            Pump();
        }

        if (canceled) return;
        if (_disk != null)
        {
            if (bitmap != null) _disk.Save(DiskKey(request), bitmap);
            else if (permanent && error != null) _disk.SaveError(DiskKey(request), error);
        }
        Deliver(request, bitmap, error);
    }

    private void Deliver(Job request, BitmapSource? bitmap, string? error)
    {
        _dispatcher.BeginInvoke(() =>
        {
            Remember((request.Item.Path, request.Item.LastWrite, request.Box), bitmap, error);
            request.Item.SetThumbnail(bitmap, error);
        });
    }

    private static BitmapSource? Create(BrowserItem item, int box, LoadLimits limits, CancellationToken token, ThumbnailTiming timing)
    {
        long start = Stopwatch.GetTimestamp();
        if (item.Kind == BrowserItemKind.Image)
        {
            using var stream = FolderPageSource.OpenImageFile(item.Path, limits);
            timing.Open = Stopwatch.GetElapsedTime(start);
            token.ThrowIfCancellationRequested();
            start = Stopwatch.GetTimestamp();
            var image = ImageLoader.DecodeThumbnail(stream, limits.MaxPixels, box);
            timing.Decode = Stopwatch.GetElapsedTime(start);
            return image;
        }

        // 圧縮ファイルは、中の最初の画像（表示するときと同じ並び順での 1 枚目）を表紙として使う
        using var archive = new ArchivePageSource(item.Path, limits);
        timing.Open = archive.OpenTime;
        timing.List = archive.ListTime;
        timing.Entries = archive.Count;
        if (archive.Count == 0) throw new PageLoadException("画像が入っていません");
        token.ThrowIfCancellationRequested();

        start = Stopwatch.GetTimestamp();
        using var entry = archive.ReadEntry(0, token);
        timing.Read = Stopwatch.GetElapsedTime(start);
        timing.ReadBytes = entry.Length;

        start = Stopwatch.GetTimestamp();
        var thumbnail = ImageLoader.DecodeThumbnail(entry, limits.MaxPixels, box);
        timing.Decode = Stopwatch.GetElapsedTime(start);
        return thumbnail;
    }

    private void Remember((string, DateTime, int) key, BitmapSource? bitmap, string? error)
    {
        if (_cache.ContainsKey(key)) return;
        _cache[key] = (bitmap, error);
        _cacheOrder.AddLast(key);
        while (_cacheOrder.Count > MaxCached)
        {
            _cache.Remove(_cacheOrder.First!.Value);
            _cacheOrder.RemoveFirst();
        }
    }
}
