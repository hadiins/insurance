import json
f=r"C:\Users\Administrator\.cline\data\sessions\session_1792218790709_at5r8\session_1792218790709_at5r8.messages.json"
d=json.load(open(f,encoding="utf-8"))
msgs=d["messages"]
def text(m):
    c=m.get("content")
    if isinstance(c,str): return c
    out=[]
    for p in c:
        if isinstance(p,dict):
            if p.get("type")=="text": out.append(p.get("text",""))
            elif p.get("type")=="tool_result":
                cc=p.get("content")
                if isinstance(cc,str): out.append("[tr] "+cc[:200])
                elif isinstance(cc,list):
                    for q in cc:
                        if isinstance(q,dict) and q.get("type")=="text": out.append("[tr] "+q.get("text","")[:200])
            elif p.get("type")=="tool_use": out.append("[tool_use] "+str(p.get("name"))+" "+str(p.get("input"))[:150])
    return "\n".join(out)
for i,m in enumerate(msgs[-14:], start=len(msgs)-14):
    t=text(m)
    print("="*30, i, m.get("role"), m.get("ts"), "len", len(t))
    print(t[:2500])
