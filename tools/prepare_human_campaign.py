"""Verified, reversible integration for the remaining Human missions in AI Lab.

HA3/HA4 retain their existing reviewed adapters. This installer never runs the game.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess

from prepare_campaign_probe import PROJECT, LAB, STDLIB, STD_HASH, HANDLERS, settings, digest
from mission_script import functions

CATALOG = PROJECT/'docs/human-campaign-sources.json'
MANIFEST = PROJECT/'docs/human-campaign-install-manifest.json'
DIRECTORY = LAB/'Campaign/Human'
MODULE_NAMES = ('settings','ranges','tactics','shields','engagement_ui','engagement','threat','survival','lane','probe','support')


def namespace(text):
    for old,new in (('SEAIHA3::','SEAIHC::'),('SEAIThreat::','SEAIHumanThreat::'),
                    ('SEAISurvival::','SEAIHumanSurvival::'),('SEAILane::','SEAIHumanLane::'),
                    ('SEAIEngageUI::','SEAIHumanEngageUI::'),('SEAIEngage::','SEAIHumanEngage::'),
                    ('SEAIShield::','SEAIHumanShield::'),('SEAIWorld::','SEAIHumanWorld::'),
                    ('SEAIConfig::','SEAIHumanConfig::'),('SEAIRange::','SEAIHumanRange::'),('SEAI::','SEAIHuman::')):
        text=text.replace(old,new)
    return text


def remove_function(text,name):
    f=functions(text)[name.lower()]
    return text[:f.start]+'// Mission adapter supplied by seai_human_support.cs.'+text[f.closing+1:]


def modules():
    result={}
    for name in MODULE_NAMES:
        if name=='settings': text=namespace(settings('enhanced').decode())
        elif name=='support': text=(PROJECT/'mod/seai_human_support.cs').read_text()
        else:
            source='seai_campaign_probe.cs' if name=='probe' else 'seai_'+name+'.cs'
            text=namespace((PROJECT/'mod'/source).read_text())
        if name=='probe':
            text=text.replace('seai-ha3.log','seai-human.log')
            text=text.replace('" [SEAIHA3] generation="','" [SEAI" @ $SEAIHC::mission @ "] generation="')
            text=text.replace('$missionFailed || $missionCompleted','$SEAIHumanBoot::finished')
            text=text.replace('$playerId','$SEAIHumanBoot::player')
            # The shared probe now supplies continuous roster heartbeats.
        if name=='tactics':
            text=remove_function(text,'SEAIHumanWorld::missionAllyRisk')
            text=text.replace('$SEAIHC::mission != "HA3" && $SEAIHC::mission != "HA4"',
                              '$SEAIHC::mission != $SEAIHumanBoot::code')
        if name=='lane':
            text=remove_function(text,'SEAIHumanLane::ally')
            text=text.replace('%i <= 7','%i < 4 + $SEAIHumanBoot::allyCount')
            text=text.replace('8 + $SEAIHumanEngage::observedCount','4 + $SEAIHumanBoot::allyCount + $SEAIHumanEngage::observedCount')
            text=text.replace('%i < 8','%i < 4 + $SEAIHumanBoot::allyCount')
            text=text.replace('%i - 8','%i - 4 - $SEAIHumanBoot::allyCount')
        result['seai_human_'+name+'.cs']=text.replace('\r\n','\n').replace('\n','\r\n').encode('ascii')
    result['seai_human_transition.cs']=(PROJECT/'mod/seai_human_transition.cs').read_bytes()
    return result


def prepare(code,original):
    entry=next(x for x in json.loads(CATALOG.read_text()) if x['code']==code)
    if digest(original)!=entry['sha256'] or digest(STDLIB.read_bytes())!=STD_HASH:
        raise ValueError('Unrecognized stock source: '+code)
    text=original.decode('ascii')
    stock=STDLIB.read_text()
    inherited=functions(stock)
    original_functions=functions(text)
    # Define only reviewed inherited callbacks. Preserve every original body.
    for name,args in (('vehicle::onAdd','%this'),('vehicle::onAttacked','%this, %attacker'),
                      ('vehicle::onDestroyed','%this, %who'),('structure::onDestroyed','%this, %who'),
                      ('turret::onDestroyed','%this, %who')):
        if name.lower() not in original_functions:
            f=inherited.get(name.lower())
            if f: text+='\r\n'+stock[f.start:f.closing+1]+'\r\n'
            else: text+='\r\nfunction '+name+'('+args+')\r\n{\r\n}\r\n'
    for name in HANDLERS:
        if name.lower() in original_functions: raise ValueError('Mission overrides command: '+name)
        f=inherited[name.lower()];text+='\r\n'+stock[f.start:f.closing+1]+'\r\n'
    edits=[]; notes=[]
    def hook(f,statement,tail=False):
        pos=f.closing if tail else f.opening+1
        edits.append((pos,pos,'\r\n   '+statement+' // SEAI-HUMAN\r\n'))
        notes.append({'function':f.name,'statement':statement,'tail':tail})
    for key,f in functions(text).items():
        if key=='player::onadd': hook(f,'SEAIHumanBoot::capturePlayer('+f.args[0]+');')
        if key=='onspclientinit':
            hook(f,'SEAIHumanBoot::requestStart();',True)
            # Briefing reloads may retain a player connection without repeating
            # player::onAdd. These are the stock mission's own connection globals;
            # tryStart still resolves and validates the CURRENT vehicle natively.
            number='$thePlayerNum' if code=='hd1' else '$playerNum'
            hook(f,'if (!$SEAIHumanBoot::playerReady) SEAIHumanBoot::capturePlayer('+number+');',True)
        if key.endswith('vehicle::onadd'): hook(f,'SEAIHumanBoot::remember('+f.args[0]+');')
        destroyed=key.endswith('::ondestroyed') and any(t in key for t in ('vehicle::','structure::','turret::'))
        attacked=key.endswith('vehicle::onattacked')
        if destroyed or attacked:
            args=f.args[:]
            if len(args)<2:
                args += ['%seaiSubject','%seaiOther'][len(args):]
                edits.append((f.args_start,f.args_end,', '.join(args)))
            event='destroyed' if destroyed else 'attacked'
            hook(f,'SEAIHC::vehicleEvent("'+event+'", '+args[0]+', '+args[1]+');')
            if destroyed:
                hook(f,'SEAIHumanBoot::forget('+args[0]+');')
                hook(f,'SEAIHuman::destroyed('+args[0]+');')
            else: hook(f,'SEAIHumanWorld::onAttacked('+args[0]+', '+args[1]+');')
        for command,event in HANDLERS.items():
            if key==command.lower():
                hook(f,'SEAIHuman::onOrder("'+event+'", $Order::Recipient, $Order::Target);')
                hook(f,'SEAIHC::orderEvent("'+event+'", $Order::Recipient, $Order::Target);')
        # Actual finalization calls are hooked below, inside their original
        # conditionals. A checkWin()/failure predicate must not stop AI early.
        if code=='he1' and key=='startsquadmates': hook(f,'SEAIHumanBoot::release();',True)
        if code=='he3' and key in ('onnearprometheus','tellplayertogo','ordersquadmatestoguardcaanon'):
            hook(f,'SEAIHumanBoot::scriptedTakeover();')
    # End when debrief is actually invoked, including from scheduled strings.
    # A distinct forwarding function retains the original delay/arguments.
    for match in re.finditer(r'\bforceToDebrief\s*\(',text,re.I):
        edits.append((match.start(),match.start()+len('forceToDebrief'),'SEAIHumanBoot::debrief'))
    for start,end,replacement in sorted(edits, key=lambda x:(x[0],x[1]),reverse=True):
        text=text[:start]+replacement+text[end:]
    text+='\r\nfunction SEAIHumanBoot::debrief(%reason)\r\n{\r\n   SEAIHumanBoot::end("debrief");\r\n   forceToDebrief(%reason);\r\n}\r\n'
    prefix='exec("Campaign\\\\Human\\\\seai_human_transition.cs");\r\n'
    for name in MODULE_NAMES: prefix+='exec("Campaign\\\\Human\\\\seai_human_'+name+'.cs");\r\n'
    prefix+='$SEAIHumanBoot::code = "'+code.upper()+'";\r\n'
    prefix+='$SEAIHumanBoot::released = '+('false' if code=='he1' else 'true')+';\r\n'
    prefix+='$SEAIHC::spacingMode = "stock";\r\n'
    return (prefix+text).encode('ascii'),notes


