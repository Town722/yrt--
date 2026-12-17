from pipeline import execute

for model in ("baseline","distill","distill-int8"):
    execute("cpu-"+model,["benchmark.py","--device","cpu","--model",model])
