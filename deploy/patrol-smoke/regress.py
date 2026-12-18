"""Evaluate video and timing after freezing the candidate. No hardware calls."""
import argparse
import csv
import json
import os
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor
from scripts.pipeline import execute
from demo import replay
from events11 import metrics
from experiment import table


def videos():
    jobs = {f'events-{scan}':['events11.py','--scan',scan] for scan in ('off','low','high')}
    jobs['blind']=['events11.py','--split','blind']
    for name in ('beaver','mountain','i270'):
        if Path(f'data/raw/videos/{name}.webm').exists():
            jobs[name+'-drive']=['road_review.py',name,'--model','candidate']
    for mode in ('moving','stopped','unknown'):
        jobs['demo-'+mode]=['demo.py','--input','samples/demo.mp4','--out','runs/demo-'+mode,'--model','candidate','--mode',mode]
    jobs['tests']=['-m','pytest','-sv']
    with ThreadPoolExecutor(4) as pool:
        pending=[pool.submit(execute,k,v) for k,v in jobs.items()]
        for job in pending:
            job.result()
    rows=[]
    with open('configs/video_events.csv') as f:
        for r in csv.DictReader(f):
            rows.append(metrics(Path('runs/video-baseline-moving')/Path(r['file']).stem,r))
    table('v1-model-new-tracker.csv',rows)
    root=Path('runs/events-candidate-off-video_events')
    with (root/'metrics.csv').open() as f:
        results=list(csv.DictReader(f))
    failed=max(results,key=lambda r:(int(r['missed']),int(r['duplicate']),int(r['fp']),float(r['first_delay'] or 0)))
    path=next(Path('data/raw/videos/firesense').rglob(failed['file']))
    print('review clip',failed,flush=True)
    replay(path,'runs/review-clip','moving','candidate',rate=5)


def timing():
    q=json.loads(Path('logs/quant-choice.json').read_text())['model']
    for model in ('candidate',q):
        execute('bench-'+model,['benchmark.py','--model',model])
        for mode,scan in [('moving','off'),('moving','low'),('moving','high'),('stopped','off')]:
            execute(f'bench-{model}-{mode}-{scan}',['benchmark.py','--model',model,'--full',mode,'--scan',scan])
    for scan in ('off','low','high'):
        execute('pressure-'+scan,['demo.py','--model','candidate','--mode','moving','--input','samples/demo.mp4','--out','runs/pressure-'+scan,'--scan',scan,'--no-video','--speed','12'])


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('steps',nargs='+',choices=['videos','timing'])
    for step in p.parse_args().steps:
        globals()[step]()
