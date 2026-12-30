# Verification of CM-141: sent back (2026-12-30)

Code: Checkme.API `a28c7c3` (HEAD of `dev`). One finding; everything else checked holds.

## 1. Names of a deleted party can still be read in `checkme.db` after the `204` (blocking)

**What:** After `POST /api/internal/delete-documents` answered `204`, single names of the deleted lists and stores were still in
the database file. The gateway then notes the party as done, so nobody comes back for them.

| Load (random, half of the lists and stores deleted) | Runs with names left | Names left in such a run |
| --- | --- | --- |
| 24 lists, 12 stores, 500 batches of 1 to 12 ops on lists, 100 on stores | 6 of 12 | 1 or 2 |
| 6 lists, 4 stores, 60 batches on lists, 12 on stores | 2 of 16 | 1 (one of them cut off after 7 characters) |

**Where:** `Checkme.DAL.Sqlite/DocumentEraser.cs` relies on `PRAGMA secure_delete` (`SecureDelete.cs`) and on emptying the log. In
the two files looked into (seeds 1 and 4), no row of any table has such a name; the text is in the unallocated gap of pages still
in use, between the cell pointers and the cell contents (`items` twice, `sqlite_autoindex_store_placements_1` once). The
likely cause, not traced in SQLite's source: the setting overwrites deleted cells and freed pages, but not the old bytes in that
gap when SQLite moves cells between pages to balance them. The log was empty and all names were written by this version, so
this is not the exception for names from before CM-141.

**Why the tests pass:** `DocumentEraserTests` and `ContentsTests` have a few rows, or one list that is written alone, so
hardly any page is shared and rebuilt between a deleted list and one that stays.

**Reproduce:** start Checkme.API with an empty database, `Access__ApiKey=k` and `RateLimiting__PermitLimit=1000000`, then
`python3 residue.py http://127.0.0.1:PORT k /path/to/checkme.db SEED` with the script at the end. `RESIDUE` should be 0. The IDs
are random, so a seed does not always give the same result: try about ten.

**Required:** AC "a test finds no name and no picture of a deleted party in Checkme.API's database and folder"; api-v2.md,
"Internal calls": "their names are in the database's files no more"; accounts-v1.md, "What Checkme.API gets": "neither the
database file nor its log ... has it any more"; README, "Deleted is deleted".

**Towards a fix:** `VACUUM` on a copy of those two files removed every trace. So the deletion could end with a `VACUUM` before the
log is emptied (once for a party rather than for each call of 50; it locks out writers and needs free disk space meanwhile). Names
renamed or removed in lists that stay can leave traces the same way until then. Whatever is chosen needs a test with
many lists of two parties written in turns, repeated with several seeds, that fails on `a28c7c3`.

## Checked and fine

- `./scripts/check.sh`: exit 0 (Checkme.Gateway.Tests 825, Checkme.API.Tests 181, Checkme.DAL.Sqlite.Tests 51 among them).
- Read the tests for: deleting a party and an account, Checkme.API down at that time and a restart of the gateway, no key at first,
  a list being created meanwhile, the limit on pictures, 20 streams, closing what has no party, names, the internal calls not
  reachable through the gateway. Each asserts what the AC says, but for finding 1.
- A stack of its own (built from `a28c7c3`, Check-me `c2f6935`, InventoryService `18e4b0e`, accounts `test`), called by hand:
  staff sold (`201`) and got no price in the item or the sale, `403` for prices and documents; the owner saw price and turnover.
  22 streams: 20 times `200`, twice `429` with `Retry-After: 25`. Seven names with line breaks, tabs or direction marks: `400` for a party
  (new and renamed), a person and a document; Hebrew with an emoji: `200`. A guest used a list shared by link until its party was
  deleted, then `404`. 60 uploads of pictures during the deletion: 39 stored before it, 21 times `404`, no file left.
- `scripts/stack.sh smoke` on that stack: 121 passed, 24 skipped, **1 failed**: `deviceList.e2e.ts:175` ("a list of the device is copied
  to a household ..."), at line 241: after "Copy" the page went on showing the list without its new name for 15 s. The same test
  passed in an earlier run that a restart of the node's T3 server cut off, and 12 times out of 12 when repeated on the same build. The cause was not
  found, and nothing points to this task. Not a finding here; run the smoke test again with the fix.
- Contracts changed in the same commit; no secret, database file or build output in it; the phone's script changed, the phone not
  touched by this verification.

## residue.py

```python
# usage: residue.py API_URL KEY DBPATH SEED ; interleaved lists/stores of a "gone" and a "kept" party, then erase, then look for the gone names
import sys,json,uuid,random,urllib.request,os,re
base,key,db,seed=sys.argv[1:5]; R=random.Random(int(seed))
def call(m,p,b=None,h={},raw=None):
    d=raw if raw is not None else (json.dumps(b).encode() if b is not None else None)
    r=urllib.request.Request(base+p,d,{"Content-Type":"application/json",**h},method=m)
    try:
        with urllib.request.urlopen(r) as x: return x.status,x.read()
    except urllib.error.HTTPError as e: return e.code,e.read()
g=lambda:str(uuid.uuid4())
lists=[(g(),w) for w in ["GONE","KEPT"]*12]; stores=[(g(),w) for w in ["GONE","KEPT"]*6]
for l,w in lists: assert call("POST","/api/v2/lists",{"id":l})[0]==201
for s,w in stores: assert call("POST","/api/v2/stores",{"id":s,"name":w+"store"})[0]==201
items={l:[] for l,_ in lists}; n=0
def nm(w):
    global n; n+=1; return f"{w}{n:05d}"+"x"*R.choice([0,5,20,80,180])
for rnd in range(500):
    l,w=R.choice(lists); ops=[]
    for _ in range(R.randint(1,12)):
        k=R.random(); it=items[l]
        if k<.55 or not it: i=g(); it.append(i); ops.append({"opId":g(),"type":"add","itemId":i,"name":nm(w)})
        elif k<.8: ops.append({"opId":g(),"type":"rename","itemId":R.choice(it),"name":nm(w)})
        else: i=it.pop(R.randrange(len(it))); ops.append({"opId":g(),"type":"remove","itemId":i})
    s,b=call("POST",f"/api/v2/lists/{l}/ops",{"ops":ops}); assert s==200,(s,b)
    if rnd%5==0:
        s_,w=R.choice(stores); sec=g()
        st,b=call("POST",f"/api/v2/stores/{s_}/ops",{"ops":[{"opId":g(),"type":"addSection","sectionId":sec,"name":nm(w)[:40]}]+[{"opId":g(),"type":"place","sectionId":sec,"name":nm(w)} for _ in range(5)]}); assert st==200,(st,b)
def scan(w):
    c={}
    for f in (db,db+"-wal",db+"-shm"):
        if os.path.exists(f):
            d=open(f,"rb").read(); c[os.path.basename(f)]=(len(d),len(re.findall(w.encode()+rb"[0-9s]",d,re.I)))
    return c
print("before gone",scan("GONE"),"kept",scan("KEPT"))
ids=lambda x:[i for i,w in x if w=="GONE"]
s,b=call("POST","/api/internal/delete-documents",{"lists":ids(lists),"stores":ids(stores)},{"X-Api-Key":key}); print("erase",s)
print("after gone",scan("GONE"),"kept",scan("KEPT"))
d=open(db,"rb").read()
hits=[m.start() for m in re.finditer(rb"GONE[0-9s]",d,re.I)]
print("RESIDUE",len(hits),[ (h//4096+1,h%4096,d[h:h+14]) for h in hits[:8]])
```
