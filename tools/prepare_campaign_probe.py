"""Install HA3 telemetry, formation geometry and configurable squadmate tactics."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess

PROJECT = Path(__file__).resolve().parents[1]
LAB = PROJECT / ".build" / 'work/starsiege-ai/dev-game'
SOURCE = LAB / 'Campaign/Human/ha3.cs'
BACKUP = SOURCE.with_name('ha3.seai-original.cs.bak')
MODULE = PROJECT / 'mod/seai_campaign_probe.cs'
DEST = SOURCE.with_name(MODULE.name)
MANIFEST = PROJECT / 'docs/ha3-install-manifest.json'
STDLIB = PROJECT / ".build" / 'work/starsiege-ai/extracted-scripts/missionstdlib.cs'
EXPECTED = 'f49ad07d28c32d7d3d48fa46546d5251696d823041cf4d5aee0ad1189755288c'
STD_HASH = '5cca389f461111c0d5d3415050d7632ad2cd98e047c2914c076ca48deaaa78eb'
TACTICS = PROJECT / 'mod/seai_tactics.cs'
CONFIG = PROJECT / 'config/EnhancedAI.json'
HANDLERS = {
    'onAttackMyTarget': 'attack', 'onJoinOnMe': 'join', 'onHalt': 'halt',
    'onDefendMyTarget': 'defend', 'onGoToNavPoint': 'navigate',
    'onHoldFire': 'hold_fire', 'onFireAtWill': 'fire_at_will',
}


def digest(data):
    return hashlib.sha256(data).hexdigest()


def settings(profile):
    config = json.loads(CONFIG.read_text())
    booleans = {'Enabled', 'SmoothMovement', 'FriendlyFireAvoidance', 'SplashAvoidance', 'PostKillRegroup', 'FollowRecovery', 'ProtectPlayer', 'LoadoutRangeSupport', 'ShieldManagement', 'ShieldCapacitor'}
    ranges = {'FireLaneRadius': (1, 50), 'FireLaneHysteresis': (0, 30),
              'RegroupDistance': (50, 500), 'StuckSeconds': (3, 60), 'QuietSeconds': (1, 30),
              'RecoveryCooldown': (10, 120), 'MaxRecoveryRetries': (0, 5), 'SupportDistance': (50, 700),
              'ShieldFocus': (0.1, 0.7)}
    if set(config) != booleans | set(ranges):
        raise ValueError('Unknown or missing configuration keys')
    for key in booleans:
        if type(config[key]) is not bool:
            raise ValueError('Expected boolean: ' + key)
    for key, (low, high) in ranges.items():
        if type(config[key]) not in (int, float) or not low <= config[key] <= high:
            raise ValueError('Out-of-range setting: ' + key)
    if type(config['MaxRecoveryRetries']) is not int:
        raise ValueError('MaxRecoveryRetries must be an integer')
    if profile == 'enhanced' and config['Enabled'] and (config['ShieldManagement'] or config['ShieldCapacitor']):
        if digest((LAB / 'Starsiege_1004.exe').read_bytes()) != '59f6d94e38d3e8a98598bea2714aec06127aa253635613d1001dcd18a69b2e37':
            raise ValueError('Shield actions require the statically inspected Starsiege 1.004 executable')
    config['Enabled'] = config['Enabled'] and profile != 'off'
    lines = ['// Generated from config/EnhancedAI.json; use the installer to change modes.',
             '$SEAIConfig::Mode = "' + profile + '";']
    for key, value in config.items():
        lines.append('$SEAIConfig::' + key + ' = ' + str(value).lower() + ';')
    return ('\r\n'.join(lines) + '\r\n').encode('ascii')


def prepare(original, spacing='stock'):
    if spacing not in ('stock', 'wide'):
        raise ValueError('Unknown spacing mode')
    if digest(original) != EXPECTED or digest(STDLIB.read_bytes()) != STD_HASH:
        raise ValueError('Unrecognized HA3 or stock command-handler source')
    newline = b'\r\n'
    edits = [
        (b'$olympianInFertilizer = False;',
         b'exec("Campaign\\\\Human\\\\seai_settings.cs");\r\nexec("Campaign\\\\Human\\\\seai_ranges.cs");\r\nexec("Campaign\\\\Human\\\\seai_tactics.cs");\r\nexec("Campaign\\\\Human\\\\seai_shields.cs");\r\nexec("Campaign\\\\Human\\\\seai_engagement_ui.cs");\r\nexec("Campaign\\\\Human\\\\seai_engagement.cs");\r\nexec("Campaign\\\\Human\\\\seai_lane.cs");\r\nexec("Campaign\\\\Human\\\\seai_survival.cs");\r\nexec("Campaign\\\\Human\\\\seai_threat.cs");\r\nexec("Campaign\\\\Human\\\\seai_campaign_probe.cs"); // SEAI HA3 diagnostic module\r\n$olympianInFertilizer = False;'),
        (b'   init();', b'   init();\r\n   SEAIHA3::start();\r\n   SEAI::start();'),
        (b'function vehicle::onAttacked( %this, %attacker )\r\n{',
         b'function vehicle::onAttacked( %this, %attacker )\r\n{\r\n   SEAIHA3::vehicleEvent("attacked", %this, %attacker);\r\n   SEAIWorld::onAttacked(%this, %attacker);'),
        (b'function vehicle::onDestroyed(%this, %who)\r\n{',
         b'function vehicle::onDestroyed(%this, %who)\r\n{\r\n   SEAIHA3::vehicleEvent("destroyed", %this, %who);\r\n   SEAI::destroyed(%this);'),
        (b'      order( "PlayerSquad/SquadMate1", Formation );',
         b'      SEAI::onScriptedArrival(%who);\r\n      order( "PlayerSquad/SquadMate1", Formation );'),
    ]
    patched = original
    for before, after in edits:
        if patched.count(before) != 1:
            raise ValueError('Missing or ambiguous hook: ' + repr(before))
        patched = patched.replace(before, after)
    suffix = b'\r\n// SEAI: stock command handlers with command-state and diagnostic hooks.\r\n'
    stock = STDLIB.read_bytes()
    for function, event in HANDLERS.items():
        pattern = rb'function ' + function.encode() + rb'\(\)\r?\n\{[^{}]*\}'
        matches = re.findall(pattern, stock)
        if len(matches) != 1 or function.encode() + b'()' in original:
            raise ValueError('Unexpected handler definition: ' + function)
        body = matches[0].replace(b'\r\n', b'\n').replace(b'\n', newline)
        hook = ('\r\n   SEAI::onOrder("' + event + '", $Order::Recipient, $Order::Target);'
                '\r\n   SEAIHA3::orderEvent("' + event + '", $Order::Recipient, $Order::Target);').encode()
        instrumented = body.replace(b'{', b'{' + hook, 1)
        if instrumented.replace(hook, b'', 1) != body:
            raise ValueError('Stock handler body changed')
        suffix += instrumented + newline + newline
    # Removing only the known additions must recover the exact stock mission.
    reverted = patched
    for before, after in reversed(edits):
        reverted = reverted.replace(after, before)
    if reverted != original:
        raise ValueError('Original mission was not preserved')
    patched += suffix
    mode = ('$SEAIHA3::spacingMode = "' + spacing + '";\r\n').encode()
    patched = mode + patched
    if spacing == 'wide':
        line = b'   newFormation( Line,  0,0,0, 0,-40,0, 0,-80,0, 0,-120,0 );'
        wide = b'\r\n   newFormation( SEAIWide, 0,0,0, -70,-80,0, 70,-80,0, 0,-160,0 );'
        scheduled = b'   schedule( "order( \\"PlayerSquad\\", Formation, Line );", 1 );'
        replacement = scheduled.replace(b'Formation, Line', b'Formation, SEAIWide')
        if patched.count(line) != 1 or patched.count(scheduled) != 1:
            raise ValueError('Unexpected stock formation definition/assignment')
        before = patched
        patched = patched.replace(line, line + wide).replace(scheduled, replacement)
        if patched.replace(line + wide, line).replace(replacement, scheduled) != before:
            raise ValueError('Formation edit was not reversible')
    return b'exec("Campaign\\\\Human\\\\seai_ha3_transition.cs");\r\n' + patched



def modules(profile):
    extras = {'seai_ha3_transition.cs': (PROJECT / 'mod/seai_human_transition.cs').read_bytes(), 'seai_lane.cs': (PROJECT / 'mod/seai_lane.cs').read_bytes(), 'seai_survival.cs': (PROJECT / 'mod/seai_survival.cs').read_bytes(), 'seai_threat.cs': (PROJECT / 'mod/seai_threat.cs').read_bytes(), 'seai_tactics.cs': TACTICS.read_bytes(), 'seai_settings.cs': settings(profile),
              'seai_ranges.cs': (PROJECT / 'mod/seai_ranges.cs').read_bytes(),
              'seai_shields.cs': (PROJECT / 'mod/seai_shields.cs').read_bytes(),
              'seai_engagement.cs': (PROJECT / 'mod/seai_engagement.cs').read_bytes(),
              'seai_engagement_ui.cs': (PROJECT / 'mod/seai_engagement_ui.cs').read_bytes()}
    extras[MODULE.name] = MODULE.read_bytes()
    return extras
