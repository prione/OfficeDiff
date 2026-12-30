import csv
from statistics import median
from pathlib import Path as P
from collections import defaultdict
runs=defaultdict(list)
for tag in ('sheets','sheets-reverse','small','small-reverse'):
    log=P(f'logs/{tag}-4.6.9.tsv').read_text(encoding='utf-8-sig')
    assert '# PASS' in log
    for row in csv.DictReader((s for s in log.splitlines() if s and s[0]!='#'),delimiter='\t'):
        assert row['diffs']==row['expected']
        runs[row['case']].append(row)
def metrics(rows):
    def values(col='view_ms',mode=None):return [float(row[col]) for row in rows if not mode or row['ignore']==mode]
    view=values()
    total=values('all_ms')
    return [len(rows),round(min(view),1),round(median(values(mode='OFF')),1),round(median(values(mode='ON')),1),round(median(view),1),round(max(view),1),sum(v>100 for v in view),sum(v>500 for v in view),round(median(total),1),round(max(total),1),round(max(values('return_ms')),1)]
if __name__=='__main__':
    print('case\tn\tmin_ms\tto_OFF_ms\tto_ON_ms\tmedian_ms\tmax_ms\tgt100\tgt500\tall_median_ms\tall_max_ms\treturn_max_ms')
    assert len(runs)==10 and all(len(r)==16 for r in runs.values())
    for k,v in runs.items():print(k,*metrics(v),sep='\t')
    for name,keys in [('sheet',['base','dense']),('mixed',[k for k in runs if k not in ['base','dense']]),('total',runs)]:
        print(name,*metrics([r for k in keys for r in runs[k]]),sep='\t')
