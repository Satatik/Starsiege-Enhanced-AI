// Extends the exact-payload private fixture harness. Native solver is a stub:
// verifies ABI, error suppression/restoration, scope, part choice, and x87.
static U32 g_aim_hook,g_aim_stats,g_aim_selector=2,g_solver_selector,g_solver_error,g_solver_weapon,g_solver_vehicle,g_solver_target;
static U32 g_solver_time,g_solver_output,g_solver_calls,g_solver_result=0xaabbcc01;
static unsigned char g_solver_entry[108],g_solver_return[108];
static const U32 DAMAGE=0x200f0000,RECORDS=0x200f1000,GEOMETRY=0x200f2000,GEODATA=0x200f2100;
static const U32 LEVELS=0x200f3000,INDICES=0x200f4000,SHAPE=0x200f5000,OBJECTS=0x200f5100,SHAPEOBJS=0x200f6000;
static const U32 ERRORSTATE=0x200f7000,AIMOUTPUT=0x200f8000;
extern "C" __declspec(naked) void fixture_solver_stub() {
    __asm {
        fnsave g_solver_entry
        frstor g_solver_entry
        mov g_solver_weapon,eax
        mov g_solver_vehicle,edx
        mov g_solver_target,ecx
        mov edx,[eax+01cch]
        mov g_solver_error,edx
        mov ecx,[esp+4]
        mov g_solver_selector,ecx
        mov ecx,[esp+8]
        mov g_solver_time,ecx
        mov ecx,[esp+12]
        mov g_solver_output,ecx
        mov dword ptr [ecx],03f800000h
        mov dword ptr [ecx+4],040000000h
        mov dword ptr [ecx+8],040400000h
        inc g_solver_calls
        fld1
        fnsave g_solver_return
        frstor g_solver_return
        mov eax,g_solver_result
        ret 12
    }
}
extern "C" __declspec(naked) void invoke_aim() {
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
        push AIMOUTPUT
        push 03f000000h
        push g_aim_selector
        mov eax,WEAPON
        mov edx,VEHICLE
        mov ecx,TARGET
        mov ebx,044444444h
        mov esi,055555555h
        mov edi,066666666h
        mov ebp,077777777h
        call dword ptr [g_aim_hook]
        mov g_after_eax,eax
        mov g_after_ebx,ebx
        mov g_after_ecx,ecx
        mov g_after_edx,edx
        mov g_after_esi,esi
        mov g_after_edi,edi
        mov g_after_ebp,ebp
        mov g_after_esp,esp
        fnsave g_after_fpu
        frstor g_outer_fpu
        pop edi
        pop esi
        pop ebx
        pop ebp
        ret
    }
}
static void aim_fixture() {
    fixture();g_aim_selector=2;g_solver_calls=0;g_solver_result=0xaabbcc01;
    memset((void*)(g_aim_stats+8),0,96);
    put(WEAPON+0x4c,107);put(WEAPON+0x1cc,ERRORSTATE);
    put(VEHICLE+0x48,0x10200);put(TARGET+0x48,0x10200);put(VEHICLE+0x5d8,0x80);
    put(VEHICLE+0x204,VEHDEF);put(TARGET+0x204,VEHDEF+0x400);
    put(TARGET,VTABLE+0x200);put(VTABLE+0x200+0x11c,0x4a55e8);
    put(VEHDEF+0x400+0x180,GEOMETRY);put(TARGET+0x594,SHAPE);
    put(TARGET+0x25c,3);put(TARGET+0x260,3);put(TARGET+0x268,DAMAGE);
    put(GEOMETRY,4);put(GEOMETRY+12,GEODATA);put(SHAPE+0x48,4);put(SHAPE+0x54,OBJECTS);
    for(U32 i=0;i<4;++i) {
        put(GEODATA+i*4,LEVELS+i*16);put(LEVELS+i*16,1);put(LEVELS+i*16+12,INDICES+i*4);put(INDICES+i*4,i);
        put(OBJECTS+i*4,SHAPEOBJS+i*0x80);put(SHAPEOBJS+i*0x80+0x28,1);
    }
    for(U32 j=0;j<3;++j) {
        put(DAMAGE+j*4,RECORDS+j*0x100);put(RECORDS+j*0x100,j==0?0:j+1);
        real(RECORDS+j*0x100+0x18,100);real(RECORDS+j*0x100+0x1c,j==0?60.0f:j==1?25.0f:80.0f);
    }
}
static void aim_run(const char* name,int precision,int part,int slot=0) {
    U32 saved=*(U32*)(WEAPON+0x1cc);
    invoke_aim();
    check(g_solver_calls==1,"aim must call native solver exactly once");
    check(g_solver_error==(precision?0:saved),name);
    check(*(U32*)(WEAPON+0x1cc)==saved,"aim error pointer not restored");
    check(g_solver_selector==(part>=0?(U32)(-1-part):g_aim_selector),"wrong native body-part selector");
    check(g_solver_weapon==WEAPON&&g_solver_vehicle==VEHICLE&&g_solver_target==TARGET,"native solver register arguments changed");
    check(g_solver_time==0x3f000000&&g_solver_output==AIMOUTPUT,"native solver stack arguments changed");
    check(*(float*)AIMOUTPUT==1&&*(float*)(AIMOUTPUT+4)==2&&*(float*)(AIMOUTPUT+8)==3,"native output discarded");
    check(g_after_eax==g_solver_result&&g_before_esp==g_after_esp,"native result or RET 12 stack damaged");
    check(g_after_edx==VEHICLE&&g_after_ecx==TARGET&&g_after_ebx==0x44444444&&g_after_esi==0x55555555&&g_after_edi==0x66666666&&g_after_ebp==0x77777777,"aim wrapper registers damaged");
    check(!memcmp(g_before_fpu,g_solver_entry,108)&&!memcmp(g_solver_return,g_after_fpu,108)&&!g_find_fpu_mismatch,"aim native x87 boundary damaged");
    check(*(U32*)(g_aim_stats+12)==(U32)precision,"aim telemetry scope mismatch");
    if(precision) check(*(U32*)(g_aim_stats+32+slot*24)==VEHICLE&&*(U32*)(g_aim_stats+40+slot*24)==(U32)part,"aim per-slot telemetry mismatch");
    check(*(U32*)(WEAPON+0x1a0)==10&&*(U32*)(VEHICLE+0x604)==TARGET,"aim changed ammo or attack target");
    ++g_passed;printf("PASS %s\n",name);
}
static void aim_tests() {
    aim_fixture();aim_run("precision gun suppresses error, selects damaged pod, restores full native ABI",1,2);
    aim_fixture();real(RECORDS+0x1c,20);aim_run("damaged critical body preferred",1,0);
    aim_fixture();real(RECORDS+0x11c,0);aim_run("destroyed component excluded",1,0);
    aim_fixture();for(U32 i=0;i<3;++i)real(RECORDS+i*0x100+0x1c,100);aim_run("undamaged target keeps stock aim point",1,-1);
    aim_fixture();put(WEAPON+0x4c,127);aim_run("missile keeps established target point with precise lead",1,-1);
    aim_fixture();put(WEAPON+0x4c,999);aim_run("unknown weapon retains stock target point",1,-1);
    aim_fixture();put(SCOPE+0x44,MANAGER+4);aim_run("foreign mission scope excluded",0,-1);
    aim_fixture();consent();put(ENGAGE+0x4c,4);aim_run("malformed managed set excluded",0,-1);
    aim_fixture();g_scope_enabled=0;aim_run("no mission scope leaves native aim unchanged",0,-1);
    aim_fixture();g_canonical[0]=TARGET;aim_run("enemy and noncanonical actors unchanged",0,-1);
    aim_fixture();put(MEMBERS,TARGET);aim_run("script takeover removes accuracy boost",0,-1);
    aim_fixture();put(VEHICLE+0x750,0x08000000);aim_run("hold fire does not receive precision override",0,-1);
    aim_fixture();put(VEHICLE+0x5d8,0);aim_run("occluded target keeps stock tracking",0,-1);
    aim_fixture();consent();put(ALLOWED+0x4c,0);aim_run("unapproved automatic contact keeps stock tracking",0,-1);
    aim_fixture();consent();aim_run("approved automatic target receives precision",1,2);
    aim_fixture();consent();put(ENGAGE+0x4c,0);aim_run("explicit player attack still receives precision",1,2);
    aim_fixture();g_canonical[0]=0;g_canonical[1]=VEHICLE;aim_run("precision second squad slot",1,2,1);
    aim_fixture();g_canonical[0]=0;g_canonical[2]=VEHICLE;aim_run("precision third squad slot",1,2,2);
    aim_fixture();put(TARGET+0x44,MANAGER+4);aim_run("foreign manager target unchanged",0,-1);
    aim_fixture();put(TARGET+0x10,1);aim_run("deleted target unchanged",0,-1);
    aim_fixture();put(MOUNTS+0x138+0xc8,0);aim_run("weapon ownership mismatch unchanged",0,-1);
    aim_fixture();*(unsigned char*)(VEHDEF+0x110)=1;aim_run("scripted artillery unchanged",0,-1);
    aim_fixture();put(TARGET+0x48,0x10000);aim_run("structure gets precision without vehicle component reads",1,-1);
    aim_fixture();put(VTABLE+0x200+0x11c,0x123456);aim_run("unknown component selector uses stock point",1,-1);
    aim_fixture();put(TARGET+0x25c,129);aim_run("oversized damage vector uses stock point",1,-1);
    aim_fixture();put(RECORDS+0x11c,0x7fc00000);aim_run("nonfinite health uses stock point",1,-1);
    aim_fixture();put(RECORDS+0x100,0);aim_run("duplicate body ID uses stock point",1,-1);
    aim_fixture();put(GEOMETRY,0);aim_run("missing component geometry uses stock point",1,-1);
    aim_fixture();put(INDICES+8,9999);aim_run("invalid body geometry index excluded",1,0);
    aim_fixture();put(TARGET+0x260,1);aim_run("invalid damage capacity uses stock point",1,-1);
    aim_fixture();real(RECORDS+0x11c,101);aim_run("invalid component health uses stock point",1,-1);
    aim_fixture();put(SHAPEOBJS+2*0x80+0x28,0);aim_run("missing destroyed shape excluded",1,0);
    aim_fixture();put(RECORDS+0x100,100);aim_run("internal equipment excluded",1,0);
    aim_fixture();put(TARGET+0x660,13);put(VTABLE+0x200+0x11c,0x435274);put(RECORDS,13);put(RECORDS+0x100,15);put(RECORDS+0x200,16);aim_run("tank uses actual body IDs not vector indices",1,15);
    aim_fixture();put(TARGET+0x660,36);put(VTABLE+0x200+0x11c,0x43d820);put(RECORDS,36);put(RECORDS+0x100,38);put(RECORDS+0x200,39);aim_run("flyer uses actual body IDs",1,38);
    aim_fixture();g_solver_result=0xaabbcc00;aim_run("native solver failure is preserved",1,2);
    aim_fixture();put(WEAPON+0x1cc,0);aim_run("absent error state remains absent",1,2);
}
