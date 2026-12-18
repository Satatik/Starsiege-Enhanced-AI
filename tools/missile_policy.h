#ifndef SEAI_MISSILE_POLICY_H
#define SEAI_MISSILE_POLICY_H
/* Conservative veto, not a complete flight simulation. CRT-free x86 MSVC.
   Caller must supply a fresh mount matrix and admitted squadmate/target state.
   Native readiness, lock, ammunition and stock weapon behavior remain upstream.
   Keep formulas/reasons synchronized with missile_launch_policy.py. */

typedef struct SEAI_Vec3 { float x, y, z; } SEAI_Vec3;
typedef struct SEAI_MissileInput {
    SEAI_Vec3 muzzle, forward, target, target_velocity;
} SEAI_MissileInput;
typedef struct SEAI_MissileDecision {
    int allow, reason;
    float range, predicted_range, flight_time, minimum_safe_range, alignment_cos, required_cos;
} SEAI_MissileDecision;
typedef struct SEAI_MissileProfile {
    float initial_speed, terminal_speed, acceleration, maximum_range, stock_minimum_range;
    float reserve_seconds, required_cos;
} SEAI_MissileProfile;

enum SEAI_MissileReason {
    SEAI_ALLOW=0, SEAI_OUTSIDE_SCOPE=1, SEAI_INVALID_STATE=2, SEAI_TOO_CLOSE=3,
    SEAI_OUT_OF_RANGE=4, SEAI_TARGET_BEHIND=5, SEAI_FORECAST_OUT_OF_RANGE=6,
    SEAI_NOT_ALIGNED=7
};

#ifndef SEAI_POLICY_SQRT
static float SEAI_PolicySqrt(float value) {
    float result;
    __asm { fld value }
    __asm { fsqrt }
    __asm { fstp result }
    return result;
}
#define SEAI_POLICY_SQRT SEAI_PolicySqrt
#endif

static int SEAI_PolicyFinite(float value) {
    union { float f; unsigned int bits; } u;
    u.f=value;
    return (u.bits & 0x7f800000u) != 0x7f800000u;
}
static int SEAI_PolicyVector(SEAI_Vec3 v) {
    return SEAI_PolicyFinite(v.x) && SEAI_PolicyFinite(v.y) && SEAI_PolicyFinite(v.z)
        && v.x>=-10000000.0f && v.x<=10000000.0f
        && v.y>=-10000000.0f && v.y<=10000000.0f
        && v.z>=-10000000.0f && v.z<=10000000.0f;
}
static float SEAI_PolicyDot(SEAI_Vec3 a, SEAI_Vec3 b) {
    return a.x*b.x+a.y*b.y+a.z*b.z;
}
static int SEAI_GetMissileProfile(int weapon_id, SEAI_MissileProfile *p) {
    p->acceleration=50.0f; p->reserve_seconds=1.5f; p->required_cos=0.984807753012208f;
    switch(weapon_id) {
    case 124: case 125:
        p->initial_speed=25; p->terminal_speed=300; p->maximum_range=800; p->stock_minimum_range=50; break;
    case 126: case 127:
        p->initial_speed=25; p->terminal_speed=400; p->maximum_range=1000; p->stock_minimum_range=20; break;
    case 128:
        p->initial_speed=50; p->terminal_speed=450; p->maximum_range=800; p->stock_minimum_range=35; break;
    case 129:
        p->initial_speed=50; p->terminal_speed=400; p->maximum_range=1200; p->stock_minimum_range=25;
        p->required_cos=0.978147600733806f; break;
    case 130:
        p->initial_speed=50; p->terminal_speed=500; p->maximum_range=750; p->stock_minimum_range=40;
        p->reserve_seconds=1.0f; p->required_cos=0.951056516295154f; break;
    case 147:
        p->initial_speed=35; p->terminal_speed=400; p->maximum_range=3000; p->stock_minimum_range=25;
        p->reserve_seconds=1.0f; p->required_cos=0.951056516295154f; break;
    default: return 0; /* Includes AML, turret launcher, guns and unknown IDs. */
    }
    return 1;
}
static float SEAI_PolicyTravelTime(const SEAI_MissileProfile *p, float distance) {
    float t_accel=(p->terminal_speed-p->initial_speed)/p->acceleration;
    float d_accel=p->initial_speed*t_accel+0.5f*p->acceleration*t_accel*t_accel;
    if(distance<=d_accel)
        return 2.0f*distance/(SEAI_POLICY_SQRT(p->initial_speed*p->initial_speed+
            2.0f*p->acceleration*distance)+p->initial_speed);
    return t_accel+(distance-d_accel)/p->terminal_speed;
}
static SEAI_MissileDecision SEAI_EvaluateMissile(int weapon_id, const SEAI_MissileInput *in) {
    SEAI_MissileDecision r;
    SEAI_MissileProfile p;
    SEAI_Vec3 relative, predicted;
    float f2, reserve_distance;
    r.allow=0; r.reason=SEAI_INVALID_STATE;
    r.range=0; r.predicted_range=0; r.flight_time=0; r.minimum_safe_range=0;
    r.alignment_cos=0; r.required_cos=0;
    if(!SEAI_GetMissileProfile(weapon_id,&p)) { r.allow=1; r.reason=SEAI_OUTSIDE_SCOPE; return r; }
    r.minimum_safe_range=2.0f*p.stock_minimum_range;
    reserve_distance=p.initial_speed*p.reserve_seconds+0.5f*p.acceleration*p.reserve_seconds*p.reserve_seconds;
    if(reserve_distance>r.minimum_safe_range) r.minimum_safe_range=reserve_distance;
    r.required_cos=p.required_cos;
    if(!in || !SEAI_PolicyVector(in->muzzle) || !SEAI_PolicyVector(in->forward)
        || !SEAI_PolicyVector(in->target) || !SEAI_PolicyVector(in->target_velocity)) return r;
    f2=SEAI_PolicyDot(in->forward,in->forward);
    if(f2<0.25f || f2>4.0f) return r;
    relative.x=in->target.x-in->muzzle.x;
    relative.y=in->target.y-in->muzzle.y;
    relative.z=in->target.z-in->muzzle.z;
    r.range=SEAI_POLICY_SQRT(SEAI_PolicyDot(relative,relative));
    if(r.range<=r.minimum_safe_range) { r.reason=SEAI_TOO_CLOSE; return r; }
    if(r.range>p.maximum_range) { r.reason=SEAI_OUT_OF_RANGE; return r; }
    if(SEAI_PolicyDot(in->forward,relative)<=0.0f) { r.reason=SEAI_TARGET_BEHIND; return r; }
    r.flight_time=SEAI_PolicyTravelTime(&p,r.range);
    if(!SEAI_PolicyFinite(r.flight_time) || r.flight_time<=0.0f || r.flight_time>30.0f) return r;
    predicted.x=relative.x+in->target_velocity.x*r.flight_time;
    predicted.y=relative.y+in->target_velocity.y*r.flight_time;
    predicted.z=relative.z+in->target_velocity.z*r.flight_time;
    r.predicted_range=SEAI_POLICY_SQRT(SEAI_PolicyDot(predicted,predicted));
    if(!SEAI_PolicyFinite(r.predicted_range) || r.predicted_range<=0.001f) return r;
    if(r.predicted_range>p.maximum_range) { r.reason=SEAI_FORECAST_OUT_OF_RANGE; return r; }
    r.alignment_cos=SEAI_PolicyDot(in->forward,predicted)/(SEAI_POLICY_SQRT(f2)*r.predicted_range);
    if(!SEAI_PolicyFinite(r.alignment_cos)) return r;
    if(r.alignment_cos<r.required_cos) { r.reason=SEAI_NOT_ALIGNED; return r; }
    r.allow=1; r.reason=SEAI_ALLOW; return r;
}
#endif
