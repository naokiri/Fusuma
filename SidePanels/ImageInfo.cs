using System.Globalization;
using System.IO;

namespace Fusuma;

/// <summary>右の情報パネルに出す、1 ページ分の情報を組み立てる（画面に依存しない部分）</summary>
public static class ImageInfo
{
    public const string FileGroup = "ファイル";

    /// <summary>まとまりを出す順（ファイル → 説明 → 画像 → 撮影 → 位置情報 → その他）</summary>
    public static IEnumerable<string> GroupOrder => new[] { FileGroup }.Concat(ImageMetadataReader.GroupOrder);

    /// <summary>
    /// ファイルの情報と、画像から読んだ情報を、まとまりごとの項目にする。
    /// </summary>
    /// <param name="width">表示している画像の横のピクセル数（わからなければ 0）</param>
    /// <param name="readError">画像ファイルを読めなかったときの理由（情報は出せるところまで出す）</param>
    public static List<(string Group, List<MetadataField> Fields)> Build(
        PageFileInfo file, int width, int height, ImageMetadata? metadata, string? readError = null)
    {
        var fields = new List<MetadataField>();
        void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) fields.Add(new(FileGroup, name, value));
        }

        Add("名前", file.Name);
        if (file.ArchivePath != null)
        {
            Add("圧縮ファイル", file.ArchivePath);
            if (file.Location != file.Name) Add("圧縮ファイルの中", file.Location);
        }
        else
        {
            Add("場所", Path.GetDirectoryName(file.Location));
        }
        if (file.Size is { } size) Add("大きさ", FormatSize(size));
        if (width > 0 && height > 0) Add("画素数", $"{width} × {height}");
        Add("形式", metadata?.Format);
        Add("作成日時", FormatDate(file.Created));
        Add("更新日時", FormatDate(file.Modified));
        Add("読み取り", readError);

        if (metadata != null) fields.AddRange(metadata.Fields);

        return GroupOrder
            .Select(group => (group, fields.Where(f => f.Group == group).ToList()))
            .Concat(fields.Where(f => !GroupOrder.Contains(f.Group)).GroupBy(f => f.Group).Select(g => (g.Key, g.ToList())))
            .Where(x => x.Item2.Count > 0)
            .ToList();
    }

    /// <summary>「1.6 MB（1,690,184 バイト）」のように、わかりやすい大きさとバイト数を並べる</summary>
    public static string FormatSize(long bytes) =>
        bytes < 1024
            ? $"{bytes.ToString("N0", CultureInfo.InvariantCulture)} バイト"
            : $"{PageSource.FormatBytes(bytes)}（{bytes.ToString("N0", CultureInfo.InvariantCulture)} バイト）";

    public static string? FormatDate(DateTime? date) =>
        date is { } d && d.Year > 1980 ? d.ToString("yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture) : null;

    /// <summary>コピー用の文字列（「名前: 値」を 1 行ずつ。まとまりの名前を見出しにする）</summary>
    public static string ToText(IEnumerable<(string Group, List<MetadataField> Fields)> groups) =>
        string.Join(Environment.NewLine + Environment.NewLine, groups.Select(g =>
            $"[{g.Group}]" + Environment.NewLine + string.Join(Environment.NewLine, g.Fields.Select(f => $"{f.Name}: {f.Value}"))));
}
