# 空白判定、切り替えと表示の追加試験

試験 ZIP を展開したディレクトリの run に配布版 EXE を置いてください。ここで使用する原稿はすべて合成データです。PowerShell の例は 64 ビット版 .NET Framework 4.8 用です。今回の実測は Linux と Mono で行いました。

## 手動での確認

- cases/refs-0.xlsx と cases/refs-1.xlsx の A6 と A7 を比較します。空白無視を切り替えても、どちらの条件でも参照先の変化が 2 件残ります。
- cases/inline-0.docx と cases/inline-1.docx では、ON が 0 件、OFF が文字 1 件です。印影のような行内画像に見かけの移動があります。
- cases/table-tab-0.docx と cases/table-tab-1.docx では、OFF でタブが ⇥ と表示されます。cases/para-lf-0.docx と cases/para-lf-1.docx では、OFF で手動改行が ↵ と表示されます。
- large/dense-0.xlsx と large/dense-1.xlsx では、ON で末尾付近の文字色と値の 2 件、OFF で先頭セルの空白を加えた 3 件です。

## 実行例

試験用の一時ディレクトリで実行します。ログは同梱の測定結果と混ぜないでください。試験中は対象ウィンドウを他の画面で覆わないでください。VisualChecks はモニターのスクリーンショットを保存するため、専用の仮想デスクトップを推奨します。

~~~powershell
$exe = (Resolve-Path .\run\OfficeDiff-4.6.9-Windows-x64.exe).Path
$cc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force logs, visual | Out-Null
foreach ($t in 'VerifySpaces','Toggle','EarlyVisible','Probe','VisualChecks') {
    & $cc /nologo /platform:x64 /optimize+ /codepage:65001 /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$t.exe" "$t.cs"
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $t" }
}
.\VerifySpaces.exe $exe check469.tsv logs/details-4.6.9.tsv | Set-Content -Encoding UTF8 logs/check-4.6.9.tsv
.\VerifySpaces.exe $exe edges.tsv logs/edge-details-4.6.9.tsv | Set-Content -Encoding UTF8 logs/edges-4.6.9.tsv
foreach ($case in 'sheets','small','small-reverse','sheets-reverse') {
    .\Toggle.exe $exe "$case.tsv" | Set-Content -Encoding UTF8 "logs/$case-4.6.9.tsv"
    if ($LASTEXITCODE -ne 0) { throw "Toggle failed for $case" }
}
.\EarlyVisible.exe $exe early.tsv | Set-Content -Encoding UTF8 logs/early-4.6.9.tsv
.\Probe.exe $exe probe.tsv | Set-Content -Encoding UTF8 logs/probe-4.6.9.tsv
.\VisualChecks.exe $exe visual.tsv | Set-Content -Encoding UTF8 logs/visual-4.6.9.tsv
python audit469.py
python stats469.py
~~~

- 入力は TSV で、組名、左、右、ON 期待件数、OFF 期待件数、任意の往復回数です。差分の詳細は、組名、条件、ページ、種類、場所、説明、領域、左右の番号です。種類は 0 が文字、1 が文字色、2 がセル書式、3 が画像・図形、4 が接続です。
- アプリ起動直後の追試は、Toggle.exe の入力を first.tsv として別プロセスで 8 回繰り返します。各試験の終了コード、ログ末尾および例外出力も確認します。判定失敗のある試験は終了コード 1 を返します。audit469.py と stats469.py は Python 3 用です。ログの列名は英語のままにしてください。
- 同梱の測定結果を再集計する場合は、results/whitespace 内のファイルを空の logs ディレクトリにコピーします。stats469.py は最初に全件検索が完了した状態の 160 回を集計します。EarlyVisible は索引に依存しない画面更新と全件検索完了を分け、表示中のセル A1 の強調状態も確認します。
- 配布 EXE の起動確認と保存を含めた一連の操作は README.md の手順を参照してください。Linux では mcs の C# 5、最適化あり、x64 でコンパイルし、96 dpi の Xvfb で mono-sgen により実行しました。
