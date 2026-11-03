import json
f=r"C:\Users\Administrator\.cline\data\sessions\session_1792218790709_at5r8\session_1792218790709_at5r8.compaction.json"
d=json.load(open(f,encoding="utf-8"))
msgs=d["messages"]
print("count",len(msgs))
for i,m in enumerate(msgs):
    c=m.get("content")
    txt=""
    if isinstance(c,str): txt=c
    else:
        for p in c:
            if p.get("type")=="text": txt+=p.get("text","")
    print(i, m.get("role"), m.get("metadata",{}).get("kind"), "len", len(txt))
