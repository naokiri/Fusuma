# Fusuma

連番の画像が入った圧縮ファイルを、展開せずにそのまま読める Windows 用の画像ビューアです。
漫画・画集・スキャン画像のように、順番に見ていく画像の束を、マウスホイールで次々にめくって読むことを一番に考えて作っています。

- zip / cbz・7z / cb7・rar / cbr・tar / cbt を展開せずに開き、中の画像をファイル名の連番順（`2.jpg` が `10.jpg` より前）に並べます
- 画像ファイルやフォルダもそのまま開けます
- 見開き表示（右綴じ・左綴じ）、ウィンドウ・横幅・縦幅に合わせた表示、拡大・縮小
- 左端から出てくるフォルダの一覧（サムネイル付き）。クイックアクセス・お気に入り・履歴・名前での絞り込み
- 開いたものの履歴と、前回読んでいたページからの再開
- 右端から出てくる画像の情報（ファイルの情報、EXIF、位置情報など）
- 前後の画像の先読み、巨大なファイルや壊れた画像への対策

機能の詳しい一覧は [FEATURES.md](FEATURES.md)、変更の記録は [CHANGELOG.md](CHANGELOG.md) にあります。

## 動く環境

- Windows 10 / 11（64 ビット）
- 配布する exe は .NET を同梱しているので、.NET を入れていない PC でも動きます
- WebP・HEIC・AVIF などは、Windows に対応する画像拡張機能が入っている場合に表示できます

## 使い方

`Fusuma.exe` を起動し、画像・フォルダ・圧縮ファイルをウィンドウにドラッグ＆ドロップするか、Ctrl+O で開きます。
`Fusuma.exe 本.zip` のように、開くものを引数で渡すこともできます。

おもな操作：

| 操作 | 動作 |
|---|---|
| マウスホイール / → ← / Space | 次の画像・前の画像 |
| Home / End | 最初 / 最後の画像 |
| Ctrl＋→ / Ctrl＋← | 同じフォルダの次 / 前の圧縮ファイル |
| B / N | 見開きの ON・OFF / 右綴じ ⇔ 左綴じ |
| Shift＋→ / Shift＋← | 見開きのページの組み合わせを 1 枚ずらす |
| 0 / 1 / 2 / 3 | ウィンドウに合わせる / 原寸 / 横幅に合わせる / 縦幅に合わせる |
| Ctrl＋ホイール / + / − | 拡大・縮小 |
| 左ドラッグ / ダブルクリック | 画像の移動 / 原寸 ⇔ 元の表示 |
| F | 表示中の圧縮ファイルをお気に入りに追加 / から外す |
| Ctrl＋W | 表示中のものを閉じる（ウィンドウは開いたまま） |
| F11 / Enter / Esc | 全画面の切り替え / 全画面の解除（全画面でなければアプリを終了） |
| S / T | ステータスバー / タイトルバーの表示・非表示 |
| 画像を右クリック | 表示の大きさの決め方、ステータスバー・タイトルバーの表示、閉じる |
| ウィンドウの左端・右端にマウスを近づける | フォルダの一覧 / 画像の情報のパネルを出す |

## 設定

設定は `%APPDATA%\Fusuma\settings.json` に保存されます。キーの割り当てや、扱うファイルの大きさの上限なども、このファイルを編集して変えられます（Fusuma を閉じてから編集してください）。
項目の一覧は [FEATURES.md](FEATURES.md) の「設定」の節にあります。

`--settings` で別の設定ファイルを使うこともできます（テストや動作確認で、ふだんの設定を変えないため）。

```powershell
Fusuma.exe 本.zip --settings D:\test\settings.json
```

## ビルド

.NET 8 SDK が必要です。

```powershell
dotnet build Fusuma.csproj
```

配布用の exe（1 ファイル、.NET 同梱）を作るとき：

```powershell
dotnet publish Fusuma.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

`publish\` に `Fusuma.exe` と、`LICENSE`・`THIRD-PARTY-NOTICES.md` ができます。exe を配るときは、この 2 つも一緒に配ってください。

### テスト

```powershell
dotnet test Fusuma.Tests
```

### アイコン

アイコンの絵は [AppIcon.cs](AppIcon.cs) に図形で書いてあります。絵を変えたら、`Assets\Fusuma.ico` を作り直します。

```powershell
dotnet run --project tools\IconGenerator
```

## ライセンス

Copyright (C) 2026 Naoaki Iwakiri

このプログラムはフリーソフトウェアです。GNU General Public License バージョン 3、またはそれ以降のバージョン（GPL-3.0-or-later）の条件のもとで、再配布・改変できます。全文は [LICENSE](LICENSE) にあります。

このプログラムは役に立つことを願って配布していますが、**まったくの無保証**です。商品性や特定の目的への適合性についての保証もありません。

配布する exe には、次のライブラリが含まれます（いずれも MIT ライセンス）。著作権表示とライセンス文は [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) にあります。

- [SharpCompress](https://github.com/adamhathcock/sharpcompress)（圧縮ファイルの読み込み）
- [.NET](https://github.com/dotnet/runtime) と [WPF](https://github.com/dotnet/wpf)
