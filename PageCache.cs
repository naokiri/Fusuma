using System.Windows.Media.Imaging;

namespace Fusuma;

/// <summary>
/// 読み込んだページの一時保存と先読み。UI スレッドからだけ使う。
/// ・同じページを二重に読まないよう、読み込みの Task を保存する
/// ・先読みは 1 枚ずつ順番に行い、記憶している画像の合計が予算を超えたら止める
/// ・表示中のページから遠いものから捨てる（表示中のページは予算を超えても残す）
/// </summary>
public sealed class PageCache : IDisposable
{
    // 表示中のページから見て、前後どこまでを残しておくか
    private const int KeepBehind = 4;
    private const int KeepAhead = 8;

    // 次にめくる方向へ何枚先読みするか
    private const int PrefetchAhead = 4;
    private const int PrefetchBehind = 2;

    private readonly IPageSource _source;
    private readonly long _budgetBytes;
    private readonly Dictionary<int, Task<BitmapSource>> _pages = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskScheduler _uiScheduler;

    private int _first;
    private int _last = -1;
    private bool _prefetching;
    // 予算が足りず先読みしたページをすぐ捨てた場合は、表示位置が変わるまで先読みをやめる（読んでは捨てるの繰り返しを防ぐ）
    private bool _prefetchSuspended;
    private bool _disposed;

    public PageCache(IPageSource source, long budgetBytes)
    {
        _source = source;
        _budgetBytes = budgetBytes;
        _uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();
    }

    public Task<BitmapSource> Get(int index)
    {
        if (_pages.TryGetValue(index, out var existing) && !existing.IsFaulted && !existing.IsCanceled)
            return existing;

        var token = _cancel.Token;
        var task = Task.Run(() => _source.Load(index, token), token);
        _pages[index] = task;
        return task;
    }

    /// <summary>表示中の範囲 [first, last] を伝える。遠いページを捨て、前後の先読みを始める。</summary>
    public void SetVisible(int first, int last)
    {
        if (_disposed) return;
        _first = first;
        _last = last;
        _prefetchSuspended = false;
        Trim();
        PrefetchNext();
    }

    /// <summary>
    /// 読み込みを中止する。読み出し中のページがあっても待たない。
    /// 元の IPageSource の Dispose は呼び出し側が別スレッドで行う。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cancel.Cancel();
        _pages.Clear();
    }

    private long TotalBytes() => _pages.Values.Sum(SizeOf);

    private static long SizeOf(Task<BitmapSource> task) =>
        task.IsCompletedSuccessfully ? ImageLoader.ByteSize(task.Result) : 0;

    private bool IsVisible(int index) => index >= _first && index <= _last;

    private void Trim()
    {
        // 表示中のページから離れすぎたものは捨てる
        foreach (var index in _pages.Keys.ToList())
        {
            if (index < _first - KeepBehind || index > _last + KeepAhead)
                _pages.Remove(index);
        }

        // 予算を超えていたら、表示中のページから遠いものから捨てる
        long total = TotalBytes();
        if (total <= _budgetBytes) return;

        var candidates = _pages.Keys
            .Where(i => !IsVisible(i))
            .OrderByDescending(i => i < _first ? _first - i : i - _last)
            .ToList();
        foreach (var index in candidates)
        {
            if (total <= _budgetBytes) break;
            total -= SizeOf(_pages[index]);
            _pages.Remove(index);
            _prefetchSuspended = true;
        }
    }

    /// <summary>次に先読みすべきページを 1 枚だけ読み始める。読み終えたら続きを先読みする。</summary>
    private void PrefetchNext()
    {
        if (_disposed || _prefetching || _prefetchSuspended || _last < 0) return;
        if (TotalBytes() >= _budgetBytes) return;

        foreach (var index in PrefetchOrder())
        {
            // 読み込み済み・読み込み中に加え、失敗したページも飛ばす（壊れたページを読み直し続けないように。
            // 失敗したページは、実際に表示するときの Get で読み直す）
            if (_pages.ContainsKey(index))
                continue;

            _prefetching = true;
            Get(index).ContinueWith(t =>
            {
                // 先読みの失敗は、実際にそのページを表示するときに改めて報告するので、ここでは無視する
                _ = t.Exception;
                _prefetching = false;
                if (_disposed) return;
                Trim();
                PrefetchNext();
            }, CancellationToken.None, TaskContinuationOptions.None, _uiScheduler);
            return;
        }
    }

    private IEnumerable<int> PrefetchOrder()
    {
        for (int i = _last + 1; i <= Math.Min(_last + PrefetchAhead, _source.Count - 1); i++)
            yield return i;
        for (int i = _first - 1; i >= Math.Max(_first - PrefetchBehind, 0); i--)
            yield return i;
    }
}
