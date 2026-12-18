import multiprocessing as mp, os, time, csv, resource, math, statistics as st
now=time.monotonic_ns
def pin(*cores):
    os.sched_setaffinity(0,cores)
    assert os.sched_getaffinity(0)==set(cores)

def controller(cmd,reply,ready,ack):
    pin(2)
    v=x=0.
    last=0
    while ready.wait(.1):
        ready.clear()
        seq,task,target,limit,sent=cmd[:]
        if task==0: return
        valid=seq>last and task==1 and 0<=now()-sent<50000000 and 0<=limit<=1000
        last=max(seq,last)
        # 10 ms simulated step, braking envelope for a point target, mm/s
        goal=min(limit,math.sqrt(2*800*max(0,target-x))) if valid else 0
        v=max(v-8,min(goal,v+8)) if valid else 0
        x+=v*.01
        reply[:]=[seq,int(valid),round(x),int(v),now()]
        ack.set()
    raise TimeoutError('command timeout, simulation terminated')

def main():
    pin(1)
    c=mp.get_context('fork')
    cmd,reply=c.RawArray('q',5),c.RawArray('q',5)
    ready,ack=c.Event(),c.Event()
    worker=c.Process(target=controller,args=(cmd,reply,ready,ack))
    worker.start()
    rows=[]
    try:
        deadline=now()+50000000
        target=2000
        for i in range(1,1501):
            time.sleep(max(0,deadline-now())/1e9)
            start=now()
            stale=i==751
            cmd[:]=[i,1,target,600,start-(100000000 if stale else 0)]
            ready.set()
            if not ack.wait(.2): raise TimeoutError('ack')
            ack.clear()
            seq,ok,x,v,stamp=reply[:]
            end=now()
            rows.append([seq,start,stamp,end,(end-start)/1000,(start-deadline)/1000,target,x,v,ok])
            if seq!=i or ok!=int(not stale) or (stale and v): raise ValueError(rows[-1])
            if target-x<=5: target+=2000
            deadline=max(deadline+10000000,end)
    finally:
        cmd[1]=0
        ready.set()
        worker.join(1)
        with open('ipc.csv','x') as f:
            out=csv.writer(f)
            out.writerow('seq,start_ns,controller_ns,end_ns,rtt_us,late_us,target_mm,x_mm,v_mm_s,valid'.split(','))
            out.writerows(rows)
    assert worker.exitcode==0
    a=sorted(r[4] for r in rows)
    print('samples mean_us p99_us max_us over10ms',len(a),st.mean(a),a[math.ceil(.99*len(a))-1],max(a),sum(t>10000 for t in a))
    print(resource.getrusage(resource.RUSAGE_CHILDREN))

if __name__=='__main__': main()
