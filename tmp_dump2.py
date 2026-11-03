import json,io,re
f=r"C:\Users\Administrator\.cline\data\sessions\session_1792218790709_at5r8\session_1792218790709_at5r8.messages.json"
d=json.load(open(f,encoding="utf-8"))
msgs=d["messages"]
def parts(m):
    c=m.get("content")
    res=[]
    if isinstance(c,str): res.append(("text",c))
    elif isinstance(c,list):
        for p in c:
            if not isinstance(p,dict): continue
            t=p.get("type")
            if t=="text": res.append(("text",p.get("text","")))
            elif t=="tool_result": res.append(("tool_result",""))
    return res
with io.open("user_msgs.txt","w",encoding="utf-8") as fh:
    for i,m in enumerate(msgs):
        if m.get("role")!="user": continue
        txts=[t for k,t in parts(m) if k=="text" and t.strip()]
        if not txts: continue
        body="\n".join(txts)
        fh.write("\n\n########## USER MSG %d ts=%s len=%d ##########\n"%(i,m.get("ts"),len(body)))
        fh.write(body)
print("done")
