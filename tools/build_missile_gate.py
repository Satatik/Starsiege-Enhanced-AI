"""Build a separate, hash-guarded Starsiege missile-gate executable offline.

Never launches a game. Default builds under work/starsiege-ai/missile-build;
--install additionally copies the managed result to Starsiege_MissileAI.exe.
The original Starsiege_1004.exe is read-only input and is never replaced.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile

PROJECT = Path(__file__).resolve().parents[1]
WORKSPACE = PROJECT / ".build"
LAB = WORKSPACE / 'work/starsiege-ai/dev-game'
SOURCE = LAB / 'Starsiege_1004.exe'
BUILD = WORKSPACE / 'work/starsiege-ai/missile-build'
DESTINATION = LAB / 'Starsiege_MissileAI.exe'
INSTALL_MANIFEST = PROJECT / 'docs/missile-gate-install.json'
EXPECTED_SHA256 = '59f6d94e38d3e8a98598bea2714aec06127aa253635613d1001dcd18a69b2e37'
COMPILER_DIR = Path('C:/Program Files/Microsoft Visual Studio/2022/Community/VC/Tools/MSVC/14.44.35207/bin/Hostx86/x86')
PATCH_VA = 0x47e2b6
EXPECTED_PATCH = bytes.fromhex('8b932c080000')
# MSVC requires a 64KiB-aligned payload image base; its first section is +0x1000.
# Extend the last original section's zero-filled virtual tail to meet this RVA.
# Windows rejects an unassigned virtual gap between PE sections (error 193).
NEW_RVA = 0x4c1000
NEW_VA = 0x8c1000
PAYLOAD_BASE = NEW_VA - 0x1000
NAME = 'Starsiege_MissileAI.exe'


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def align(value, alignment):
    if alignment <= 0 or alignment & (alignment - 1):
        raise ValueError('Invalid PE alignment')
    return (value + alignment - 1) & ~(alignment - 1)


def pe32(data):
    """Strict enough PE32 parser for the two known build inputs, no execution."""
    def check(offset, size):
        if offset < 0 or size < 0 or offset + size > len(data):
            raise ValueError('Truncated PE data')
    check(0, 64)
    if data[:2] != b'MZ':
        raise ValueError('Expected DOS/PE image')
    pe = struct.unpack_from('<I', data, 0x3c)[0]
    check(pe, 24)
    if data[pe:pe+4] != b'PE\0\0':
        raise ValueError('Expected PE signature')
    coff = pe + 4
    machine, count = struct.unpack_from('<HH', data, coff)
    optional_size = struct.unpack_from('<H', data, coff + 16)[0]
    optional = coff + 20
    check(optional, optional_size)
    if machine != 0x14c or optional_size != 224 or struct.unpack_from('<H', data, optional)[0] != 0x10b:
        raise ValueError('Expected x86 PE32 with standard optional header')
    image_base = struct.unpack_from('<I', data, optional + 28)[0]
    section_alignment, file_alignment = struct.unpack_from('<II', data, optional + 32)
    align(0, section_alignment)
    align(0, file_alignment)
    section_table = optional + optional_size
    check(section_table, count * 40)
    sections = []
    for index in range(count):
        at = section_table + index * 40
        name = data[at:at+8].rstrip(b'\0').decode('ascii')
        virtual_size, rva, raw_size, raw_offset = struct.unpack_from('<IIII', data, at + 8)
        if raw_size:
            check(raw_offset, raw_size)
        sections.append(dict(name=name, header_offset=at, virtual_size=virtual_size,
                             rva=rva, raw_size=raw_size, raw_offset=raw_offset,
                             characteristics=struct.unpack_from('<I', data, at + 36)[0]))
    if struct.unpack_from('<I', data, optional + 92)[0] != 16:
        raise ValueError('Unexpected PE data-directory count')
    directories = [struct.unpack_from('<II', data, optional + 96 + i * 8) for i in range(16)]
    return dict(coff=coff, optional=optional, section_table=section_table, sections=sections,
                image_base=image_base, section_alignment=section_alignment, file_alignment=file_alignment,
                entry_rva=struct.unpack_from('<I', data, optional + 16)[0],
                size_headers=struct.unpack_from('<I', data, optional + 60)[0], directories=directories)


def va_offset(pe, address):
    rva = address - pe['image_base']
    for section in pe['sections']:
        delta = rva - section['rva']
        if 0 <= delta < section['raw_size']:
            return section['raw_offset'] + delta
    raise ValueError('Address is not backed by PE file data')


def patch_image(original, payload):
    if sha256(original) != EXPECTED_SHA256:
        raise ValueError('Unknown original executable SHA-256; refusing patch')
    old, gate = pe32(original), pe32(payload)
    if old['image_base'] != 0x400000 or old['section_alignment'] != 0x1000 or old['file_alignment'] != 0x200:
        raise ValueError('Unexpected original PE layout')
    if old['directories'][4] != (0, 0):
        raise ValueError('Signed executable is not supported')
    computed_rva = align(max(s['rva'] + max(s['virtual_size'], s['raw_size']) for s in old['sections']), 0x10000) + 0x1000
    if computed_rva != NEW_RVA:
        raise ValueError('Unexpected appended-section RVA')
    if gate['image_base'] != PAYLOAD_BASE or len(gate['sections']) != 1:
        raise ValueError('Payload must have the exact fixed base and one merged section')
    section = gate['sections'][0]
    if section['name'] != '.text' or section['rva'] != 0x1000 or section['characteristics'] & 0xe0000020 != 0xe0000020:
        raise ValueError('Payload must contain one executable/readable/writable .text section')
    if any(directory != (0, 0) for index, directory in enumerate(gate['directories']) if index != 6):
        raise ValueError('Payload has imports, relocations, runtime metadata or other data directories')
    # MSVC emits a POGO symbol-layout debug record even with /DEBUG:NONE.
    # It is not runtime metadata and its directory is NOT registered in the game.
    debug_rva, debug_size = gate['directories'][6]
    if debug_rva or debug_size:
        if not debug_rva or not debug_size or debug_size % 28 or debug_size > 28 * 16:
            raise ValueError('Unexpected payload debug-directory layout')
        at = va_offset(gate, gate['image_base'] + debug_rva)
        for delta in range(0, debug_size, 28):
            if at + delta + 28 > len(payload):
                raise ValueError('Truncated payload debug directory')
            flags, stamp, major, minor, kind, size, rva, raw = struct.unpack_from('<IIHHIIII', payload, at + delta)
            if kind != 13 or flags or size > 1024 * 1024 or raw + size > len(payload) or va_offset(gate, gate['image_base'] + rva) != raw:
                raise ValueError('Unexpected payload debug data')
    if not (section['rva'] <= gate['entry_rva'] < section['rva'] + section['virtual_size']):
        raise ValueError('Payload entry is outside the appended code')
    header_at = old['section_table'] + len(old['sections']) * 40
    new_headers_size = align(max(old['size_headers'], header_at + 40), old['file_alignment'])
    if new_headers_size > min(s['raw_offset'] for s in old['sections'] if s['raw_size']):
        raise ValueError('No unused original section-header room')
    if any(original[header_at:header_at+40]):
        raise ValueError('Section-header room is not zero-filled')
    patch_at = va_offset(old, PATCH_VA)
    if original[patch_at:patch_at+len(EXPECTED_PATCH)] != EXPECTED_PATCH:
        raise ValueError('Native gate-site bytes changed')
    payload_size = max(section['virtual_size'], section['raw_size'])
    if payload_size <= 0 or payload_size > 16 * 1024 * 1024:
        raise ValueError('Unexpected gate payload size')
    raw_size = align(payload_size, old['file_alignment'])
    raw_at = align(len(original), old['file_alignment'])  # Retains any original overlay.
    image = bytearray(original)
    image.extend(b'\0' * (raw_at + raw_size - len(image)))
    image[raw_at:raw_at+section['raw_size']] = payload[section['raw_offset']:section['raw_offset']+section['raw_size']]
    entry_va = gate['image_base'] + gate['entry_rva']
    edits = []
    def edit(offset, after):
        before = bytes(image[offset:offset+len(after)])
        edits.append(dict(offset=offset, before_hex=before.hex(), after_hex=after.hex()))
        image[offset:offset+len(after)] = after
    jump = b'\xe9' + struct.pack('<i', entry_va - (PATCH_VA + 5)) + b'\x90'
    edit(patch_at, jump)
    new_header = struct.pack('<8sIIIIIIHHI', b'.seai\0\0\0', payload_size, NEW_RVA, raw_size, raw_at, 0, 0, 0, 0, 0xe0000020)
    edit(header_at, new_header)
    previous_section = old['sections'][-1]
    if previous_section['name'] != '.reloc':
        raise ValueError('Unexpected last original section')
    # Only its zero-filled tail grows; all original raw bytes and RVAs stay put.
    edit(previous_section['header_offset'] + 8,
         struct.pack('<I', NEW_RVA - previous_section['rva']))
    edit(old['coff'] + 2, struct.pack('<H', len(old['sections']) + 1))
    # A partial relocation would invalidate absolute original/gate addresses.
    # Disable all image relocation in the separate result; leave .reloc bytes intact.
    flags = struct.unpack_from('<H', original, old['coff'] + 18)[0]
    edit(old['coff'] + 18, struct.pack('<H', flags | 1))
    dllflags = struct.unpack_from('<H', original, old['optional'] + 70)[0]
    edit(old['optional'] + 70, struct.pack('<H', dllflags & ~0x40))
    edit(old['optional'] + 96 + 5 * 8, b'\0' * 8)
    size_code = struct.unpack_from('<I', original, old['optional'] + 4)[0]
    edit(old['optional'] + 4, struct.pack('<I', size_code + raw_size))
    edit(old['optional'] + 56, struct.pack('<I', align(NEW_RVA + payload_size, old['section_alignment'])))
    edit(old['optional'] + 60, struct.pack('<I', new_headers_size))
    edit(old['optional'] + 64, b'\0' * 4)  # Optional PE checksum omitted for this user executable.
    result = bytes(image)
    manifest = dict(schema=1, method='offline-fixed-base-PE32-section', original_sha256=sha256(original),
        original_size=len(original), payload_sha256=sha256(payload), output_sha256=sha256(result), output_size=len(result),
        image_base=old['image_base'], fixed_base_required=True, original_relocations_disabled=True,
        patch_va=PATCH_VA, patch_offset=patch_at, patch_size=len(jump), hook_va=entry_va,
        allow_resume_va=0x47e2bc, deny_resume_va=0x47e36c,
        new_section=dict(name='.seai', rva=NEW_RVA, va=NEW_VA, virtual_size=payload_size, raw_size=raw_size, raw_offset=raw_at),
        previous_section_virtual_tail_extended=True,
        edits=edits, ignored_payload_debug_type=13 if debug_size else None,
        original_untouched=True, game_executed=False)
    verify_image(result, manifest)
    if recover_original(result, manifest) != original:
        raise ValueError('Patch round-trip did not preserve original bytes')
    return result, manifest


def recover_original(image, manifest):
    if sha256(image) != manifest['output_sha256']:
        raise ValueError('Patched executable SHA-256 mismatch')
    recovered = bytearray(image[:manifest['original_size']])
    for entry in reversed(manifest['edits']):
        offset = entry['offset']
        before, after = bytes.fromhex(entry['before_hex']), bytes.fromhex(entry['after_hex'])
        if recovered[offset:offset+len(after)] != after:
            raise ValueError('Patched edit readback mismatch')
        recovered[offset:offset+len(before)] = before
    if sha256(recovered) != manifest['original_sha256']:
        raise ValueError('Recovered original SHA-256 mismatch')
    return bytes(recovered)


def verify_image(image, manifest):
    if sha256(image) != manifest['output_sha256']:
        raise ValueError('Patched executable SHA-256 mismatch')
    pe = pe32(image)
    section = pe['sections'][-1]
    for key in ('rva', 'raw_size', 'raw_offset', 'virtual_size'):
        if section[key] != manifest['new_section'][key]:
            raise ValueError('Appended-section readback mismatch')
    if section['name'] != '.seai' or pe['image_base'] != 0x400000:
        raise ValueError('Patched image identity mismatch')
    if pe['directories'][5] != (0, 0) or not struct.unpack_from('<H', image, pe['coff'] + 18)[0] & 1:
        raise ValueError('Patched image may relocate')
    for entry in manifest['edits']:
        after = bytes.fromhex(entry['after_hex'])
        if image[entry['offset']:entry['offset']+len(after)] != after:
            raise ValueError('Patch edit readback mismatch')


def compile_payload(build=BUILD):
    build.mkdir(parents=True, exist_ok=True)
    source = PROJECT / 'tools/missile_gate.cpp'
    if not source.is_file():
        raise ValueError('Missing missile_gate.cpp')
    obj, exe, map_path = build/'missile_gate.obj', build/'missile_gate_payload.exe', build/'missile_gate.map'
    env = os.environ.copy()
    env['PATH'] = str(COMPILER_DIR) + os.pathsep + env.get('PATH', '')
    subprocess.run([str(COMPILER_DIR/'cl.exe'), '/nologo', '/c', '/O2', '/GS-', '/GR-', '/EHs-c-',
        '/arch:IA32', '/Zl', '/W4', '/WX', '/Fo'+str(obj), str(source)], check=True, cwd=build, env=env)
    subprocess.run([str(COMPILER_DIR/'link.exe'), '/nologo', '/NODEFAULTLIB', '/ENTRY:gate_hook',
        '/SUBSYSTEM:CONSOLE', '/MACHINE:X86', '/FIXED', '/DYNAMICBASE:NO', '/NXCOMPAT:NO',
        '/SAFESEH:NO', '/INCREMENTAL:NO', '/OPT:REF', '/OPT:NOICF', '/MANIFEST:NO', '/DEBUG:NONE',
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


def atomic_write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
        handle.write(data)
        temporary = Path(handle.name)
    try:
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)


def install(image, manifest):
    if DESTINATION.resolve() != DESTINATION.absolute() or SOURCE.resolve() != SOURCE.absolute():
        raise ValueError('Redirected game path')
    # Refuse executable/module replacement while a development game is running.
    env = os.environ.copy()
    env['SEAI_GATE_LAB'] = str(LAB.resolve())
    result = subprocess.run(['powershell.exe', '-NoProfile', '-Command',
        '$p=Get-Process Starsiege* -ErrorAction SilentlyContinue | Where-Object { $_.Path -and (Split-Path -Parent $_.Path) -eq $env:SEAI_GATE_LAB }; if ($p) { exit 5 }'],
        env=env, capture_output=True, creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    if result.returncode:
        raise ValueError('Close AI Lab before installing the separate missile build')
    if DESTINATION.exists():
        if not INSTALL_MANIFEST.exists():
            raise ValueError('Unmanaged missile executable exists; refusing overwrite')
        previous = json.loads(INSTALL_MANIFEST.read_text())
        if sha256(DESTINATION.read_bytes()) != previous['output_sha256']:
            raise ValueError('Unknown missile executable edits; refusing overwrite')
    elif INSTALL_MANIFEST.exists():
        raise ValueError('Managed missile executable is missing')
    if sha256(SOURCE.read_bytes()) != EXPECTED_SHA256:
        raise ValueError('Original executable changed during build')
    old_image = DESTINATION.read_bytes() if DESTINATION.exists() else None
    old_manifest = INSTALL_MANIFEST.read_bytes() if INSTALL_MANIFEST.exists() else None
    manifest = dict(manifest, installed_path=str(DESTINATION))
    manifest_bytes = (json.dumps(manifest, indent=2)+'\n').encode()
    image_changed = manifest_changed = False
    try:
        # A recorder or Windows can hold an executable open. Identical managed
        # bytes need verification, not replacement on every user launch.
        if old_image != image:
            atomic_write(DESTINATION, image)
            image_changed = True
        verify_image(DESTINATION.read_bytes(), manifest)
        if old_manifest != manifest_bytes:
            atomic_write(INSTALL_MANIFEST, manifest_bytes)
            manifest_changed = True
    except Exception as failure:
        # An atomic replacement that failed left its destination unchanged.
        # Restore only writes that actually completed; preserve the first error.
        for changed, path, previous in (
                (manifest_changed, INSTALL_MANIFEST, old_manifest),
                (image_changed, DESTINATION, old_image)):
            if changed:
                try:
                    if previous is None:
                        path.unlink(missing_ok=True)
                    else:
                        atomic_write(path, previous)
                except Exception as rollback_error:
                    failure.add_note(f'Rollback failed for {path}: {rollback_error}')
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--install', action='store_true')
    args = parser.parse_args()
    original = SOURCE.read_bytes()
    if sha256(original) != EXPECTED_SHA256:
        raise ValueError('Unknown original executable SHA-256; refusing build')
    source_files = (PROJECT/'tools/missile_gate.cpp', PROJECT/'tools/missile_policy.h')
    source_hashes = {p.name: sha256(p.read_bytes()) for p in source_files}
    payload, symbols = compile_payload()
    if source_hashes != {p.name: sha256(p.read_bytes()) for p in source_files}:
        raise ValueError('Gate source changed during compilation; refusing inconsistent package')
    image, manifest = patch_image(original, payload)
    manifest['symbols'] = symbols
    manifest['payload_metadata_timestamps_normalized'] = True
    manifest['source_sha256'] = source_hashes
    atomic_write(BUILD/NAME, image)
    # Validate the finished PE with Windows itself, without a process, mapped
    # view, code execution, imports, or TLS callbacks. The synthetic payload
    # harness alone cannot detect an invalid outer executable layout.
    from validate_pe_image import validate
    validation = validate(BUILD/NAME)
    if not validation['accepted']:
        raise ValueError('Windows rejected the packaged PE image: ' + str(validation))
    manifest['windows_image_validation'] = validation
    atomic_write(BUILD/'missile-gate-build.json', (json.dumps(manifest, indent=2)+'\n').encode())
    if args.install:
        install(image, manifest)
    print(json.dumps(dict(status='installed' if args.install else 'built-only', output=str(DESTINATION if args.install else BUILD/NAME),
        output_sha256=manifest['output_sha256'], hook_va=hex(manifest['hook_va']), game_executed=False), indent=2))


if __name__ == '__main__':
    main()
