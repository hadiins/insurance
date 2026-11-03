import json,re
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
    return "\n".join(out)
for i,m in enumerate(msgs):
    t=text(m)
    if re.search(r"(?i)(approved plan|plan of|نقشه|برنامه اجرا|تأیید کرد|تصویب|approved the plan|here is the plan|the plan is)", t):
        print(i, m.get("role"), len(t))
