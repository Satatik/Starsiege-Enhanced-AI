"""Run only added-payload code against private synthetic memory; never run the game."""
from pathlib import Path
import argparse
import hashlib
import json
import subprocess

PROJECT = Path(__file__).resolve().parents[1]
DEFAULT_BUILD = PROJECT / ".build"/'work/starsiege-ai/engagement-build'
VCVARS = Path('C:/Program Files/Microsoft Visual Studio/2022/Community/VC/Auxiliary/Build/vcvars32.bat')

def run_fixture(command, report_path, *, attempts=8, runner=subprocess.run):
    """Retry only pre-test address collisions, always in a fresh process."""
    if attempts < 1:
        raise ValueError('At least one native fixture attempt is required')
    transcripts = []
    for attempt in range(1, attempts + 1):
        result = runner(command, capture_output=True, text=True)
        output = result.stdout + result.stderr
        transcripts.append(f'--- Native fixture attempt {attempt} ---\n' + output)
        report_path.write_text('\n'.join(transcripts))
        if result.returncode == 0:
            return result, attempt
        collision = (result.returncode == 77
                     and 'SEAI_FIXTURE_ADDRESS_CONFLICT' in result.stderr
                     and not any(line.startswith('PASS ') for line in result.stdout.splitlines()))
        if not collision:
            raise RuntimeError('Native synthetic fixtures failed: ' + output)
        if attempt < attempts:
            print(f'Native test address occupied; retrying in a fresh test process ({attempt + 1}/{attempts}).', flush=True)
    raise RuntimeError(f'Native fixture address remained occupied in {attempts} fresh test processes. '
                       'Validation did not run; installation stopped. Details: ' + str(report_path))

def run(build=DEFAULT_BUILD):
    build = Path(build).resolve()
    manifest = json.loads((build/'engagement-gate-build.json').read_text())
    image = build/'Starsiege_SensorAI.exe'
    if hashlib.sha256(image.read_bytes()).hexdigest() != manifest['output_sha256']:
        raise ValueError('Synthetic test carrier does not match its build manifest')
    source = PROJECT/'tools/test_engagement_gate_native.cpp'
    executable = build/'test_engagement_gate_native.exe'
    command = build/'compile_native_fixture.cmd'
    command.write_text(
        '@echo off\ncall "' + str(VCVARS) + '" >nul\nif errorlevel 1 exit /b 1\n'
        'cl.exe /nologo /O2 /MT /arch:IA32 /W4 /WX /EHsc /Fo"' + str(build/'test_engagement_gate_native.obj')
        + '" /Fe"' + str(executable) + '" "' + str(source)
        + '" /link /BASE:0x30000000 /FIXED:NO /DYNAMICBASE:NO /MACHINE:X86 /INCREMENTAL:NO\nexit /b %errorlevel%\n')
    subprocess.run(['cmd.exe','/d','/c',str(command)],check=True,cwd=build,capture_output=True,text=True)
    section, symbols = manifest['new_section'], manifest['symbols']
    numbers = [section['raw_offset'],section['raw_size'],section['va'],symbols['_gate_hook'],
        symbols['_g_seai_gate'],section['virtual_size'],symbols['_g_seai_engagement'],
        symbols['_position_hook'],symbols['_g_seai_position'],symbols['_aim_hook'],symbols['_g_seai_aim']]
    result, attempts = run_fixture([str(executable),str(image)]+[hex(x) for x in numbers],
                                   build/'native-fixture-results.txt')
    lines=result.stdout.splitlines()
    report={'checks_passed':sum(line.startswith('PASS ') for line in lines), 'fixture_process_attempts':attempts,
        'carrier_sha256':manifest['output_sha256'],'original_game_code_executed':False,
        'game_process_accessed':False,'report':str(build/'native-fixture-results.txt')}
    print(lines[-1])
    return report

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--build',type=Path,default=DEFAULT_BUILD)
    print(json.dumps(run(parser.parse_args().build),indent=2))
