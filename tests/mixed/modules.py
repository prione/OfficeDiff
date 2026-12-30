"""Check the complete shipping source list, plus boundaries that matter to this application."""
import re,sys,csv
from pathlib import Path
categories=[
 ('起動とファイル選択','Program Files OfficeFormats','ProductTests, ReviewTests, desktop.py'),
 ('編集と監視','OfficeEditor EditRefresh','EditTests, ProductTests, Lifecycle'),
 ('画面とナビゲーション','MainWindow PageView Controls ChangeList Spread SheetControls ViewportInput','ViewportTests, ReviewTests, desktop.py'),
 ('表示領域','PageViewport SheetViewport SheetPainting ViewportCache ViewportPainting SheetLayout','ViewportTests, ConcurrencyTests, Huge'),
 ('表示とバックグラウンド処理','RenderSession DisplayRange Prefetch ComparisonScan SheetSearch','BackgroundTests, StageTests, ConcurrencyTests'),
 ('一覧と保存領域','DifferenceStore Entries','EntryTests, ReviewTests, BackgroundTests'),
 ('共通の読取と色','Package QuickPage OfficeColors','ProductTests, FaultProbe, Matrix'),
 ('旧形式','LegacyOffice LegacyArt LegacyExcel LegacyFreeform LegacyVisio','LegacyTests, ArtTests, Matrix'),
 ('Excel','DirectSheet Excel SheetRows SheetStructure RowAlignment CellPictures','SheetTests, ProductTests, PictureIoTests, Huge'),
 ('Word','DirectWord WordChanges WordShapes','WordReflowTests, ComplexTests, ProductTests'),
 ('PowerPoint と Visio','DirectSlides DirectVisio','InsertionTests, ProductTests, Matrix'),
 ('表と対応付け','TableLayout DocumentGrid GridAlignment PageAlignment Sequence Alignment','GridTests, InsertionTests, ComplexTests, ProductTests'),
 ('図形と SmartArt','SheetArt SmartArt SmartLayout FlowStyle FlowCanvas FlowPaths FlowDiff CustomPath','ArtTests, FlowTests, StageTests, Matrix'),
 ('描画と比較','Diff PageDiff QuickCanvas PictureComparison WorkBuffers','PictureIoTests, SharedPictureTests, Matrix, Repeat')]
root=Path(sys.argv[1])
files={f.stem:f for f in (root/'src').glob('*.cs')}
touched=set()
with open('modules.csv','w',encoding='utf-8-sig',newline='') as out:
 w=csv.writer(out,lineterminator='\n')
 w.writerow(['担当範囲','ファイル名','行数','主な関連試験'])
 for label,items,tests in categories:
  for stem in items.split():
   assert stem not in touched
   touched.add(stem)
   p=files[stem]
   w.writerow([label,p.name,len(p.read_text().splitlines()),tests])
assert touched==set(files),sorted(set(files)-touched)
print('PASS',len(files),'shipping source files assigned once in',len(categories),'groups')
checks=[
 ('Office process launch',r'Process\.Start\s*\(',{'OfficeEditor'}),
 ('Registry access',r'RegistryKey\.',{'OfficeEditor'}),
 ('Temporary file name',r'Path\.GetTempPath\(',{'SheetRows'}),
 ('File system watcher',r'new FileSystemWatcher\(',{'EditRefresh'}),
 ('Render worker',r'new Thread\(',{'RenderSession'}),
 ('Editor program list',r'"(?:EXCEL|WINWORD|POWERPNT|VISIO)\.EXE"',{'OfficeFormats'}),
 ('Shared overlay indexing',r'\.PlainCount\s*=',{'PageDiff'}),
 ('References only used by tests',r'\bPreview\.Load\(|\bDiff\.Compare\(|\bPackage\.Read\(',set()),
 ('No network clients',r'WebClient|WebRequest|HttpClient|TcpClient|UdpClient|Socket\(',set()),
 ('No registry writes',r'\.SetValue\(|\.CreateSubKey\(',set()),
 ('No writes to original documents',r'File\.(?:Copy|Move|Replace|Create|Write\w+|Append\w+)\(',set())]
for label,pattern,want in checks:
 found={k for k,f in files.items() if re.search(pattern,f.read_text())}
 assert want==found,(label,found)
 print('PASS',label,', '.join(sorted(found)))
