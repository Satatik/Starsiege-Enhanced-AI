"""Build the separate squad engagement-consent executable offline.

Default builds only; --install is explicit. Never starts or attaches to a game.
The established missile source/policy and original executable remain unchanged.
"""
from pathlib import Path
import argparse
import json
import os
import re
import struct
import subprocess
import build_missile_gate as missile
from validate_pe_image import validate

PROJECT = missile.PROJECT
BUILD = missile.WORKSPACE / 'work/starsiege-ai/engagement-build'
NAME = 'Starsiege_SensorAI.exe'
DESTINATION = missile.LAB / NAME
INSTALL_MANIFEST = PROJECT / 'docs/engagement-gate-install.json'
COMPILER_DIR = missile.COMPILER_DIR
PAYLOAD_BASE = missile.PAYLOAD_BASE
pe32, va_offset, atomic_write = missile.pe32, missile.va_offset, missile.atomic_write
POSITION_PATCH_VA = 0x42cf60
POSITION_EXPECTED = bytes.fromhex('8b88e4000000')
AIM_PATCH_VA = 0x47dae0
AIM_EXPECTED = bytes.fromhex('e8fbf00100')
SOURCE_NAMES = ('engagement_gate.cpp', 'missile_gate.cpp', 'missile_policy.h',
                'position_gate.h', 'position_ranges.generated.h', 'precision_aim.h',
                'build_engagement_gate.py', 'build_missile_gate.py',
                'test_engagement_gate_native.cpp', 'test_precision_native.h', 'test_engagement_native.py')

# The imported installer retains its original hash, path and running-game guards.
# These bindings belong only to this dedicated builder process.
missile.BUILD = BUILD
missile.NAME = NAME
missile.DESTINATION = DESTINATION
missile.INSTALL_MANIFEST = INSTALL_MANIFEST

def current_source_hashes():
    paths = tuple(PROJECT/'tools'/name for name in SOURCE_NAMES) + (PROJECT/'mod/seai_ranges.cs',)
    return {p.name: missile.sha256(p.read_bytes()) for p in paths}

def validated_install(original, source_hashes):
    """Reuse only an installed, byte-verified artifact that already passed tests.

    Failed scratch rebuilds cannot replace its successful installation receipt.
    This reads files only: no compiler, fixture process or game is executed.
    """
    if not INSTALL_MANIFEST.exists() or not DESTINATION.exists():
        return None
    manifest = json.loads(INSTALL_MANIFEST.read_text())
    if (Path(manifest.get('installed_path', '')).resolve() != DESTINATION.resolve()
            or manifest.get('original_sha256') != missile.sha256(original)):
        raise ValueError('Installed sensor build identity mismatch')
    image = DESTINATION.read_bytes()
    missile.verify_image(image, manifest)
    if missile.recover_original(image, manifest) != original:
        raise ValueError('Installed sensor build original-byte verification failed')
    if manifest.get('source_sha256') != source_hashes:
        return None
    validation = manifest.get('native_synthetic_validation', {})
    if (manifest.get('build_kind') != 'engagement-consent-positioning-with-established-missile-gate'
            or validation.get('carrier_sha256') != manifest['output_sha256']
            or validation.get('checks_passed', 0) < 110
            or manifest.get('precision_aim', {}).get('version') != 1
            or validation.get('original_game_code_executed') is not False
            or validation.get('game_process_accessed') is not False
            or manifest.get('windows_image_validation', {}).get('accepted') is not True):
        return None
    return manifest

def generate_position_ranges():
    source = (PROJECT/'mod/seai_ranges.cs').read_text()
    ranges = {}
    for kind, ident, value in re.findall(r'\$SEAIRange::(maximum|minimum)\[(\d+)\]\s*=\s*([-\d.]+);', source):
        ranges.setdefault(int(ident), {})[kind] = float(value)
    lines = ['// Generated from mod/seai_ranges.cs; do not edit independently.',
             'static int SEAI_PositionRange(U32 id,float* minimum,float* maximum) {', '    switch(id) {']
    for ident, values in sorted(ranges.items()):
        if values.get('maximum', 0) > 0 and 'minimum' in values:
            lines.append(f'    case {ident}: *minimum={values["minimum"]:.6f}f; *maximum={values["maximum"]:.6f}f; return 1;')
    lines += ['    default: return 0;', '    }', '}', '']
    atomic_write(PROJECT/'tools/position_ranges.generated.h', '\n'.join(lines).encode())

def compile_payload(build=BUILD):
    build.mkdir(parents=True, exist_ok=True)
    source = PROJECT / 'tools/engagement_gate.cpp'
    if not source.is_file():
        raise ValueError('Missing engagement_gate.cpp')
    obj, exe, map_path = build/'engagement_gate.obj', build/'engagement_gate_payload.exe', build/'engagement_gate.map'
    env = os.environ.copy()
    env['PATH'] = str(COMPILER_DIR) + os.pathsep + env.get('PATH', '')
    subprocess.run([str(COMPILER_DIR/'cl.exe'), '/nologo', '/c', '/O2', '/GS-', '/GR-', '/EHs-c-',
        '/arch:IA32', '/Zl', '/W4', '/WX', '/Fo'+str(obj), str(source)], check=True, cwd=build, env=env)
    subprocess.run([str(COMPILER_DIR/'link.exe'), '/nologo', '/NODEFAULTLIB', '/ENTRY:gate_hook',
        '/SUBSYSTEM:CONSOLE', '/MACHINE:X86', '/FIXED', '/DYNAMICBASE:NO', '/NXCOMPAT:NO',
        '/SAFESEH:NO', '/INCREMENTAL:NO', '/OPT:REF', '/OPT:NOICF', '/MANIFEST:NO', '/DEBUG:NONE',
        '/INCLUDE:_position_hook', '/INCLUDE:_aim_hook',
        '/BASE:'+hex(PAYLOAD_BASE), '/MERGE:.rdata=.text', '/MERGE:.data=.text', '/SECTION:.text,ERW',
        '/OUT:'+str(exe), '/MAP:'+str(map_path), str(obj)], check=True, cwd=build, env=env)
    symbols = {}
    for line in map_path.read_text().splitlines():
        match = re.match(r'\s+[0-9A-Fa-f]{4}:[0-9A-Fa-f]{8}\s+(\S+)\s+([0-9A-Fa-f]{8})\s', line)
        if match:
            symbols[match[1]] = int(match[2], 16)
    # Normalize metadata timestamps so an unchanged user-launcher rebuild is
    # byte-identical to the artifact validated by the offline native harness.
    data = bytearray(exe.read_bytes())
    pe = pe32(data)
    struct.pack_into('<I', data, pe['coff'] + 4, 0)
    debug_rva, debug_size = pe['directories'][6]
    if debug_rva and debug_size:
        if debug_size % 28 or debug_size > 28 * 16:
            raise ValueError('Unexpected payload debug-directory layout')
        at = va_offset(pe, pe['image_base'] + debug_rva)
        for delta in range(0, debug_size, 28):
            if struct.unpack_from('<I', data, at + delta + 12)[0] != 13:
                raise ValueError('Unexpected payload debug type')
            struct.pack_into('<I', data, at + delta + 4, 0)
    atomic_write(exe, data)
    return bytes(data), symbols

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--install', action='store_true')
    parser.add_argument('--ensure-installed', action='store_true',
                        help='reuse a matching validated install; otherwise build, test and install')
    args = parser.parse_args()
    if args.install and args.ensure_installed:
        parser.error('Choose --install or --ensure-installed')
    original = missile.SOURCE.read_bytes()
    if missile.sha256(original) != missile.EXPECTED_SHA256:
        raise ValueError('Unknown original executable SHA-256; refusing build')
    if not (PROJECT/'tools/position_ranges.generated.h').exists():
        generate_position_ranges()
    source_hashes = current_source_hashes()
    if args.ensure_installed:
        installed = validated_install(original, source_hashes)
        if installed is not None:
            print('Using verified installed sensor build: executable and all native source hashes match; native checks previously passed.')
            return
    generate_position_ranges()
    source_hashes = current_source_hashes()
    payload, symbols = compile_payload()
    if source_hashes != current_source_hashes():
        raise ValueError('Gate source changed during compilation; refusing inconsistent package')
    image, manifest = missile.patch_image(original, payload)
    image = bytearray(image)
    position_at = va_offset(pe32(original), POSITION_PATCH_VA)
    if image[position_at:position_at+6] != POSITION_EXPECTED or '_position_hook' not in symbols:
        raise ValueError('Position dispatcher bytes or payload hook did not match')
    position_jump = b'\xe9' + struct.pack('<i', symbols['_position_hook'] - (POSITION_PATCH_VA + 5)) + b'\x90'
    manifest['edits'].append(dict(offset=position_at,before_hex=POSITION_EXPECTED.hex(),after_hex=position_jump.hex()))
    image[position_at:position_at+6] = position_jump
    aim_at = va_offset(pe32(original), AIM_PATCH_VA)
    if image[aim_at:aim_at+5] != AIM_EXPECTED or '_aim_hook' not in symbols:
        raise ValueError('AI aim call bytes or payload hook did not match')
    aim_call = b'\xe8' + struct.pack('<i', symbols['_aim_hook'] - (AIM_PATCH_VA + 5))
    manifest['edits'].append(dict(offset=aim_at,before_hex=AIM_EXPECTED.hex(),after_hex=aim_call.hex()))
    image[aim_at:aim_at+5] = aim_call
    manifest['precision_aim'] = dict(version=1,patch_va=AIM_PATCH_VA,hook_va=symbols['_aim_hook'],
        native_solver_va=0x49cbe0,stats_va=symbols['_g_seai_aim'],stats_size=104,
        scope='canonical recruited SquadMate1..3 in SEAIMissileScope',
        weak_parts='guns only; surviving damaged external body parts',gameplay_verified=False)
    image = bytes(image)
    manifest['output_sha256'] = missile.sha256(image)
    manifest['position_hook'] = dict(patch_va=POSITION_PATCH_VA,hook_va=symbols['_position_hook'],
        original_resume_va=0x42cf66,native_snipe_va=0x42d0c8,native_strategy_setter_va=0x4287b4)
    missile.verify_image(image,manifest)
    if missile.recover_original(image,manifest)!=original:
        raise ValueError('Position patch original-byte round-trip failed')
    manifest['symbols'] = symbols
    manifest['payload_metadata_timestamps_normalized'] = True
    manifest['source_sha256'] = source_hashes
    manifest['build_kind'] = 'engagement-consent-positioning-with-established-missile-gate'
    if '_g_seai_engagement' not in symbols or '_gate_hook' not in symbols:
        raise ValueError('Consent entry point or telemetry symbol is missing')
    section = manifest['new_section']
    if not section['va'] <= symbols['_g_seai_engagement'] <= section['va'] + section['virtual_size'] - 32:
        raise ValueError('Consent telemetry lies outside the added section')
    if not section['va'] <= symbols['_g_seai_position'] <= section['va'] + section['virtual_size'] - 128:
        raise ValueError('Position telemetry lies outside the added section')
    atomic_write(BUILD/NAME, image)
    validation = validate(BUILD/NAME)
    if not validation['accepted']:
        raise ValueError('Windows rejected the packaged PE image: ' + str(validation))
    manifest['windows_image_validation'] = validation
    atomic_write(BUILD/'engagement-gate-build.json', (json.dumps(manifest, indent=2)+'\n').encode())
    # Validate the exact added payload, never the original executable code.
    from test_engagement_native import run as run_native_checks
    manifest['native_synthetic_validation'] = run_native_checks(BUILD)
    atomic_write(BUILD/'engagement-gate-build.json', (json.dumps(manifest, indent=2)+'\n').encode())
    installing = args.install or args.ensure_installed
    if installing:
        missile.install(image, manifest)
    print(json.dumps(dict(status='installed' if installing else 'built-only', output=str(DESTINATION if installing else BUILD/NAME),
        output_sha256=manifest['output_sha256'], hook_va=hex(manifest['hook_va']),
        engagement_stats_va=hex(symbols['_g_seai_engagement']), game_executed=False), indent=2))

if __name__ == '__main__':
    main()
