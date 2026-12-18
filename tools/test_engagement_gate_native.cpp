// Executes ONLY the compiled added payload in this private synthetic process.
// Original game code is never mapped or executed. No game process is accessed.
#include <windows.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "missile_policy.h"

typedef unsigned int U32;
struct SlotStats { U32 id,evaluations,approved,denied,reason,weapon,target;
    float range,predicted_range,minimum_range,alignment,required,flight_time,sim_time;
    U32 vehicle,reserved; };
struct GateStats { U32 magic,version,sequence,evaluations,approved,denied,reserved0,reserved1; SlotStats slots[3]; };
typedef char StatsSizeCheck[(sizeof(GateStats)==224)?1:-1];
static const U32 GAME=0x20000000, CONTEXT_ADDR=0x20010000, MANAGER=CONTEXT_ADDR+4, VTABLE=0x20020000;
static const U32 VEHICLE=0x20030000, WEAPON=0x20040000, TARGET=0x20050000, SCOPE=0x20060000;
static const U32 MEMBERS=0x20061000, ARRAY=0x20070000, MOUNTS=0x20080000, PROJECTILE=0x20090000, AI=0x200a0000;
static U32 g_hook, g_stats_address, g_route, g_index=1, g_vehicle=VEHICLE, g_weapon=WEAPON;
static const U32 ENGAGE=0x200b0000, ENGAGE_MEMBERS=0x200b1000, ALLOWED=0x200c0000, ALLOWED_MEMBERS=0x200c1000;
static U32 g_engage_enabled,g_allowed_enabled[3];
static U32 g_engagement_address;
static U32 g_position_hook,g_position_address,g_hold_enabled[3],g_position_id;
static const U32 NAV=0x200d0000,TASK=0x200d1000,TASKS=0x200d2000,VEHDEF=0x200d3000,WEAPDEF=0x200d4000;
static const U32 HOLD=0x200e0000,HOLD_MEMBERS=0x200e1000;
struct PositionSlotStats { U32 id,target,held,released,active,reason,stock_mode;float range; };
struct PositionStats { U32 magic,version,sequence,evaluations,held,released,last_slot,last_reason; PositionSlotStats slots[3]; };
static PositionStats* position_stats() { return (PositionStats*)g_position_address; }
static U32 g_strategy_calls,g_snipe_calls,g_native_nav,g_native_flag,g_native_ecx,g_native_max,g_native_min;
static unsigned char g_strategy_fpu[108],g_snipe_fpu[108];
struct EngagementStats { U32 magic,version,sequence,evaluations,denied,approved,last_slot,last_target; };
static EngagementStats* engagement_stats() { return (EngagementStats*)g_engagement_address; }
static U32 g_scope_enabled, g_canonical[3], g_find_calls, g_mount_calls, g_keep_dirty;
static U32 g_before_esp,g_after_esp,g_before_flags,g_after_flags;
static U32 g_after_eax,g_after_ebx,g_after_ecx,g_after_edx,g_after_esi,g_after_edi,g_after_ebp;
static unsigned char g_outer_fpu[108],g_before_fpu[108],g_after_fpu[108];
static unsigned char g_find_entry_fpu[108],g_mount_entry_fpu[108];
static U32 g_find_fpu_mismatch,g_mount_fpu_mismatch,g_native_fpu_returns;
static unsigned short g_control=0x077f;
static float g_fp_a=1.25f,g_fp_b=-3.5f;
static int g_passed;

static void check(int condition,const char* message) {
    if(!condition) { fprintf(stderr,"FAIL: %s\n",message); exit(1); }
}
static void put(U32 address,U32 value) { *(U32*)address=value; }
static void real(U32 address,float value) { *(float*)address=value; }
static void vec(U32 address,float x,float y,float z) { real(address,x);real(address+4,y);real(address+8,z); }
static GateStats* stats() { return (GateStats*)g_stats_address; }
static void map(U32 address,U32 bytes) {
    void* memory=VirtualAlloc((void*)address,bytes,MEM_RESERVE|MEM_COMMIT,PAGE_EXECUTE_READWRITE);
    if(memory!=(void*)address) {
        DWORD error=GetLastError();
        fprintf(stderr,"Fixture allocation 0x%08x size0x%x failed (Win32 %lu); harness base %p\n",address,bytes,error,GetModuleHandle(0));
        // All private fixture regions are mapped before loading or executing
        // the added payload. Loader/heap layout may occupy a fixed address.
        // Never overwrite it: request a fresh process, not a skipped test.
        if(!memory && error==ERROR_INVALID_ADDRESS) {
            fprintf(stderr,"SEAI_FIXTURE_ADDRESS_CONFLICT\n");
            exit(77);
        }
    }
    check(memory==(void*)address,"could not reserve exact private fixture address");
}
static void jump(U32 address,void* destination) {
    *(unsigned char*)address=0xe9;
    put(address+1,(U32)destination-(address+5));
}
static void continuation(U32 address,U32 route) {
    // MOV [absolute g_route], immediate; RET. Neither instruction changes flags.
    *(unsigned char*)address=0xc7; *(unsigned char*)(address+1)=5;
    put(address+2,(U32)&g_route); put(address+6,route); *(unsigned char*)(address+10)=0xc3;
}
extern "C" U32 __cdecl fixture_find(U32 manager,const char* name) {
    ++g_find_calls;
    if(memcmp(g_find_entry_fpu,g_before_fpu,108)) ++g_find_fpu_mismatch;
    ++g_native_fpu_returns;
    if(manager!=MANAGER) return 0;
    if(!strcmp(name,"SEAIPositionHold1")) return g_hold_enabled[0]?HOLD:0;
    if(!strcmp(name,"SEAIPositionHold2")) return g_hold_enabled[1]?HOLD+0x100:0;
    if(!strcmp(name,"SEAIPositionHold3")) return g_hold_enabled[2]?HOLD+0x200:0;
    if(!strcmp(name,"SEAIEngageManaged")) return g_engage_enabled?ENGAGE:0;
    if(!strcmp(name,"SEAIEngageAllowed1")) return g_allowed_enabled[0]?ALLOWED:0;
    if(!strcmp(name,"SEAIEngageAllowed2")) return g_allowed_enabled[1]?ALLOWED+0x100:0;
    if(!strcmp(name,"SEAIEngageAllowed3")) return g_allowed_enabled[2]?ALLOWED+0x200:0;
    if(!strcmp(name,"SEAIMissileScope")) return g_scope_enabled?SCOPE:0;
    if(!strcmp(name,"PlayerSquad/SquadMate1")) return g_canonical[0];
    if(!strcmp(name,"PlayerSquad/SquadMate2")) return g_canonical[1];
    if(!strcmp(name,"PlayerSquad/SquadMate3")) return g_canonical[2];
    return 0;
}
extern "C" __declspec(naked) void fixture_find_stub() {
    // Observe the actual engine-call boundary, before any fixture C code.
    __asm { fnsave g_find_entry_fpu }
    __asm { frstor g_find_entry_fpu }
    __asm { push edx }
    __asm { push eax }
    __asm { call fixture_find }
    __asm { add esp,8 }
    // Native code may leave an x87 return value even when EAX is consumed.
    __asm { fld1 }
    __asm { ret }
}
extern "C" U32 __cdecl fixture_mount(U32 mount) {
    ++g_mount_calls;
    if(memcmp(g_mount_entry_fpu,g_before_fpu,108)) ++g_mount_fpu_mismatch;
    ++g_native_fpu_returns;
    if(!g_keep_dirty) *(unsigned char*)(mount+0x28)=0;
    return mount+0x94;
}
extern "C" __declspec(naked) void fixture_mount_stub() {
    __asm { fnsave g_mount_entry_fpu }
    __asm { frstor g_mount_entry_fpu }
    __asm { push eax }
    __asm { call fixture_mount }
    __asm { add esp,4 }
    __asm { fld1 }
    __asm { ret }
}
extern "C" __declspec(naked) void invoke_hook() {
    __asm {
        push ebp
        push ebx
        push esi
        push edi
        fnsave g_outer_fpu
        fninit
        fldcw g_control
        fld g_fp_a
        fld g_fp_b
        fnsave g_before_fpu
        frstor g_before_fpu
        mov g_before_esp,esp
        mov eax,011111111h
        mov ecx,033333333h
        mov edx,022222222h
        mov ebx,g_vehicle
        mov esi,g_index
        mov edi,g_weapon
        mov ebp,esi
        imul ebp,7
        push 0246h
        popfd
        pushfd
        pop g_before_flags
        call dword ptr [g_hook]
        mov g_after_eax,eax
        mov g_after_ebx,ebx
        mov g_after_ecx,ecx
        mov g_after_edx,edx
        mov g_after_esi,esi
        mov g_after_edi,edi
        mov g_after_ebp,ebp
        mov g_after_esp,esp
        pushfd
        pop g_after_flags
        fnsave g_after_fpu
        frstor g_outer_fpu
        pop edi
        pop esi
        pop ebx
        pop ebp
        ret
    }
}
extern "C" __declspec(naked) void fixture_strategy_stub() {
    __asm {
        fnsave g_strategy_fpu
        frstor g_strategy_fpu
        mov [eax+0e4h],edx
        mov dword ptr [eax+0e8h],0
        inc g_strategy_calls
        fld1
        ret
    }
}
extern "C" __declspec(naked) void fixture_snipe_stub() {
    __asm {
        fnsave g_snipe_fpu
        frstor g_snipe_fpu
        mov g_native_nav,eax
        mov g_native_flag,edx
        mov g_native_ecx,ecx
        mov ecx,[esp+4]
        mov g_native_max,ecx
        mov ecx,[esp+8]
        mov g_native_min,ecx
        mov g_route,4
        inc g_snipe_calls
        ret 8
    }
}
extern "C" __declspec(naked) void invoke_position() {
    __asm {
        push ebp
        push ebx
        push esi
        push edi
        fnsave g_outer_fpu
        fninit
        fldcw g_control
        fld g_fp_a
        fld g_fp_b
        fnsave g_before_fpu
        frstor g_before_fpu
        mov g_before_esp,esp
        mov eax,NAV
        mov edx,011223300h
        mov ecx,033333333h
        mov ebx,044444444h
        mov esi,055555555h
        mov edi,066666666h
        mov ebp,077777777h
        push 0246h
        popfd
        pushfd
        pop g_before_flags
        call dword ptr [g_position_hook]
        mov g_after_eax,eax
        mov g_after_ebx,ebx
        mov g_after_ecx,ecx
        mov g_after_edx,edx
        mov g_after_esi,esi
        mov g_after_edi,edi
        mov g_after_ebp,ebp
        mov g_after_esp,esp
        pushfd
        pop g_after_flags
        fnsave g_after_fpu
        frstor g_outer_fpu
        pop edi
        pop esi
        pop ebx
        pop ebp
        ret
    }
}
static void fixture() {
    memset((void*)GAME,0,0x100000);
    memset(engagement_stats(),0,sizeof(EngagementStats));engagement_stats()->magic=0x53454145;engagement_stats()->version=1;
    memset(stats(),0,sizeof(GateStats));stats()->magic=0x53454149;stats()->version=1;
    g_engage_enabled=0;g_allowed_enabled[0]=g_allowed_enabled[1]=g_allowed_enabled[2]=0;
    g_hold_enabled[0]=g_hold_enabled[1]=g_hold_enabled[2]=0;
    g_scope_enabled=1;g_canonical[0]=VEHICLE;g_canonical[1]=g_canonical[2]=0;
    g_route=0;g_find_calls=g_mount_calls=g_keep_dirty=0;g_index=1;g_vehicle=VEHICLE;g_weapon=WEAPON;
    g_find_fpu_mismatch=g_mount_fpu_mismatch=g_native_fpu_returns=0;
    put(0x714afc,GAME);put(GAME+0x7c,CONTEXT_ADDR);put(MANAGER,VTABLE);put(VTABLE+0x6c,0x592428);real(MANAGER+0x80,123);
    put(VEHICLE+0x3c,101);put(VEHICLE+0x44,MANAGER);put(VEHICLE+0x604,TARGET);put(VEHICLE+0x318,ARRAY);put(VEHICLE+0x82c,AI);
    put(TARGET+0x3c,202);put(TARGET+0x44,MANAGER);put(TARGET+0x48,0x200);vec(TARGET+0xbc,0,200,0);vec(TARGET+0x194,0,0,0);
    put(SCOPE+0x44,MANAGER);put(SCOPE+0x4c,1);put(SCOPE+0x58,MEMBERS);put(MEMBERS,VEHICLE);
    put(ARRAY+0x60,2);put(ARRAY+0x6c,MOUNTS);put(MOUNTS+0x138+0xc8,WEAPON);
    put(WEAPON+0x4c,127);put(WEAPON+0x194,PROJECTILE);put(WEAPON+0x1a0,10);
    real(PROJECTILE+0x60,25);real(PROJECTILE+0x64,400);real(PROJECTILE+0x5c,50);real(PROJECTILE+0x6c,1000);real(PROJECTILE+0x70,20);
    real(AI+0x38+0x28,.9f);
    U32 mount=MOUNTS+0x138,matrix=mount+0x94;
    *(unsigned char*)(mount+0x28)=1;put(matrix,3);vec(matrix+0x10,0,1,0);vec(matrix+0x28,0,0,0);
}
static void run(const char* name,int allow,int reason,int recorded,int slot=0) {
    invoke_hook();
    check(g_find_fpu_mismatch==0,"native find callback did not receive original complete x87 state");
    check(g_mount_fpu_mismatch==0,"native mount callback did not receive original complete x87 state");
    check(g_native_fpu_returns==g_find_calls+g_mount_calls,"native x87 return-value exercise count wrong");
    check(g_route==(allow?1u:2u),name);
    check(g_before_esp==g_after_esp,"hook stack was not restored");
    check(g_before_flags==g_after_flags,"hook flags were not restored");
    check(g_after_eax==0x11111111 && g_after_ecx==0x33333333,"scratch registers were not restored");
    check(g_after_ebx==g_vehicle && g_after_esi==g_index && g_after_edi==g_weapon && g_after_ebp==g_index*7,"saved registers were not restored");
    check(g_after_edx==(allow?AI:0x22222222),"EDX did not match original continuation semantics");
    check(!memcmp(g_before_fpu,g_after_fpu,108),"complete x87 state was not restored");
    check(*(U32*)(WEAPON+0x1a0)==10,"veto gate changed ammunition");
    check(stats()->evaluations==(U32)recorded,"wrong evaluation count");
    if(recorded) {
        check(stats()->sequence==2,"stats sequence not balanced");
        check(stats()->slots[slot].reason==(U32)reason,"wrong gate reason");
        check(stats()->approved==(allow?1u:0u) && stats()->denied==(allow?0u:1u),"approval/denial counters wrong");
        check(stats()->slots[slot].id==101 && stats()->slots[slot].weapon==*(U32*)(WEAPON+0x4c),"wrong per-slot telemetry identity");
    }
    ++g_passed;printf("PASS %s\n",name);
}
static void consent(int slot=0) {
    g_engage_enabled=1;g_allowed_enabled[slot]=1;
    put(ENGAGE+0x3c,301);put(ENGAGE+0x44,MANAGER);put(ENGAGE+0x4c,1);put(ENGAGE+0x58,ENGAGE_MEMBERS);put(ENGAGE_MEMBERS,VEHICLE);
    U32 allowed=ALLOWED+slot*0x100;
    put(allowed+0x3c,401+slot);put(allowed+0x44,MANAGER);put(allowed+0x4c,1);put(allowed+0x58,ALLOWED_MEMBERS+slot*0x100);put(ALLOWED_MEMBERS+slot*0x100,TARGET);
}
static void position_fixture(int slot=0) {
    fixture();consent(slot);g_canonical[0]=0;g_canonical[slot]=VEHICLE;
    memset(position_stats(),0,sizeof(PositionStats));position_stats()->magic=0x53454150;position_stats()->version=1;
    g_strategy_calls=g_snipe_calls=0;g_hold_enabled[slot]=1;
    put(VEHICLE+0x3c,1000+(++g_position_id));put(VEHICLE+0x48,0x200);put(VEHICLE+0x5d8,0x80);
    put(VEHICLE+0x2f4,NAV);put(NAV+0xc,VEHICLE);put(NAV+0x78,TARGET);put(NAV+0xe4,6);
    put(VEHICLE+0x754,1);put(VEHICLE+0x760,TASKS);put(TASKS,TASK);put(TASK+4,VEHICLE);put(TASK+8,2);put(TASK+12,202);
    put(VEHICLE+0x204,VEHDEF);put(WEAPON+0x54,WEAPDEF);put(TARGET+0x48,0x10200);
    *(unsigned char*)(WEAPON+0x58)=1;*(unsigned char*)(WEAPDEF+0xd4)=1;
    U32 h=HOLD+slot*0x100,hm=HOLD_MEMBERS+slot*0x100;
    put(h+0x44,MANAGER);put(h+0x4c,1);put(h+0x58,hm);put(hm,TARGET);
}
static void position_run(const char* name,int held,int reason,int slot=0) {
    g_route=0;invoke_position();
    check(g_route==(held?4u:3u),name);
    check(g_before_esp==g_after_esp,"position stack not restored");
    check(g_after_eax==NAV&&g_after_edx==0x11223300&&g_after_ebx==0x44444444&&g_after_esi==0x55555555&&g_after_edi==0x66666666&&g_after_ebp==0x77777777,"position registers corrupted");
    check(!memcmp(g_before_fpu,g_after_fpu,108),"position x87 state corrupted");
    check(g_find_fpu_mismatch==0,"position lookup x87 boundary changed");
    if(held) {
        check(g_native_nav==NAV&&g_native_flag==0x11223300&&g_native_ecx==2,"native snipe register arguments wrong");
        check(g_native_max==0x461c4000&&g_native_min==0,"native snipe float arguments wrong");
        check(!memcmp(g_before_fpu,g_snipe_fpu,108),"native snipe x87 boundary changed");
    } else {
        check(g_after_ecx==*(U32*)(NAV+0xe4),"position original instruction not replayed");
        check(g_before_flags==g_after_flags,"position fallback flags corrupted");
    }
    if(reason>=0) check(position_stats()->slots[slot].active==(U32)held&&position_stats()->slots[slot].reason==(U32)reason,"position telemetry reason wrong");
    check(*(U32*)(VEHICLE+0x604)==TARGET,"position changed aiming target");
    ++g_passed;printf("PASS %s\n",name);
}
static void position_tests() {
    position_fixture();position_run("position holds with native snipe and preserved ABI",1,1);
    check(g_strategy_calls==1&&!memcmp(g_before_fpu,g_strategy_fpu,108),"native strategy ABI mismatch");
    position_run("position stable hold avoids repeated strategy reset",1,1);check(g_strategy_calls==1,"held strategy reset every update");
    g_hold_enabled[0]=0;position_run("lost position lease restores stock movement immediately",0,2);check(*(U32*)(NAV+0xe4)==6&&g_strategy_calls==2,"stock strategy not restored");
    position_fixture();put(VEHICLE+0x5d8,0);position_run("position blocked LOS continues native approach",0,3);
    position_fixture();position_run("position starts before LOS loss",1,1);put(VEHICLE+0x5d8,0);position_run("position LOS loss immediately releases hold",0,3);check(*(U32*)(NAV+0xe4)==6,"LOS release lost original strategy");
    position_fixture();put(WEAPON+0x1a0,0);position_run("empty missiles do not hold position",0,4);
    position_fixture();*(unsigned char*)(WEAPON+0x58)=0;position_run("disabled weapon does not hold position",0,4);
    position_fixture();put(WEAPON+0x4c,999);position_run("unknown weapon does not hold position",0,4);
    position_fixture();vec(TARGET+0xbc,0,90,0);position_run("missile safe minimum respected by positioning",0,4);
    position_fixture();vec(TARGET+0xbc,0,850,0);position_run("outside usable weapon range does not hold",0,4);
    position_fixture();put(WEAPON+0x1a0,0);put(MOUNTS+0xc8,WEAPON+0x1000);put(WEAPON+0x1000+0x4c,106);put(WEAPON+0x1000+0x54,WEAPDEF);*(unsigned char*)(WEAPON+0x1000+0x58)=1;put(WEAPON+0x1000+0x1a0,10);position_run("empty long range plus short weapon resumes approach",0,4);
    position_fixture();position_run("position before explicit same-target Attack",1,1);put(ENGAGE+0x4c,0);position_run("manual Attack ownership wins even with task address reuse",0,2);check(g_strategy_calls==1,"manual Attack overwritten by old strategy");
    position_fixture();position_run("position before new task",1,1);put(TASKS,TASK+0x100);put(TASK+0x104,VEHICLE);put(TASK+0x108,2);put(TASK+0x10c,202);g_hold_enabled[0]=0;put(NAV+0xe4,5);position_run("new Attack task does not inherit old maneuver",0,2);check(*(U32*)(NAV+0xe4)==5,"new Attack mode overwritten");
    const U32 orders[3]={8,4,1};
    for(int i=0;i<3;++i) {position_fixture();position_run("position before explicit movement order",1,1);put(TASK+8,orders[i]);put(NAV+0xe4,5);position_run("Join Guard Halt retain their new movement state",0,5);check(*(U32*)(NAV+0xe4)==5,"manual movement mode overwritten");}
    position_fixture();position_run("position before hold fire",1,1);put(VEHICLE+0x750,0x08000000);position_run("manual hold fire releases position ownership",0,6);
    position_fixture();g_allowed_enabled[0]=0;position_run("position requires firing consent for same target",0,2);
    position_fixture();put(HOLD_MEMBERS,VEHICLE);position_run("wrong position target never freezes vehicle",0,2);
    position_fixture();put(HOLD+0x44,MANAGER+4);position_run("foreign position set ignored",0,2);
    position_fixture(1);position_run("position second mate scoped independently",1,1,1);
    position_fixture(2);position_run("position third mate scoped independently",1,1,2);
    position_fixture();g_canonical[0]=TARGET;position_run("non-squad actor uses original navigation",0,-1);
}
static void engagement_tests() {
    fixture();consent();put(WEAPON+0x4c,107);run("consented gun follows stock",1,0,0);
    check(engagement_stats()->sequence==2 && engagement_stats()->evaluations==1 && engagement_stats()->approved==1 && engagement_stats()->denied==0 && engagement_stats()->last_slot==1 && engagement_stats()->last_target==202,"consent approval telemetry wrong");
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x4c,0);run("unconsented gun vetoed",0,0,0);
    check(engagement_stats()->sequence==2 && engagement_stats()->evaluations==1 && engagement_stats()->approved==0 && engagement_stats()->denied==1 && engagement_stats()->last_slot==1 && engagement_stats()->last_target==202,"consent denial telemetry wrong");
    fixture();consent();put(ALLOWED+0x4c,0);run("unconsented missile vetoed before missile policy",0,0,0);check(g_mount_calls==0,"denied consent refreshed mount");
    fixture();consent();run("consented missile retains successful launch policy",1,SEAI_ALLOW,1);
    fixture();consent();vec(TARGET+0xbc,0,45,0);run("consent does not bypass missile minimum range",0,SEAI_TOO_CLOSE,1);
    fixture();consent();put(WEAPON+0x4c,107);g_allowed_enabled[0]=0;run("missing allowed set vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x44,MANAGER+4);run("foreign allowed set vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x58,0);run("invalid allowed members veto gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x4c,257);run("oversized allowed set vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(VEHICLE+0x604,0);run("missing current target vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(TARGET+0x44,MANAGER+4);run("foreign target vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(TARGET+0x3c,0);run("unregistered target vetoes gun",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED_MEMBERS,VEHICLE);run("different approved target does not permit current target",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ENGAGE+0x4c,0);put(ALLOWED+0x4c,0);run("manual override removed member follows stock gun",1,0,0);
    fixture();consent();put(ENGAGE_MEMBERS,TARGET);put(ALLOWED+0x4c,0);run("unmanaged missile preserves prior policy",1,SEAI_ALLOW,1);
    fixture();consent();put(WEAPON+0x4c,107);put(ENGAGE+0x4c,4);run("malformed managed set fails closed for canonical mate",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);g_canonical[0]=TARGET;run("noncanonical actor remains unchanged",1,0,0);
    fixture();consent(1);put(WEAPON+0x4c,107);g_canonical[0]=0;g_canonical[1]=VEHICLE;run("second mate uses second allowed set",1,0,0);
    fixture();consent(1);put(WEAPON+0x4c,107);run("another mates consent cannot leak to first mate",0,0,0);
    fixture();consent(2);put(WEAPON+0x4c,107);g_canonical[0]=0;g_canonical[2]=VEHICLE;run("third mate uses third allowed set",1,0,0);
    fixture();consent();put(WEAPON+0x4c,999);put(ALLOWED+0x4c,0);run("unknown weapon also requires consent",0,0,0);
    fixture();consent();put(WEAPON+0x4c,2);put(ALLOWED+0x4c,0);run("artillery also requires consent",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x4c,0);put(AI+0x38+0x28,0x7fc00000);run("nonfinite native score cannot grant consent",0,0,0);
    fixture();consent();put(WEAPON+0x4c,107);put(ALLOWED+0x4c,0);put(VEHICLE+0x82c,0);run("missing AI table cannot grant consent",0,0,0);
}
static void tests() {
    { SEAI_MissileInput input={{0,0,0},{0,1,0},{0,200,0},{0,0,0}};
      const int ids[8]={124,125,126,127,128,129,130,147};
      for(int i=0;i<8;++i) check(SEAI_EvaluateMissile(ids[i],&input).allow,"direct compiled policy medium range");
      ++g_passed;printf("PASS compiled shared C policy covers all eight squad missile IDs\n"); }
    fixture();run("aligned medium range approved; full registers/flags/x87 preserved",1,SEAI_ALLOW,1);check(g_mount_calls==1,"mount getter not called");check(*(unsigned char*)(MOUNTS+0x138+0x28)==0,"dirty mount not refreshed");
    check(g_find_calls>0 && g_native_fpu_returns>=2,"native x87 boundaries were not exercised");
    ++g_passed;printf("PASS native find/mount receive original x87 state; %u extra native return values isolated from policy\n",g_native_fpu_returns);
    fixture();vec(TARGET+0xbc,0,45,0);run("close Sparrow launch vetoed",0,SEAI_TOO_CLOSE,1);
    fixture();vec(MOUNTS+0x138+0x94+0x10,0,-1,0);run("rearward launcher vetoed",0,SEAI_TARGET_BEHIND,1);
    fixture();vec(MOUNTS+0x138+0x94+0x10,.342020143f,.939692621f,0);run("off-axis launcher vetoed",0,SEAI_NOT_ALIGNED,1);
    fixture();vec(TARGET+0x194,35,0,0);run("crossing target forecast vetoed",0,SEAI_NOT_ALIGNED,1);
    fixture();{ SEAI_MissileProfile p;SEAI_GetMissileProfile(127,&p);float x=35*SEAI_PolicyTravelTime(&p,200);float n=SEAI_POLICY_SQRT(x*x+40000);vec(MOUNTS+0x138+0x94+0x10,x/n,200/n,0);vec(TARGET+0x194,35,0,0); }run("proper launcher lead approved",1,SEAI_ALLOW,1);
    fixture();vec(TARGET+0xbc,0,990,0);vec(TARGET+0x194,0,30,0);run("target forecast outside range vetoed",0,SEAI_FORECAST_OUT_OF_RANGE,1);
    fixture();vec(TARGET+0xbc,0,1001,0);run("beyond source range vetoed",0,SEAI_OUT_OF_RANGE,1);
    fixture();put(WEAPON+0x4c,107);run("gun follows stock decision",1,0,0);check(g_find_calls==1 && g_mount_calls==0,"gun caused missile lookup or mount refresh");
    fixture();put(WEAPON+0x4c,999);run("unknown weapon follows stock decision",1,0,0);
    fixture();put(WEAPON+0x4c,2);run("artillery launcher follows stock decision",1,0,0);
    fixture();put(WEAPON+0x4c,7);run("turret launcher follows stock decision",1,0,0);
    fixture();g_scope_enabled=0;run("absent mission scope follows stock decision",1,0,0);
    fixture();put(MEMBERS,TARGET);run("nonmember actor follows stock decision",1,0,0);
    fixture();g_canonical[0]=TARGET;run("noncanonical actor follows stock decision",1,0,0);
    fixture();put(VEHICLE+0x44,MANAGER+4);run("nonserver manager follows stock decision",1,0,0);
    fixture();real(AI+0x38+0x28,.5f);run("low native score does not invoke gate",1,0,0);check(g_find_calls==0,"low native score caused lookup");
    fixture();put(AI+0x38+0x28,0x7fc00000);run("nonfinite native score follows original path",1,0,0);
    fixture();put(VEHICLE+0x604,0);run("admitted missile with missing target vetoed",0,SEAI_INVALID_STATE,1);
    fixture();real(PROJECTILE+0x60,26);run("unexpected projectile definition vetoed",0,SEAI_INVALID_STATE,1);
    fixture();put(MOUNTS+0x138+0xc8,WEAPON+4);run("mount identity mismatch vetoed",0,SEAI_INVALID_STATE,1);
    fixture();g_keep_dirty=1;run("unrefreshed mount matrix vetoed",0,SEAI_INVALID_STATE,1);
    fixture();put(TARGET+0xbc,0x7fc00000);run("nonfinite target coordinate vetoed",0,SEAI_INVALID_STATE,1);
    fixture();put(TARGET+0x48,0);put(TARGET+0x194,0x7fc00000);run("nonvehicle target ignores unavailable velocity",1,SEAI_ALLOW,1);
    fixture();g_canonical[0]=0;g_canonical[1]=VEHICLE;run("second canonical squad slot has isolated telemetry",1,SEAI_ALLOW,1,1);check(stats()->slots[0].evaluations==0,"slot telemetry leaked");
    fixture();g_canonical[0]=0;g_canonical[2]=VEHICLE;run("third canonical squad slot has isolated telemetry",1,SEAI_ALLOW,1,2);check(stats()->slots[0].evaluations==0 && stats()->slots[1].evaluations==0,"slot telemetry leaked");
    fixture();put(WEAPON+0x4c,124);real(PROJECTILE+0x64,300);real(PROJECTILE+0x6c,800);real(PROJECTILE+0x70,50);vec(TARGET+0xbc,0,52,0);run("Viper family close-range reserve applied",0,SEAI_TOO_CLOSE,1);
    fixture();put(WEAPON+0x4c,147);real(PROJECTILE+0x60,35);real(PROJECTILE+0x6c,3000);real(PROJECTILE+0x70,25);vec(TARGET+0xbc,0,75,0);run("APHID distinct close-range reserve applied",1,SEAI_ALLOW,1);
}
#include "test_precision_native.h"
int main(int argc,char** argv) {
    // Only the appended section is read from the packaged file. No original
    // section, original entry point, DLL loader, or other process is executed.
    check(argc==13,"expected payload carrier, bounds, gate/position/aim hooks and stats");
    U32 raw_offset=strtoul(argv[2],0,0),raw_size=strtoul(argv[3],0,0),va=strtoul(argv[4],0,0);
    g_hook=strtoul(argv[5],0,0);g_stats_address=strtoul(argv[6],0,0);U32 virtual_size=strtoul(argv[7],0,0);
    g_engagement_address=strtoul(argv[8],0,0);
    g_position_hook=strtoul(argv[9],0,0);g_position_address=strtoul(argv[10],0,0);
    g_aim_hook=strtoul(argv[11],0,0);g_aim_stats=strtoul(argv[12],0,0);
    check(g_aim_hook>=va&&g_aim_hook<va+virtual_size&&g_aim_stats>=va&&g_aim_stats+104<=va+virtual_size,"aim entry/stat outside payload");
    check(raw_size>0 && raw_size<=0x100000 && virtual_size<=0x100000,"unexpected section size");
    check(g_hook>=va && g_hook<va+virtual_size && g_stats_address>=va && g_stats_address+sizeof(GateStats)<=va+virtual_size,"entry/stat outside payload");
    check(g_engagement_address>=va && g_engagement_address+sizeof(EngagementStats)<=va+virtual_size,"consent stats outside payload");
    check(g_position_hook>=va&&g_position_hook<va+virtual_size&&g_position_address>=va&&g_position_address+sizeof(PositionStats)<=va+virtual_size,"position entry/stat outside payload");
    map(0x420000,0x10000);map(0x470000,0x10000);map(0x490000,0x10000);map(0x590000,0x10000);map(0x710000,0x10000);map(GAME,0x100000);
    U32 allocation=va&0xffff0000u;U32 bytes=((va-allocation+(virtual_size>raw_size?virtual_size:raw_size))+0xffff)&0xffff0000u;
    map(allocation,bytes);
    FILE* file=0;check(fopen_s(&file,argv[1],"rb")==0,"cannot open payload carrier");
    check(fseek(file,(long)raw_offset,SEEK_SET)==0,"cannot seek payload section");
    check(fread((void*)va,1,raw_size,file)==raw_size,"incomplete payload read");fclose(file);
    check(stats()->magic==0x53454149 && stats()->version==1,"payload stats signature mismatch");
    check(engagement_stats()->magic==0x53454145 && engagement_stats()->version==1,"consent stats signature mismatch");
    jump(0x592428,(void*)fixture_find_stub);jump(0x498740,(void*)fixture_mount_stub);
    jump(0x49cbe0,(void*)fixture_solver_stub);
    jump(0x4287b4,(void*)fixture_strategy_stub);jump(0x42d0c8,(void*)fixture_snipe_stub);continuation(0x42cf66,3);
    continuation(0x47e2bc,1);continuation(0x47e36c,2);FlushInstructionCache(GetCurrentProcess(),0,0);
    __try { tests(); engagement_tests(); position_tests(); aim_tests(); }
    __except(EXCEPTION_EXECUTE_HANDLER) { fprintf(stderr,"FAIL: synthetic payload exception 0x%08lx\n",GetExceptionCode());return 1; }
    printf("NATIVE SELF-TEST: %d passed; exact added payload + private fixtures only; no game execution or live process access.\n",g_passed);
    return 0;
}
