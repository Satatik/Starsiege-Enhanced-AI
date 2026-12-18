// Exact 1.004 AI tracking call only (0x47dae0). See docs/precision-aim.md.
// No pilot definitions, enemy aim, projectile physics or firing permissions change.
struct AimSlotStats { U32 vehicle,target,part,evaluations,precision,weak; };
struct AimStats { U32 magic,version,sequence,evaluations,precision,weak,reserved0,reserved1; AimSlotStats slots[3]; };
extern "C" volatile AimStats g_seai_aim={0x53454141,1,0,0,0,0,0,0};
typedef char AimStatsSize[(sizeof(AimStats)==104)?1:-1];

static int aim_slot(U32 vehicle,U32 weapon,U32 target,const U8* fpu) {
    if(!pointer(vehicle)||!pointer(weapon)||!pointer(target)||target==vehicle) return -1;
    U32 manager=word(vehicle,0x44),game=*(U32*)0x714afc;
    if(!pointer(manager)||!pointer(game)) return -1;
    U32 context=word(game,0x7c);
    if(!pointer(context)||manager!=context+4||word(target,0x44)!=manager) return -1;
    if(!word(vehicle,0x3c)||!word(target,0x3c)||(word(vehicle,0x10)&3)||(word(target,0x10)&3)) return -1;
    if(!(word(vehicle,0x48)&0x200)||!(word(target,0x48)&0x10000)
        ||word(vehicle,0x604)!=target||!(word(vehicle,0x5d8)&0x80)||(word(vehicle,0x750)&0x08000000)) return -1;
    U32 definition=word(vehicle,0x204);
    if(!pointer(definition)||*(U8*)(definition+0x110)) return -1; // scripted artillery
    U32 array=word(vehicle,0x318);
    if(!pointer(array)) return -1;
    U32 count=word(array,0x60),mounts=word(array,0x6c);
    if(!count||count>12||!pointer(mounts)) return -1;
    int mounted=0;for(U32 i=0;i<count;++i) if(word(mounts+i*0x138,0xc8)==weapon) mounted=1;
    if(!mounted) return -1;
    const char* names[3]={"PlayerSquad/SquadMate1","PlayerSquad/SquadMate2","PlayerSquad/SquadMate3"};
    const char* allowed[3]={"SEAIEngageAllowed1","SEAIEngageAllowed2","SEAIEngageAllowed3"};
    int slot=-1;for(int j=0;j<3;++j) if(find_object(manager,names[j],fpu)==vehicle){slot=j;break;}
    if(slot<0||engagement_member(find_object(manager,"SEAIMissileScope",fpu),manager,vehicle,3)!=1) return -1;
    U32 managed=find_object(manager,"SEAIEngageManaged",fpu);
    if(managed) {
        int member=engagement_member(managed,manager,vehicle,3);
        if(member<0||(member==1&&engagement_member(find_object(manager,allowed[slot],fpu),manager,target,256)!=1)) return -1;
    }
    return slot;
}

// Native negative selector means -(external body-part ID+1), NOT a damage
// vector index. The three shipped vehicle thunks preserve negative selectors.
static int aim_part(U32 target) {
    if(!(word(target,0x48)&0x200)) return -1;
    U32 vt=word(target,0),definition=word(target,0x204);
    if(!pointer(vt)||!pointer(definition)) return -1;
    U32 selector=word(vt,0x11c);
    if(selector!=0x4a55e8&&selector!=0x435274&&selector!=0x43d820) return -1;
    U32 geometry=word(definition,0x180),shape=word(target,0x594),base=word(target,0x660);
    if(!pointer(geometry)||!pointer(shape)||base>50) return -1;
    U32 geoCount=word(geometry,0),geoData=word(geometry,12),objects=word(shape,0x54),objectCount=word(shape,0x48);
    if(!geoCount||geoCount>51||!pointer(geoData)||!pointer(objects)||!objectCount||objectCount>2048) return -1;
    U32 count=word(target,0x25c),capacity=word(target,0x260),data=word(target,0x268);
    if(!count||count>128||capacity<count||capacity>4096||!pointer(data)) return -1;
    U32 seen[51];for(int z=0;z<51;++z) seen[z]=0;
    float best=2;int selected=-1;
    for(U32 i=0;i<count;++i) {
        U32 record=word(data,i*4);if(!pointer(record)) return -1;
        U32 part=word(record,0);if(part>50) continue;
        if(seen[part]) return -1;seen[part]=1;
        float maximum=number(record,0x18),hp=number(record,0x1c);
        if(!SEAI_PolicyFinite(maximum)||!SEAI_PolicyFinite(hp)||maximum<=0||maximum>10000000||hp<0||hp>maximum*1.00001f) return -1;
        if(hp<=0||hp>=maximum*.98f||part<base||part-base>=geoCount) continue;
        U32 levels=word(geoData,(part-base)*4);if(!pointer(levels)) continue;
        U32 levelsCount=word(levels,0),indices=word(levels,12);
        if(!levelsCount||levelsCount>64||!pointer(indices)) continue;
        U32 index=word(indices,(levelsCount-1)*4);if(index>=objectCount) continue;
        U32 object=word(objects,index*4);if(!pointer(object)||!word(object,0x28)) continue;
        float score=hp/maximum;
        if(part==0||part==1||part==13||part==14||part==36||part==37) score-=.15f;
        if(score<best){best=score;selected=(int)part;}
    }
    return selected;
}

extern "C" __declspec(noinline) U32 __cdecl aim_dispatch(U32 weapon,U32 vehicle,U32 target,
    U32 selector,U32 time,U32 output,U8* game_fpu) {
    int slot=aim_slot(vehicle,weapon,target,game_fpu),part=-1;
    U32 original_error=0;
    if(slot>=0) {
        // Stock datweapon.cs IDs 101..121 are the fitted direct-fire guns.
        // Missiles, anti-missile systems and unknown weapons keep their point.
        U32 weapon_id=word(weapon,0x4c);
        if(weapon_id>=101&&weapon_id<=121) part=aim_part(target);
        if(part>=0) selector=(U32)(-1-part);
        original_error=word(weapon,0x1cc);
        *(U32*)(weapon+0x1cc)=0;
    }
    U32 result;U8 policy_fpu[108];
    __asm {
        fnsave policy_fpu
        mov eax,game_fpu
        frstor [eax]
        push output
        push time
        push selector
        mov eax,weapon
        mov edx,vehicle
        mov ecx,target
        mov ebx,049cbe0h
        call ebx
        mov result,eax
        mov eax,game_fpu
        fnsave [eax]
        frstor policy_fpu
    }
    if(slot>=0) {
        *(U32*)(weapon+0x1cc)=original_error;
        ++g_seai_aim.sequence;++g_seai_aim.evaluations;++g_seai_aim.precision;
        volatile AimSlotStats* s=&g_seai_aim.slots[slot];
        if(s->vehicle!=vehicle){s->evaluations=0;s->precision=0;s->weak=0;}
        s->vehicle=vehicle;s->target=word(target,0x3c);s->part=(U32)part;
        ++s->evaluations;++s->precision;
        if(part>=0){++s->weak;++g_seai_aim.weak;}
        ++g_seai_aim.sequence;
    }
    return result;
}

// Same Borland register ABI and RET 12 as the replaced CALL. Preserve native
// returned x87 environment, not just the control word; retain EAX/AL success.
extern "C" __declspec(naked) void aim_hook() {
    __asm {
        pushfd
        pushad
        sub esp,108
        fnsave [esp]
        mov ebp,esp
        push ebp
        push dword ptr [ebp+156]
        push dword ptr [ebp+152]
        push dword ptr [ebp+148]
        push ecx
        push edx
        push eax
        call aim_dispatch
        add esp,28
        mov [esp+136],eax
        frstor [esp]
        add esp,108
        popad
        popfd
        ret 12
    }
}
