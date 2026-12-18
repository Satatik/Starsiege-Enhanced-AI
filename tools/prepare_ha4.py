"""Install or verify HA4 support in AI Lab only. Never starts the game.

HA4 uses separately named controller/config/probe files and namespaces so that
HA3 settings, generations and callbacks cannot be reused by the new mission.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess

from prepare_campaign_probe import PROJECT, LAB, STDLIB, STD_HASH, HANDLERS, digest, settings

SOURCE = LAB / 'Campaign/Human/ha4.cs'
BACKUP = SOURCE.with_name('ha4.seai-original.cs.bak')
MANIFEST = PROJECT / 'docs/ha4-install-manifest.json'
EXPECTED = '0561702d96155d7051ef1f66b9ba5728d9479f5bf5aab196a784f4d9f1f0e6ae'
DESTROYED = ('vehicle', 'structure', 'turret', 'comm::structure',
             'hang::structure', 'imp::vehicle')


def namespace(data):
    for before, after in ((b'SEAIHA3::', b'SEAIHA4::'),
                          (b'SEAIThreat::', b'SEAI4Threat::'),
                          (b'SEAISurvival::', b'SEAI4Survival::'),
                          (b'SEAILane::', b'SEAI4Lane::'),
                          (b'SEAIEngageUI::', b'SEAI4EngageUI::'),
                          (b'SEAIEngage::', b'SEAI4Engage::'),
                          (b'SEAIShield::', b'SEAI4Shield::'),
                          (b'SEAIWorld::', b'SEAI4World::'),
                          (b'SEAIConfig::', b'SEAI4Config::'),
                          (b'SEAIRange::', b'SEAI4Range::'),
                          (b'SEAI::', b'SEAI4::')):
        data = data.replace(before, after)
    return data


def modules(profile):
    probe = namespace((PROJECT / 'mod/seai_campaign_probe.cs').read_bytes())
    probe = probe.replace(b'seai-ha3.log', b'seai-ha4.log').replace(b'[SEAIHA3]', b'[SEAIHA4]')
    # HA4 does not set/reset the global missionCompleted flag. Its explicit
    # success/failure hooks stop this probe instead; never inherit HA3's flag.
    anchor = b' || $missionCompleted'
    if probe.count(anchor) != 1:
        raise ValueError('Unexpected telemetry lifecycle guard')
    probe = probe.replace(anchor, b'')
    # HA4 assigns its player vehicle to $thePlayer in vehicle::onAdd.
    # $playerId belongs to HA3 and may be zero or stale in this mission.
    if probe.count(b'$playerId') != 3:
        raise ValueError('Unexpected telemetry player binding')
    probe = probe.replace(b'$playerId', b'$thePlayer')
    probe = probe.replace(b'// SEAI HA3 0.4 telemetry', b'// SEAI HA4 0.4 telemetry')
    tactics = namespace((PROJECT / 'mod/seai_tactics.cs').read_bytes())
    # Remove the HA3-specific adapter from the generated controller, replacing
    # it with the reviewed HA4 adapter below. No stale Olympian/dropship globals.
    pattern = rb'function SEAI4World::missionAllyRisk\([^\r\n]+\)\r?\n\{[^{}]*\}'
    tactics, count = re.subn(pattern, b'// Mission ally adapter supplied by seai_ha4_support.cs.', tactics)
    if count != 1:
        raise ValueError('Unexpected mission ally adapter shape')
    lane = namespace((PROJECT / 'mod/seai_lane.cs').read_bytes())
    lane, count = re.subn(rb'function SEAI4Lane::ally\([^\r\n]+\)\r?\n\{[^{}]*\}',
                          b'// HA4 lane ally adapter supplied by seai_ha4_support.cs.', lane)
    if count != 1:
        raise ValueError('Unexpected lane ally adapter shape')
    return {
        'seai_ha4_transition.cs': (PROJECT / 'mod/seai_human_transition.cs').read_bytes(),
        'seai_ha4_lane.cs': lane,
        'seai_ha4_survival.cs': namespace((PROJECT / 'mod/seai_survival.cs').read_bytes()),
        'seai_ha4_threat.cs': namespace((PROJECT / 'mod/seai_threat.cs').read_bytes()),
        'seai_ha4_settings.cs': namespace(settings(profile)),
        'seai_ha4_ranges.cs': namespace((PROJECT / 'mod/seai_ranges.cs').read_bytes()),
        'seai_ha4_tactics.cs': tactics,
        'seai_ha4_shields.cs': namespace((PROJECT / 'mod/seai_shields.cs').read_bytes()),
        'seai_ha4_engagement.cs': namespace((PROJECT / 'mod/seai_engagement.cs').read_bytes()),
        'seai_ha4_engagement_ui.cs': namespace((PROJECT / 'mod/seai_engagement_ui.cs').read_bytes()),
        'seai_ha4_probe.cs': probe,
        'seai_ha4_support.cs': (PROJECT / 'mod/seai_ha4_support.cs').read_bytes(),
    }


def prepare(original):
    if digest(original) != EXPECTED or digest(STDLIB.read_bytes()) != STD_HASH:
        raise ValueError('Unknown HA4 or standard-library source; refusing patch')
    edits = []
    init = b'    schedule( "artTalks( *IDSTR_GEN_AR11, \\"GEN_1ARB01.WAV\\");", 15 );  // In position.'
    edits.append((init, init + b'\r\n    SEAI4::requestStart("client_init");'))
    start = b'function onMissionStart()\r\n{'
    edits.append((start, start + b'\r\n    SEAI4::resetRewards();\r\n    SEAI4::requestStart("mission_start");'))
    recovery = b'    removeGeneralOrder( *IDSTR_ORDER_HA4_1 );'
    edits.append((recovery, recovery + b'\r\n    SEAI4::awardRewards("recovery_called");'))
    for kind in DESTROYED:
        anchor = ('function ' + kind + '::onDestroyed(%destroyed, %destroyer)\r\n{').encode()
        edits.append((anchor, anchor + b'\r\n    SEAIHA4::vehicleEvent("destroyed", %destroyed, %destroyer);'
                      b'\r\n    SEAI4::destroyed(%destroyed);'))
    for function, reason in (('youWin', 'mission_success'), ('win', 'mission_success'), ('fail', 'mission_failure')):
        anchor = ('function ' + function + '()\r\n{').encode()
        edits.append((anchor, anchor + ('\r\n    SEAI4::endMission("' + reason + '");').encode()))
    cage = b'    if( %destroyed == getObjectId($cage) )\r\n    {'
    edits.append((cage, cage + b'\r\n        SEAI4::endMission("protected_hangar_destroyed");'))
    patched = original
    for before, after in edits:
        if patched.count(before) != 1:
            raise ValueError('Missing or ambiguous HA4 hook: ' + repr(before))
        patched = patched.replace(before, after, 1)
    restored = patched
    for before, after in reversed(edits):
        restored = restored.replace(after, before, 1)
    if restored != original:
        raise ValueError('Stock HA4 behavior was not preserved')
    # Recovery is the completed-objective commit point. Esc/debrief can cancel
    # the stock ten-second youWin timer; grant here and guard both later calls.
    reward = b'updatePlanetInventory(ha4);'
    if patched.count(reward) != 2:
        raise ValueError('Unexpected HA4 reward call sites')
    patched = patched.replace(reward, b'SEAI4::awardRewards("victory");')
    stock = STDLIB.read_bytes()
    suffix = b'\r\n// SEAI HA4: retain stock command handling with state/telemetry hooks.\r\n'
    for function, event in HANDLERS.items():
        pattern = rb'function ' + function.encode() + rb'\(\)\r?\n\{[^{}]*\}'
        found = re.findall(pattern, stock)
        if len(found) != 1 or re.search(rb'function\s+' + function.encode() + rb'\s*\(', original):
            raise ValueError('Unexpected command handler: ' + function)
        body = found[0].replace(b'\r\n', b'\n').replace(b'\n', b'\r\n')
        hook = ('\r\n    SEAI4::onOrder("' + event + '", $Order::Recipient, $Order::Target);'
                '\r\n    SEAIHA4::orderEvent("' + event + '", $Order::Recipient, $Order::Target);').encode()
        suffix += body.replace(b'{', b'{' + hook, 1) + b'\r\n'
    # HA4 inherits the stock no-op attacked callback. Confirm it before replacing.
    inherited = re.findall(rb'function vehicle::onAttacked\(%this, %attacker\)\r?\n\{\s*\}', stock)
    if len(inherited) != 1 or b'function vehicle::onAttacked' in original:
        raise ValueError('HA4 no longer inherits an empty attacked callback')
    suffix += (b'\r\nfunction vehicle::onAttacked(%this, %attacker)\r\n{\r\n'
               b'    SEAIHA4::vehicleEvent("attacked", %this, %attacker);\r\n'
               b'    SEAI4World::onAttacked(%this, %attacker);\r\n}\r\n')
    prefix = b'// SEAI HA4 integration; native formations unchanged.\r\n'
    prefix += b'exec("Campaign\\\\Human\\\\seai_ha4_transition.cs");\r\n'
    prefix += b'fileWrite("seai-ha4-startup.log", append, getDate(1), " stage=mission_script_entered");\r\n'
    for name in ('settings', 'ranges', 'tactics', 'shields', 'engagement_ui', 'engagement', 'threat', 'survival', 'lane', 'probe', 'support'):
        prefix += ('exec("Campaign\\\\Human\\\\seai_ha4_' + name + '.cs");\r\n').encode()
    prefix += b'$SEAIHA4::spacingMode = "stock";\r\n'
    prefix += b'fileWrite("seai-ha4-startup.log", append, getDate(1), " stage=modules_loaded");\r\n'
    return prefix + patched + suffix


