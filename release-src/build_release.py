"""Build the public, self-contained installer. Never launch or inspect a game process."""
import argparse
import base64
import difflib
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

PROJECT = Path(__file__).resolve().parents[1]
OUT = PROJECT / 'dist'
BUILD = PROJECT / '.build'
CSC = Path(r'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe')
VERSION = '0.10.0-alpha.3'

def digest(data): return hashlib.sha256(data).hexdigest()
def filehash(path): return digest(path.read_bytes())
def run(args): subprocess.run([str(a) for a in args], check=True)

def delta(source, target, before, after, binary=False):
    segments=[]
    def literal(data):
        if data: segments.append({'Data': base64.b64encode(data).decode()})
    if binary:
        i=0
        while i < min(len(before),len(after)):
            same=before[i]==after[i]; start=i; i+=1
            while i<min(len(before),len(after)) and (before[i]==after[i])==same: i+=1
            if same: segments.append({'Offset':start,'Count':i-start})
            else: literal(after[start:i])
        literal(after[i:])
    else:
        a,b=before.splitlines(keepends=True),after.splitlines(keepends=True)
        offsets=[0]
        for line in a: offsets.append(offsets[-1]+len(line))
        for tag,i,j,k,l in difflib.SequenceMatcher(None,a,b,autojunk=False).get_opcodes():
            if tag=='equal': segments.append({'Offset':offsets[i],'Count':offsets[j]-offsets[i]})
            else: literal(b''.join(b[k:l]))
    check=b''.join(base64.b64decode(s['Data']) if 'Data' in s else before[s['Offset']:s['Offset']+s['Count']] for s in segments)
    assert check==after
    return dict(Source=source,Target=target,Before=digest(before),After=digest(after),Size=len(after),Segments=segments)

def main():
    BUILD.mkdir(parents=True,exist_ok=True); OUT.mkdir(parents=True,exist_ok=True)
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game',type=Path,default=Path(r'C:\Dynamix\Starsiege'))
    source=parser.parse_args().game.resolve(strict=True)
    if not __debug__:
        raise RuntimeError('Run without Python optimization so validation is active')
    sys.path.insert(0,str(PROJECT/'tools'))
    import prepare_campaign_probe as ha3
    import prepare_ha4 as ha4
    import prepare_human_campaign as human
    from extract_vol import parse_pvol
    requirements=json.loads((PROJECT/'config/base-hashes.json').read_text())
    for name,expected in requirements.items():
        if filehash(source/name)!=expected:
            raise ValueError('Unsupported base file: '+name)
    ha3.LAB.mkdir(parents=True,exist_ok=True)
    ha3.STDLIB.parent.mkdir(parents=True,exist_ok=True)
    archive=(source/'Scripts/scripts.vol').read_bytes()
    entry=next(e for e in parse_pvol(archive) if e['name'].lower()=='missionstdlib.cs')
    stock=archive[entry['data_offset']:entry['data_offset']+entry['size']]
    if digest(stock)!=ha3.STD_HASH: raise ValueError('Unexpected mission library')
    ha3.STDLIB.write_bytes(stock)
    shutil.copyfile(source/'Starsiege_1004.exe',ha3.LAB/'Starsiege_1004.exe')
    run([sys.executable,PROJECT/'tools/build_engagement_gate.py'])
    gate=BUILD/'work/starsiege-ai/engagement-build'
    native=json.loads((gate/'engagement-gate-build.json').read_text())
    if native['native_synthetic_validation']['checks_passed']<110:
        raise ValueError('Native regression suite incomplete')
    image=(gate/'Starsiege_SensorAI.exe').read_bytes()
    if digest(image)!=native['output_sha256']: raise ValueError('Native build mismatch')
    patches=[delta('Starsiege_1004.exe','Starsiege_SensorAI.exe',(source/'Starsiege_1004.exe').read_bytes(),image,True)]
    catalog=json.loads(human.CATALOG.read_text())
    for entry in catalog:
        code=entry['code']
        relative='Campaign/Human/'+code+'.cs'
        original=(source/relative).read_bytes()
        if code=='ha3': output=ha3.prepare(original)
        elif code=='ha4': output=ha4.prepare(original)
        else: output=human.prepare(code,original)[0]
        patches.append(delta(relative,relative,original,output))
    modules={**ha3.modules('enhanced'),**ha4.modules('enhanced'),**human.modules()}
    modules['seai_restore_predator.cs']=(PROJECT/'mod/seai_restore_predator.cs').read_bytes()
    files={'Campaign/Human/'+name:data for name,data in modules.items()}
    observer=BUILD/'EngagementObserver.exe'
    sources=['MissileObserver.cs','EngagementSensor.cs','SurvivalHealth.cs','ShieldCapacitor.cs','EngagementObserver.cs']
    run([CSC,'/nologo','/target:exe','/platform:x86','/optimize+','/warnaserror+','/define:PUBLIC_RELEASE','/main:EngagementProgram',
         '/reference:System.Web.Extensions.dll','/out:'+str(observer),*[PROJECT/'tools'/s for s in sources]])
    run([observer,'--self-test'])
    files['SEAI/tools/EngagementObserver.exe']=observer.read_bytes()
    files['SEAI/README.txt']=(PROJECT/'release-src/README.txt').read_bytes()
    files['SEAI/DEFAULT-CONFIG.json']=(PROJECT/'config/EnhancedAI.json').read_bytes()
    manifest={k:native[k] for k in ['schema','original_sha256','output_sha256','image_base','symbols','new_section']}
    bundle=dict(Version=VERSION,Patches=patches,Files=[dict(Path=p,Hash=digest(b)) for p,b in sorted(files.items())],
                Requirements=[dict(Path=p,Hash=h) for p,h in sorted(requirements.items())])
    payload=BUILD/'payload.zip'
    with zipfile.ZipFile(payload,'w',zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        z.writestr('release.json',json.dumps(bundle,separators=(',',':')))
        z.writestr('native-manifest.json',json.dumps(manifest))
        for name,data in sorted(files.items()): z.writestr('files/'+name,data)
    installer=OUT/'Starsiege-Enhanced-AI-Alpha-3-Setup.exe'
    run([CSC,'/nologo','/target:winexe','/platform:x86','/optimize+','/warnaserror+','/main:Entry',
         '/reference:System.Web.Extensions.dll','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
         '/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll',
         '/resource:'+str(payload)+',payload.zip','/out:'+str(installer),
         *[PROJECT/'release-src'/s for s in ['InstallerCore.cs','InstallerUI.cs','InstallerTests.cs']]])
    run([installer,'--self-test'])
    shutil.copyfile(PROJECT/'release-src/README.txt',OUT/'README.txt')
    (OUT/'BUILD-INFO.json').write_text(json.dumps(dict(version=VERSION,base_executable_sha256=native['original_sha256'],
        patched_executable_sha256=native['output_sha256'],installer_sha256=filehash(installer),
        mission_count=18,module_count=len(modules),contains_base_game=False,game_launched=False),indent=2)+'\n')
    checksums=''.join(filehash(OUT/name)+'  '+name+'\n' for name in [installer.name,'README.txt','BUILD-INFO.json'])
    share=OUT/'Starsiege-Enhanced-AI-Alpha-3.zip'
    with zipfile.ZipFile(share,'w',zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for name in [installer.name,'README.txt','BUILD-INFO.json']: z.write(OUT/name,name)
        z.writestr('SHA256SUMS.txt',checksums)
    (OUT/'SHA256SUMS.txt').write_text(checksums+filehash(share)+'  '+share.name+'\n',encoding='ascii')
    print(json.dumps({'installer':str(installer),'share_zip':str(share),'size':share.stat().st_size,'sha256':filehash(share)}))

if __name__=='__main__': main()
