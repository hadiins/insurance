import json,io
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
with io.open("plan_msgs.txt","w",encoding="utf-8") as fh:
    for i in range(1420,1520):
        if i>=len(msgs): break
        m=msgs[i]
        t=text(m)
        if not t.strip(): continue
        fh.write("\n\n########## MSG %d role=%s ##########\n"%(i,m.get("role")))
        fh.write(t)
print("ok")
