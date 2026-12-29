from pathlib import Path
import csv, sys, re, hashlib
from collections import Counter
products={'doc':'Word','ppt':'PowerPoint','xls':'Excel','vsd':'Visio'}
names={'base':'同一内容','space':'空白のみ','strict':'空白も検出','body':'管理番号','label':'図形内の文字','color':'文字色','fill':'塗りつぶし','move':'移動','line':'線色','mix':'6種類の変更','wordfill':'旧Word 少数図形','wordtextfill':'旧Word 文字と少数図形'}
edits=['body','label','color','fill','move','line']
extensions=[s for old in products for s in (old,old+'x')]
want={f'{a}-{b}-{case}' for old in products for a in (old,old+'x') for b in (old,old+'x') for case in (list(names)[:10] if a==b else ['base','space','mix'])}
def read(f):
 return [row.split('\t') for row in Path(f).read_text(encoding='utf-8-sig').splitlines() if row]
def kind(row):
 text=row[3]
 if row[1]=='0':
  if '承認' in text and '却下' in text:return 'label'
  if ('A42' in text and 'B42' in text) or text=='A → B':return 'body'
 if row[1]=='1' and '差戻' in text:return 'color'
 if row[1]=='3':
  if '線色' in text:return 'line'
  if '塗りつぶし' in text and '保存' in text:return 'fill'
  if '位置・サイズ' in text and '再申請' in text:return 'move'
 raise AssertionError(row)
def check(file,folder='run',again=False):
 res=[]
 for line in read(file):
  key=line[0]
  assert line[1]=='OK',line
  a,b,case=key.split('-')[-3:]
  lines=read(Path(folder)/(key+'.tsv'))
  expected=0 if case in ['base','space'] else (1 if a.startswith('vsd') else 2) if case=='strict' else 6 if case=='mix' else 1
  assert expected==len(lines)==int(line[3])==int(line[5]),(line,expected,lines)
  assert line[4]==line[6]==('1' if expected else ''),line
  if case.startswith('word'):
   assert lines[0][1]=='3' and '塗りつぶし' in lines[0][3],lines
  elif case=='strict':
   assert all(x[1]=='0' for x in lines),lines
  elif lines:
   assert Counter(kind(x) for x in lines)==Counter(edits if case=='mix' else [case]),(key,lines)
  for x in lines:
   assert len(x)==10 and x[0]=='1'
   l,t,w,h=map(float,x[4:8])
   assert w>0 and h>0 and l>=0 and t>=0 and l+w<1.00001 and t+h<1.00001,(key,x)
   if case!='strict':assert min(map(int,x[8:]))>=0,(key,x)
  if again:
   assert lines==read(Path(folder)/(key+'-bg.tsv'))
   if not case.startswith('word'):
    assert lines==read(Path(folder)/(key.split('-',1)[1]+'.tsv')),(key,lines)
  res.append([key,products[a.rstrip('x')],a,b,names[case],expected,int(line[3]),int(line[5]),'一致','合格',' / '.join(x[3] for x in lines)])
 if not again:
  assert len(res)==104 and {r[0] for r in res}==want
 else:
  assert len(res)==50 and len({r[0] for r in res})==50
 print(file,len(res),'PASS')
 return res
if __name__=='__main__':
 for item in Path('SHA256SUMS.txt').read_text().splitlines():
  sha,path=item.split('  ')
  assert hashlib.sha256(Path(path).read_bytes()).hexdigest()==sha,path
 check(sys.argv[1] if len(sys.argv)>1 else 'complete.tsv')
 if len(sys.argv)>2:check(sys.argv[2],again=True)
