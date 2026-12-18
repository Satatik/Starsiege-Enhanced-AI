// Scoped combat positioning through the native snipe controller. Included only
// by the separate sensor build. No external process or memory writer exists.
#include "position_ranges.generated.h"
struct PositionSlotStats { U32 id,target,held,released,active,reason,stock_mode; float range; };
struct PositionStats { U32 magic,version,sequence,evaluations,held,released,last_slot,last_reason; PositionSlotStats slots[3]; };
extern "C" volatile PositionStats g_seai_position = {0x53454150,1,0,0,0,0,0,0};
typedef char PositionStatsSize[(sizeof(PositionStats)==128)?1:-1];
struct PositionOwner { U32 vehicle,id,manager,nav,target,task,stock_mode,active; };
static PositionOwner position_owners[3];

static __declspec(noinline) void position_strategy(U32 nav,U32 mode,const U8* game_fpu) {
    U8 policy_fpu[108];
    __asm {
        fnsave policy_fpu
        mov ecx,game_fpu
        frstor [ecx]
        mov eax,nav
        mov edx,mode
        mov ecx,04287b4h
        call ecx
        frstor policy_fpu
    }
}
static U32 position_task(U32 vehicle,U32 target) {
    U32 count=word(vehicle,0x754),data=word(vehicle,0x760);
    if(!count || count>256 || !pointer(data)) return 0;
    U32 task=word(data,(count-1)*4);
    if(!pointer(task) || word(task,4)!=vehicle || word(task,8)!=2 || word(task,12)!=word(target,0x3c)) return 0;
    return task;
}
static int position_weapon(U32 vehicle,float range) {
    U32 array=word(vehicle,0x318);
    if(!pointer(array)) return 0;
    U32 count=word(array,0x60),mounts=word(array,0x6c);
    if(!count || count>12 || !pointer(mounts)) return 0;
    for(U32 i=0;i<count;++i) {
        U32 weapon=word(mounts,i*0x138+0xc8);
        if(!pointer(weapon) || !*(U8*)(weapon+0x58)) continue;
        float minimum,maximum;
        if(!SEAI_PositionRange(word(weapon,0x4c),&minimum,&maximum)) continue;
        SEAI_MissileProfile missile_profile;
        if(SEAI_GetMissileProfile((int)word(weapon,0x4c),&missile_profile)) {
            minimum=2.0f*missile_profile.stock_minimum_range;
            float reserve=missile_profile.initial_speed*missile_profile.reserve_seconds
                + .5f*missile_profile.acceleration*missile_profile.reserve_seconds*missile_profile.reserve_seconds;
            if(reserve>minimum) minimum=reserve;
        }
        if(range<=minimum || range>maximum*.8f) continue;
        U32 definition=word(weapon,0x54);
        if(!pointer(definition)) continue;
        if(*(U8*)(definition+0xd4)) {
            int ammo=(int)word(weapon,0x1a0);
            if(ammo<=0 || ammo>1000000) continue;
        } else {
            // Cooldown/recharging is temporary. Reject nonfinite/invalid energy
            // fields, but do not alternate approach/hold on every energy shot.
            float required=number(definition,0x13c),charge=number(weapon,0x1a8);
            if(!SEAI_PolicyFinite(required) || !SEAI_PolicyFinite(charge) || required<0 || charge<0) continue;
        }
        return 1;
    }
    return 0;
}
static void position_record(int slot,U32 vehicle,U32 target,U32 mode,float range,int reason,int held,int released) {
    ++g_seai_position.sequence; ++g_seai_position.evaluations;
    g_seai_position.last_slot=slot+1;g_seai_position.last_reason=reason;
    volatile PositionSlotStats* stat=&g_seai_position.slots[slot];
    if(stat->id!=word(vehicle,0x3c)) { volatile U32* fields=(volatile U32*)stat;for(int i=0;i<8;++i)fields[i]=0; }
    stat->id=word(vehicle,0x3c);stat->target=pointer(target)?word(target,0x3c):0;
    stat->active=held;stat->reason=reason;stat->stock_mode=mode;stat->range=range;
    if(held) { ++stat->held;++g_seai_position.held; }
    if(released) { ++stat->released;++g_seai_position.released; }
    ++g_seai_position.sequence;
}
extern "C" __declspec(noinline) int __cdecl position_decide(U32 nav,const U8* game_fpu) {
    if(!pointer(nav)) return 0;
    U32 vehicle=word(nav,0xc);
    if(!pointer(vehicle) || word(vehicle,0x2f4)!=nav || (word(vehicle,0x48)&0x200)==0 || (word(vehicle,0x10)&3)) return 0;
    U32 game=*(U32*)0x714afc,manager=word(vehicle,0x44);
    if(!pointer(game)||!pointer(manager)) return 0;
    U32 context=word(game,0x7c);
    if(!pointer(context)||manager!=context+4) return 0;
    const char* paths[3]={"PlayerSquad/SquadMate1","PlayerSquad/SquadMate2","PlayerSquad/SquadMate3"};
    const char* allowed_paths[3]={"SEAIEngageAllowed1","SEAIEngageAllowed2","SEAIEngageAllowed3"};
    const char* hold_paths[3]={"SEAIPositionHold1","SEAIPositionHold2","SEAIPositionHold3"};
    int slot=-1;for(int i=0;i<3;++i)if(find_object(manager,paths[i],game_fpu)==vehicle){slot=i;break;}
    if(slot<0) return 0;
    PositionOwner* owner=&position_owners[slot];
    U32 target=word(vehicle,0x604),task=0,mode=word(nav,0xe4),id=word(vehicle,0x3c);
    if(pointer(target)&&word(target,0x44)==manager&&(word(target,0x48)&0x10000)&&!(word(target,0x10)&3)&&word(nav,0x78)==target)
        task=position_task(vehicle,target);
    bool same=owner->vehicle==vehicle&&owner->id==id&&owner->manager==manager&&owner->nav==nav&&owner->target==target&&owner->task==task&&task;
    // Explicit Attack creates a new task; Guard/Join/Halt change the task/path.
    // Never restore an old maneuver over any of those new commands.
    if(!same) owner->active=0;
    int reason=0,hold=0,released=0;float range=0;
    U32 managed=find_object(manager,"SEAIEngageManaged",game_fpu);
    int managed_member=engagement_member(managed,manager,vehicle,3);
    // Explicit orders remove this mate from the managed set. Even an allocator
    // ABA at the same task address must not restore our old strategy over them.
    if(owner->active&&managed_member!=1) { owner->active=0;released=1; }
    if(!task||mode<1||mode>6) reason=5;
    else if(word(vehicle,0x750)&0x08000000) reason=6;
    else if((word(vehicle,0x5d8)&0x80)==0) reason=3;
    else {
        U32 definition=word(vehicle,0x204);
        if(!pointer(definition)||*(U8*)(definition+0x110)) reason=7;
        else {
            SEAI_Vec3 a=vector(vehicle,0xbc),b=vector(target,0xbc);
            float dx=a.x-b.x,dy=a.y-b.y,dz=a.z-b.z;
            float squared=dx*dx+dy*dy+dz*dz;
            if(!SEAI_PolicyFinite(squared)||squared<1||squared>9000000) reason=7;
            else {
                range=SEAI_POLICY_SQRT(squared);
                U32 allowed=find_object(manager,allowed_paths[slot],game_fpu);
                U32 lease=find_object(manager,hold_paths[slot],game_fpu);
                if(managed_member!=1 || engagement_member(allowed,manager,target,64)!=1
                    || engagement_member(lease,manager,target,1)!=1) reason=2;
                else if(!position_weapon(vehicle,range)) reason=4;
                else {hold=1;reason=1;}
            }
        }
    }
    if(hold) {
        if(!owner->active || mode!=2) {
            owner->stock_mode=mode;
            position_strategy(nav,2,game_fpu);
        }
        owner->vehicle=vehicle;owner->id=id;owner->manager=manager;owner->nav=nav;
        owner->target=target;owner->task=task;owner->active=1;
    } else if(owner->active) {
        // The same Attack still owns this navigation target and the mode is
        // still our snipe mode. Native strategy changes are never overwritten.
        if(same&&mode==2&&owner->stock_mode>=1&&owner->stock_mode<=6)
            position_strategy(nav,owner->stock_mode,game_fpu);
        owner->active=0;released=1;
    }
    position_record(slot,vehicle,target,hold?owner->stock_mode:word(nav,0xe4),range,reason,hold,released);
    return hold;
}

// Original dispatcher begins MOV ECX,[EAX+e4] (6 bytes). EAX is navigation,
// DL is the existing navigation completion flag. Native snipe helper is
// Borland register ABI and cleans its two stack floats with RET 8.
extern "C" __declspec(naked) void position_hook() {
    __asm {
        pushfd
        pushad
        sub esp,108
        fnsave [esp]
        mov edx,esp
        push edx
        push eax
        call position_decide
        add esp,8
        test eax,eax
        jz original
        frstor [esp]
        add esp,108
        popad
        popfd
        mov byte ptr [eax+0195h],1
        mov dword ptr [eax+074h],040a00000h
        push 0
        push 0461c4000h
        mov ecx,2
        push offset position_snipe_return
        push 042d0c8h
        ret
    position_snipe_return:
        ret
    original:
        frstor [esp]
        add esp,108
        popad
        popfd
        mov ecx,[eax+0e4h]
        push 042cf66h
        ret
    }
}
