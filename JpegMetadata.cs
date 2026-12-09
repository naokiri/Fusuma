using System.IO;

namespace Fusuma;

/// <summary>JPEG に付いている情報（EXIF・XMP・Photoshop の情報など）を扱う</summary>
public static class JpegMetadata
{
    /// <summary>
    /// 画素の表示に要らない情報の区切り（APP1〜APP15 のうち、残すもの以外）を外した JPEG を返す。
    /// 残すのは APP0（JFIF）、APP2（ICC プロファイル＝色の情報）、APP14（Adobe＝色の並びの情報）と、画素に関わる区切りすべて。
    /// JPEG でないとき、形が崩れていて区切りをたどれないとき、外すものがないときは null。
    /// </summary>
    public static byte[]? Strip(byte[] jpeg)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return null;

        using var output = new MemoryStream(jpeg.Length);
        output.Write(jpeg, 0, 2);
        int i = 2;
        bool removed = false;
        while (true)
        {
            if (i + 4 > jpeg.Length || jpeg[i] != 0xFF) return null;
            byte marker = jpeg[i + 1];
            // 区切りの間の埋め草（FF が続く）
            if (marker == 0xFF) { i++; continue; }
            // 長さを持たない区切り
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7)) { output.Write(jpeg, i, 2); i += 2; continue; }
            // 画像の終わり、または画素のデータの始まり：ここから後ろはそのまま
            if (marker is 0xD9 or 0xDA) break;

            int length = (jpeg[i + 2] << 8) | jpeg[i + 3];
            if (length < 2 || i + 2 + length > jpeg.Length) return null;
            if (marker is >= 0xE1 and <= 0xEF and not 0xE2 and not 0xEE)
                removed = true;
            else
                output.Write(jpeg, i, 2 + length);
            i += 2 + length;
        }
        if (!removed) return null;
        output.Write(jpeg, i, jpeg.Length - i);
        return output.ToArray();
    }
}
