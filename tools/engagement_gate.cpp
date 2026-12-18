// Separate consent test payload. The established missile policy is included
// unchanged; both native callback wrappers retain the game's complete x87 state.
#define gate_decide missile_decide
#define gate_hook missile_hook_unused
#include "missile_gate.cpp"
#undef gate_hook
#undef gate_decide

struct EngagementStats { U32 magic,version,sequence,evaluations,denied,approved,last_slot,last_target; };
extern "C" volatile EngagementStats g_seai_engagement = {0x53454145,1,0,0,0,0,0,0};
typedef char EngagementStatsSize[(sizeof(EngagementStats)==32)?1:-1];
static int engagement_record(int slot,U32 target_id,int allowed) {
    ++g_seai_engagement.sequence; ++g_seai_engagement.evaluations;
    if(allowed) ++g_seai_engagement.approved; else ++g_seai_engagement.denied;
    g_seai_engagement.last_slot=(U32)(slot+1); g_seai_engagement.last_target=target_id;
    ++g_seai_engagement.sequence;
    return allowed;
}

// 1: member; 0: absent member; -1: malformed or foreign set.
static int engagement_member(U32 set,U32 manager,U32 object,U32 maximum) {
    if(!pointer(set) || word(set,0x44)!=manager) return -1;
    U32 count=word(set,0x4c), members=word(set,0x58);
    if(count>maximum || (count && !pointer(members))) return -1;
    for(U32 i=0;i<count;++i) if(word(members,i*4)==object) return 1;
    return 0;
}

#include "position_gate.h"
#include "precision_aim.h"

extern "C" __declspec(noinline) int __cdecl gate_decide(U32 vehicle,U32 weapon,int index,const U8* game_fpu) {
    if(!pointer(vehicle) || !pointer(weapon) || index<0 || index>=12)
        return missile_decide(vehicle,weapon,index,game_fpu);
    U32 ai=word(vehicle,0x82c);
    // Only a known nonfiring stock score can skip consent checks. Unknown or
    // nonfinite diagnostic state must not grant permission to a managed mate.
    if(pointer(ai) && SEAI_PolicyFinite(number(ai,index*0x38+0x28)) && number(ai,index*0x38+0x28)<=0.5f)
        return missile_decide(vehicle,weapon,index,game_fpu);
    U32 manager=word(vehicle,0x44),game=*(U32*)0x714afc;
    if(!pointer(manager) || !pointer(game)) return missile_decide(vehicle,weapon,index,game_fpu);
    U32 context=word(game,0x7c);
    if(!pointer(context) || manager!=context+4) return missile_decide(vehicle,weapon,index,game_fpu);
    U32 managed=find_object(manager,"SEAIEngageManaged",game_fpu);
    if(!managed) return missile_decide(vehicle,weapon,index,game_fpu);
    const char* paths[3]={"PlayerSquad/SquadMate1","PlayerSquad/SquadMate2","PlayerSquad/SquadMate3"};
    const char* allowed_paths[3]={"SEAIEngageAllowed1","SEAIEngageAllowed2","SEAIEngageAllowed3"};
    int slot=-1;
    for(int i=0;i<3;++i) if(find_object(manager,paths[i],game_fpu)==vehicle) { slot=i; break; }
    if(slot<0) return missile_decide(vehicle,weapon,index,game_fpu);
    int membership=engagement_member(managed,manager,vehicle,3);
    if(!membership) return missile_decide(vehicle,weapon,index,game_fpu);
    if(membership<0 || !word(vehicle,0x3c)) return engagement_record(slot,0,0);
    U32 target=word(vehicle,0x604);
    if(!pointer(target) || target==vehicle || word(target,0x44)!=manager || !word(target,0x3c)) return engagement_record(slot,0,0);
    U32 allowed=find_object(manager,allowed_paths[slot],game_fpu);
    if(engagement_member(allowed,manager,target,256)!=1) return engagement_record(slot,word(target,0x3c),0);
    engagement_record(slot,word(target,0x3c),1);
    return missile_decide(vehicle,weapon,index,game_fpu);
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
