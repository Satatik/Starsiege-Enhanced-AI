"""Exercise packaged installer on an isolated game copy; never launch the game."""
import hashlib
import argparse
import json
from pathlib import Path
import subprocess
import time
import zipfile

ROOT=Path(__file__).resolve().parents[1]
RELEASE=ROOT/'dist'
SETUP=RELEASE/'Starsiege-Enhanced-AI-Alpha-3-Setup.exe'
parser=argparse.ArgumentParser(description=__doc__)
parser.add_argument('--setup',type=Path,default=SETUP)
parser.add_argument('--report',type=Path,default=ROOT/'.build/public-release-validation.json')
parser.add_argument('--game',type=Path,default=Path(r'C:\Dynamix\Starsiege'))
args=parser.parse_args()
SETUP=args.setup.resolve()
SOURCE=args.game.resolve(strict=True)
DEST=ROOT/'.build'/('public alpha install fixture '+str(int(time.time())))
def sha(p):
    h=hashlib.sha256()
    with p.open('rb') as f:
        for b in iter(lambda:f.read(1024*1024),b''):h.update(b)
    return h.hexdigest()
def snapshot(folder):return {str(p.relative_to(folder)):sha(p) for p in folder.rglob('*') if p.is_file() and p.suffix.lower()!='.tmp'}
checks=[]
def check(ok,name):
    if not ok:raise AssertionError(name)
    checks.append(name);print('PASS',name,flush=True)
def run(*args,ok=True):
    p=subprocess.run([str(SETUP),*map(str,args)],capture_output=True,text=True,timeout=180)
    check((p.returncode==0)==ok,' '.join(map(str,args[:1]))+(' accepted' if ok else ' refused'))
    return p
before=snapshot(SOURCE)
run('--self-test')
run('--install-options',SOURCE,DEST,'true','true','true')
receipt=json.loads((DEST/'SEAI/installed.json').read_text(encoding='utf-8-sig'))
check(receipt['Installed'] and receipt['Version']=='0.10.0-alpha.3','complete installation receipt')
check(all((DEST/name).is_dir() for name in ('Temp','Recordings','savedGames')),'legacy runtime directories exist in a fresh installation')
check(not list((DEST/'Temp').iterdir()) and not list((DEST/'Recordings').iterdir()),'source temporary files and personal recordings are not imported')
run('--verify',DEST)
repair=DEST/'Campaign/Human/seai_restore_predator.cs'
check(sha(repair)==sha(ROOT/'mod/seai_restore_predator.cs'),'verified manual HA5 repair installed')
check(not any('seai_restore_predator' in p.read_text(encoding='latin1').lower() for p in (DEST/'Campaign/Human').glob('*.cs') if p!=repair),'repair never runs automatically')
check(sha(DEST/'Starsiege_SensorAI.exe')=='0f5c8604a9ef4777fc8aaa3bb6c14e4c186371d15098c8e3716a6514a969f45f','exact tested native executable reconstructed')
check(all(sha(DEST/'savedGames'/p.relative_to(SOURCE/'savedGames'))==sha(p) for p in (SOURCE/'savedGames').rglob('*') if p.is_file()),'imported saves byte-identical')
check('bindAction(keyboard, make, u,' in (DEST/'Keymaps/keyboard_mouse.cs').read_text(),'optional laptop controls installed')
check(sha(DEST/'dinput.dll')==sha(SOURCE/'dinput.dll'),'optional graphics preset preserves bundled compatibility wrapper')
import re
for key in ('SIM_FS_WIDTH','SIM_FS_HEIGHT'):
    pattern=r'\$pref::GWC::'+key+r'\s*=\s*"([^"]+)"'
    check(re.search(pattern,(DEST/'defaultPrefs.cs').read_text())[1]==re.search(pattern,(SOURCE/'defaultPrefs.cs').read_text())[1],'optional graphics preset preserves '+key)
check('$pref::GWC::SIM_FS_DEVICE = "OpenGL";' in (DEST/'defaultPrefs.cs').read_text(),'optional OpenGL preset installed')
run('--install',SOURCE,DEST,ok=False)
check(json.loads((DEST/'SEAI/installed.json').read_text())==receipt,'existing installation refusal causes no mutation')
run('--install',SOURCE,SOURCE/'nested-alpha-refusal',ok=False)
check(not (SOURCE/'nested-alpha-refusal').exists(),'nested destination never created')
run('--install',DEST,DEST.parent/'modded-source-refusal',ok=False)
check(not (DEST.parent/'modded-source-refusal').exists(),'modded source never copied')
observer=DEST/'SEAI/tools/EngagementObserver.exe'
p=subprocess.run([str(observer),'--prepare-mailboxes'],capture_output=True,text=True,timeout=60)
check(p.returncode==0 and len(list(DEST.glob('seai-engagement-ring-*.cs')))==32,'public sensor paths and mailbox preparation work outside developer layout')
check(all(p.stat().st_size==16384 for p in DEST.glob('seai-engagement-ring-*.cs')),'all mailbox sizes correct')
tamper=DEST/'Campaign/Human/seai_shields.cs';saved=tamper.read_bytes();tamper.write_bytes(saved+b'\r\n// fixture modification\r\n')
run('--verify',DEST,ok=False);tamper.write_bytes(saved)
saved_game=DEST/'savedGames/alpha-preservation-fixture.sav';saved_game.parent.mkdir(exist_ok=True);saved_game.write_bytes(b'preserve alpha player save')
log=DEST/'seai-engagement-fixture.jsonl';log.write_text('{"test":"preserve local logs"}')
unrelated=DEST/'keep-user-file.txt';unrelated.write_text('preserve unrelated content')
module=DEST/'Campaign/Human/seai_lane.cs';module.write_bytes(module.read_bytes()+b'\r\n// user change\r\n');modified=sha(module)
run('--uninstall',DEST)
check(not repair.exists(),'uninstall removes unmodified repair')
check(not json.loads((DEST/'SEAI/installed.json').read_text())['Installed'],'uninstalled state recorded')
for item in receipt['Files']:
    p=DEST/item['Path']
    if item['Backup']:check(sha(p)==item['Before'],'restored '+item['Path'])
check(saved_game.read_bytes()==b'preserve alpha player save' and log.exists() and unrelated.exists(),'saves logs and unrelated files preserved')
check(sha(module)==modified and 'seai_lane.cs' in (DEST/'SEAI/UNINSTALL-REPORT.txt').read_text(),'user-modified module preserved and reported')
check(not (DEST/'Starsiege_SensorAI.exe').exists() and not list(DEST.glob('seai-engagement-ring-*.cs')),'native AI executable and generated mailboxes removed')
run('--verify',DEST,ok=False)
check(snapshot(SOURCE)==before,'original installation and all saves unchanged byte-for-byte')
with zipfile.ZipFile(RELEASE/'Starsiege-Enhanced-AI-Alpha-3.zip') as z:
    check('README.txt' in z.namelist() and 'Starsiege-Enhanced-AI-Alpha-3-Setup.exe' in z.namelist(),'share ZIP contains installer and README')
    check(not any(n.lower().endswith(('.vol','.sav','.mis','.dll')) for n in z.namelist()),'no base game assets or personal saves in share archive')
report=dict(status='passed',checks=checks,fixture=str(DEST),game_launched=False,live_memory_accessed=False,installer_sha256=sha(SETUP),zip_sha256=sha(RELEASE/'Starsiege-Enhanced-AI-Alpha-3.zip'))
args.report.write_text(json.dumps(report,indent=2)+'\n')
print('PASSED',len(checks),'release integration checks; original game unchanged; no game launched.',flush=True)
