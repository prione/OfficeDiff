"""Audit difference categories, relevant Excel addresses and UI counts against the test inputs."""
from pathlib import Path as P
from collections import defaultdict, Counter
from zipfile import ZipFile
import csv
def read(name):
    return csv.DictReader((s for s in P('logs/'+name+'-4.6.9.tsv').read_text(encoding='utf-8-sig').splitlines() if s and s[0]!='#'),delimiter='\t')
def want(case,mode,n):
    off=mode=='OFF'
    ext,k=case.split('-',1)
    if k in ['refs','semantic']:
        cells=[6,7] if k=='refs' else list(range(3,17)) if off else [4,5,6,7,9,10,12,13]
        out=[(0 if off or i<12 else i-11,'A'+str(i)) for i in cells]
        if k=='semantic' and off:out.extend([(1,'A12'),(2,'A13')])
        return sorted(out)
    if k.startswith(('table-','para-')) or k=='inline':
        return [(0,'')]*int(off or k.endswith('-text'))
    kinds={'color':(1,'C15'),'fill':(3,'F15'),'move':(3,'A15'),'line':(3,'B7'),'label':(0,'F5'),'body':(0,'A1')}
    if k=='mix':out=list(kinds.values())
    elif k in kinds:out=[kinds[k]]
    elif k.startswith('space-'):out=[kinds[k[6:]]]+([kinds['body']] if off else [])
    elif k=='space':out=[kinds['label'],kinds['body']] if off else []
    elif k=='base':out=[]
    else:out=[kinds['body']] if off else []
    if ext.startswith('vsd') and k=='space' and off:out=out[:1]
    if not ext.startswith('xls'):out=[(j,'') for j,a in out]
    assert len(out)==n
    return sorted(out)
passed=Counter()
failed=Counter()
expected={}
for group,detail in [('check','details'),('edges','edge-details')]:
    hits=defaultdict(list)
    for line in P(f'logs/{detail}-4.6.9.tsv').read_text(encoding='utf-8-sig').splitlines():
        case,mode,page,kind,location,*rest=line.split('\t')
        hits[case,mode].append((int(kind),location.split()[-1] if case.startswith('xls') else ''))
    for row in read(group):
        case,mode=row['case'],row['mode']
        n=int(row['expected'])
        expected[case,mode]=int(row['actual'])
        entries=sorted(hits[case,mode])
        assert len(entries)==int(row['actual'])
        target=want(case,mode,n)
        assert len(target)==n
        if entries==target:passed[mode]+=1
        else:
            print('mismatch',case,mode,'expected',target,'actual',entries)
            failed[mode]+=1
print('PASS',dict(passed),'FAIL',dict(failed))
with ZipFile('cases/inline-0.docx') as a, ZipFile('cases/inline-1.docx') as b:
    assert set(a.namelist())==set(b.namelist())
    for part in a.namelist():
        revised=b.read(part)
        if part=='word/document.xml':revised=revised.replace(b'A    B',b'AB')
        assert a.read(part)==revised,part
print('inline documents: identical except for 4 spaces')
counts=Counter()
issues=0
for r in read('probe'):
    k=r['case'],r['ignore']
    assert int(r['diffs'])==expected[k],k
    issues+=r['diffs']!=r['expected']
    counts[k]+=1
assert len(counts)==24 and set(counts.values())=={2}
print('UI toggles on edge cases',sum(counts.values()),'inconsistent with backend',0,'different from desired',issues)

assert not failed and sum(passed.values())==274 and issues==0
