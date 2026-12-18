// Freestanding x86 gate for the exact Starsiege 1.004 image in the manifest.
// This source and its synthetic harness never start or attach to Starsiege.
#include "missile_policy.h"
typedef unsigned int U32;
typedef unsigned char U8;
struct SlotStats {
    U32 id, evaluations, approved, denied, reason, weapon, target;
    float range, predicted_range, minimum_range, alignment, required, flight_time, sim_time;
    U32 vehicle, reserved;
};
struct GateStats {
    U32 magic, version, sequence, evaluations, approved, denied, reserved0, reserved1;
    SlotStats slots[3];
};
extern "C" {
    volatile GateStats g_seai_gate = {0x53454149, 1, 0, 0, 0, 0, 0, 0};
    // MSVC emits this marker for floating-point code; no CRT is linked.
    int _fltused = 0;
}
typedef char AssertStatsSize[(sizeof(GateStats)==224)?1:-1];
static U32 word(U32 p, U32 o) { return *(U32*)(p+o); }
static float number(U32 p, U32 o) { return *(float*)(p+o); }
static int pointer(U32 p) { return p>=0x10000u && p<0x7fff0000u && !(p&3); }
static SEAI_Vec3 vector(U32 p,U32 o) {
    SEAI_Vec3 v; v.x=number(p,o); v.y=number(p,o+4); v.z=number(p,o+8); return v;
}
static U32 native_control_word, last_native_tag;
static __declspec(noinline) U32 find_object(U32 manager, const char* path, const U8* game_fpu) {
    U32 result;
    U8 policy_fpu[108];
    __asm {
        // Legacy callbacks run in their original x87 environment, not the
        // reset environment created by the outer FNSAVE for our C++ policy.
        fnsave policy_fpu
        mov ecx, game_fpu
        frstor [ecx]
        mov eax, manager
        mov edx, path
        // Same server-manager lookup dispatch as native 0x46eb45..0x46eb50.
        mov ecx, [eax]
        call dword ptr [ecx+06ch]
        mov result, eax
        frstor policy_fpu
    }
    return result;
}
static __declspec(noinline) U32 current_mount(U32 mount, const U8* game_fpu) {
    U32 result;
    U8 policy_fpu[108], returned_fpu[108];
    __asm {
        fnsave policy_fpu
        mov ecx, game_fpu
        frstor [ecx]
        mov eax, mount
        mov ecx, 0498740h
        call ecx
        mov result, eax
        fnsave returned_fpu
        frstor policy_fpu
    }
    native_control_word=*(const unsigned short*)game_fpu;
    last_native_tag=*(unsigned short*)(returned_fpu+8);
    return result;
}
static void record(U32 vehicle, U32 target, int slot, U32 weapon, const SEAI_MissileDecision* decision, U32 input_mask=0) {
    ++g_seai_gate.sequence;
    g_seai_gate.reserved0=native_control_word;
    g_seai_gate.reserved1=last_native_tag;
    volatile SlotStats* s=&g_seai_gate.slots[slot];
    U32 id=word(vehicle,0x3c);
    if(s->id!=id || s->vehicle!=vehicle) {
        volatile U32* bytes=(volatile U32*)s;
        for(int i=0;i<16;++i) bytes[i]=0;
        s->id=id; s->vehicle=vehicle;
    }
    ++g_seai_gate.evaluations; ++s->evaluations;
    if(decision->allow) { ++g_seai_gate.approved; ++s->approved; }
    else { ++g_seai_gate.denied; ++s->denied; }
    s->reason=decision->reason; s->weapon=weapon; s->target=target?word(target,0x3c):0;
    s->range=decision->range; s->predicted_range=decision->predicted_range;
    s->minimum_range=decision->minimum_safe_range; s->alignment=decision->alignment_cos;
    s->required=decision->required_cos; s->flight_time=decision->flight_time;
    s->sim_time=number(word(vehicle,0x44),0x80);
    s->reserved=input_mask;
    ++g_seai_gate.sequence;
}
// Returns 1 to continue the original decision, 0 to skip this weapon only.
extern "C" __declspec(noinline) int __cdecl gate_decide(U32 vehicle,U32 weapon,int index,const U8* game_fpu) {
    if(!pointer(vehicle) || !pointer(weapon) || index<0 || index>=12) return 1;
    U32 weapon_id=word(weapon,0x4c);
    SEAI_MissileProfile profile;
    if(!SEAI_GetMissileProfile((int)weapon_id,&profile)) return 1;
    U32 ai=word(vehicle,0x82c);
    if(!pointer(ai)) return 1;
    float score=number(ai,index*0x38+0x28);
    // Don't alter timing or do native lookups for a shot stock AI would skip.
    if(!SEAI_PolicyFinite(score) || score<=0.5f) return 1;
    U32 manager=word(vehicle,0x44);
    if(!pointer(manager)) return 1;
    U32 game=*(U32*)0x714afc;
    if(!pointer(game)) return 1;
    U32 context=word(game,0x7c);
    if(!pointer(context) || manager!=context+4) return 1;
    // Script-owned SimSet is created only by an active enhanced HA3/HA4
    // controller, belongs to MissionCleanup, and contains recruited mates.
    U32 scope=find_object(manager,"SEAIMissileScope",game_fpu);
    if(!pointer(scope) || word(scope,0x44)!=manager) return 1;
    U32 count=word(scope,0x4c), members=word(scope,0x58);
    if(count==0 || count>3 || !pointer(members)) return 1;
    int member=0;
    for(U32 i=0;i<count;++i) if(word(members,i*4)==vehicle) member=1;
    if(!member) return 1;
    const char* paths[3]={"PlayerSquad/SquadMate1","PlayerSquad/SquadMate2","PlayerSquad/SquadMate3"};
    int slot=-1;
    for(int i=0;i<3;++i) if(find_object(manager,paths[i],game_fpu)==vehicle) { slot=i; break; }
    if(slot<0) return 1;
    SEAI_MissileDecision decision;
    decision.allow=0; decision.reason=SEAI_INVALID_STATE;
    decision.range=decision.predicted_range=decision.flight_time=decision.minimum_safe_range=0;
    decision.alignment_cos=decision.required_cos=0;
    U32 target=word(vehicle,0x604);
    if(!pointer(target) || target==vehicle || word(target,0x44)!=manager) {
        record(vehicle,0,slot,weapon_id,&decision); return 0;
    }
    U32 array=word(vehicle,0x318), projectile=word(weapon,0x194);
    if(!pointer(array) || !pointer(projectile) || word(array,0x60)>12 || (U32)index>=word(array,0x60)) {
        record(vehicle,target,slot,weapon_id,&decision); return 0;
    }
    U32 data=word(array,0x6c);
    if(!pointer(data) || word(data,index*0x138+0xc8)!=weapon ||
       number(projectile,0x60)!=profile.initial_speed || number(projectile,0x64)!=profile.terminal_speed ||
       number(projectile,0x5c)!=profile.acceleration || number(projectile,0x6c)!=profile.maximum_range ||
       number(projectile,0x70)!=profile.stock_minimum_range) {
        record(vehicle,target,slot,weapon_id,&decision); return 0;
    }
    U32 mount=data+index*0x138;
    // Let the engine refresh its own dirty transform immediately at the
    // firing decision. Reading the observer's cached transform is insufficient.
    U32 matrix=current_mount(mount,game_fpu);
    if(matrix!=mount+0x94 || *(U8*)(mount+0x28)!=0) {
        record(vehicle,target,slot,weapon_id,&decision); return 0;
    }
    SEAI_MissileInput input;
    input.muzzle=vector(matrix,0x28);
    // Engine matrices: flags + 3 rotation rows + position. The +Y row is
    // forward (native missile steering 0x44c2dc and mount getter 0x498740).
    input.forward=vector(matrix,0x10);
    input.target=vector(target,0xbc);
    if(word(target,0x48)&0x200) input.target_velocity=vector(target,0x194);
    else input.target_velocity.x=input.target_velocity.y=input.target_velocity.z=0;
    U32 input_mask=0;
    if(!SEAI_PolicyVector(input.muzzle)) input_mask|=1;
    if(!SEAI_PolicyVector(input.forward)) input_mask|=2;
    if(!SEAI_PolicyVector(input.target)) input_mask|=4;
    if(!SEAI_PolicyVector(input.target_velocity)) input_mask|=8;
    float forward_squared=SEAI_PolicyDot(input.forward,input.forward);
    if(!SEAI_PolicyFinite(forward_squared) || forward_squared<0.25f || forward_squared>4.0f) input_mask|=16;
    decision=SEAI_EvaluateMissile((int)weapon_id,&input);
    record(vehicle,target,slot,weapon_id,&decision,input_mask);
    return decision.allow;
}

// Hook at 0x47e2b6, after the native decision evaluator and before score>0.5.
// Save all integer registers/flags and the complete x87 state. We compile
// /arch:IA32 so the payload cannot clobber SSE state. No game threads added.
extern "C" __declspec(naked) void gate_hook() {
    __asm {
        pushfd
        pushad
        sub esp,108
        fnsave [esp]
        mov eax,esp
        push eax
        push esi
        push edi
        push ebx
        call gate_decide
        add esp,16
        test eax,eax
        jz veto
        frstor [esp]
        add esp,108
        popad
        popfd
        mov edx,[ebx+082ch]
        push 047e2bch
        ret
    veto:
        frstor [esp]
        add esp,108
        popad
        popfd
        push 047e36ch
        ret
    }
}
