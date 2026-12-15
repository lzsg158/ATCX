"""Build a static ATCX place-name roster using an offline, hash-pinned 2025.txt."""
from pathlib import Path
import argparse, csv, hashlib, collections, io

SOURCE='https://raw.githubusercontent.com/yescallop/areacodes/325ae56384fd00cb7debd1889e6118449d11e66b/data/2025.txt'
SHA='73520f533c8e3f1aadb3bb55166656a491fb1e7703b2e2172e5694ec8845bab0'
TW_CITIES=('台北市','新北市','桃园市','台中市','台南市','高雄市','基隆市','新竹市','嘉义市')
TW_LOCAL=('新竹县竹北市','苗栗县苗栗市','苗栗县头份市','彰化县彰化市','彰化县员林市','南投县南投市','云林县斗六市','嘉义县太保市','嘉义县朴子市','屏东县屏东市','宜兰县宜兰市','花莲县花莲市','台东县台东市','澎湖县马公市')

def build(src):
    if hashlib.sha256(src).hexdigest()!=SHA:
        raise ValueError("Unexpected source. Download exactly: "+SOURCE)
    lookup=dict(line.split() for line in src.decode('utf8').splitlines() if line)
    rows=[]
    for key,name in sorted(lookup.items()):
        if not name.endswith('市'):
            continue
        province=lookup[key[:2]+'0000']
        level='直辖市' if key.endswith('0000') else '地级市' if key.endswith('00') else '县级市'
        parent=lookup.get(key[:4]+'00',province) if level=='县级市' else province
        rows.append(('CN-'+key,'CN',province,name,level,parent))
    # Internal ATCX identifier, not a claim about official administrative code.
    rows.append(('CN-659013','CN','新疆维吾尔自治区','草湖市','县级市','新疆维吾尔自治区'))
    for region,k,name in [('HK','810000','香港'),('MO','820000','澳门')]:
        rows.append((region+'-'+k,region,lookup[k],name,'特别行政区',lookup[k]))
    for n,city in enumerate(TW_CITIES,1):
        rows.append((f'TW-{n:03d}','TW','台湾省',city,'直辖市' if n<=6 else '市','台湾省'))
    for n,location in enumerate(TW_LOCAL,10):
        county,city=location.split('县')
        rows.append((f'TW-{n:03d}','TW','台湾省',city,'县辖市',county+'县'))
    counts=collections.Counter((r[1],r[4]) for r in rows)
    if counts!={('CN','直辖市'):4,('CN','地级市'):293,('CN','县级市'):398,('TW','直辖市'):6,('TW','市'):3,('TW','县辖市'):14,('HK','特别行政区'):1,('MO','特别行政区'):1}:
        raise ValueError(counts)
    if len({r[0] for r in rows})!=720 or len({(r[1],r[2],r[3]) for r in rows})!=720 or len({r[2] for r in rows})!=34:
        raise ValueError('Unexpected place-name distribution or duplicate ID')
    s=io.StringIO()
    w=csv.writer(s,lineterminator='\n')
    w.writerow(('city_id','region','province','city','level','parent'))
    w.writerows(rows)
    return s.getvalue().encode('utf8')

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__,epilog='Source: '+SOURCE)
    parser.add_argument('source',type=Path)
    parser.add_argument('output',type=Path)
    parser.add_argument('--verify',action='store_true',help='Never write; require exact output match')
    args=parser.parse_args()
    data=build(args.source.read_bytes())
    if args.verify:
        if data!=args.output.read_bytes(): raise SystemExit('Mismatch')
    else:
        args.output.write_bytes(data)
    print('720 rows, '+hashlib.sha256(data).hexdigest())
