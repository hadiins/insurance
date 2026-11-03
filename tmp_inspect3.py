import json
f=r"C:\Users\Administrator\.cline\data\sessions\session_1792218790709_at5r8\session_1792218790709_at5r8.messages.json"
d=json.load(open(f,encoding="utf-8"))
msgs=d["messages"]
def text(m):
    c=m.get("content")
    if isinstance(c,str): return c
    out=[]
    for p in c:
        if not isinstance(p,dict): continue
        if p.get("type")=="text": out.append(p.get("text",""))
        elif p.get("type")=="tool_result":
            cc=p.get("content")
            if isinstance(cc,str): out.append("[tr] "+cc)
            elif isinstance(cc,list):
                for q in cc:
                    if isinstance(q,dict) and q.get("type")=="text": out.append("[tr] "+q.get("text",""))
    return "\n".join(out)
idxs=[]
for i,m in enumerate(msgs):
    t=text(m)
    if len(t)>800: idxs.append((i,m.get("role"),len(t)))
print(len(idxs))
for x in idxs[-25:]: print(x)
