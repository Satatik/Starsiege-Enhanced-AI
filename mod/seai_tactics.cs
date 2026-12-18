// SEAI 0.8. Recruited-squadmate tactical controller, HA3/HA4 integration.
// All native mutations are centralized in SEAIWorld::apply.
$SEAI::active = false;
$SEAI::generation++;

function SEAI::log(%text)
{
   SEAIHA3::log("event=tactics " @ %text);
}

function SEAI::clearSlot(%slot)
{
   $SEAI::serial[%slot]++;
   $SEAI::mode[%slot] = "auto";
   $SEAI::manualHold[%slot] = false;
   $SEAI::safetyHold[%slot] = false;
   $SEAI::candidate[%slot] = 0;
   $SEAI::assigned[%slot] = 0;
   $SEAI::assignedDead[%slot] = false;
   $SEAI::stillTicks[%slot] = 0;
   $SEAI::cooldown[%slot] = 0;
   $SEAI::retries[%slot] = 0;
   $SEAI::havePosition[%slot] = false;
   $SEAI::suspended[%slot] = false;
   $SEAI::lastAction[%slot] = "none";
}

function SEAI::start()
{
   SEAIWorld::disableMissileScope();
   $SEAI::active = false;
   $SEAI::generation++;
   $SEAI::clock = 0;
   $SEAI::threat = 0;
   $SEAI::threatTick = -100;
   if (!$SEAIConfig::Enabled || !SEAIHA3::validContext())
      return;
   $SEAI::active = true;
   for (%slot = 1; %slot <= 3; %slot++)
   {
      $SEAI::id[%slot] = $SEAIHA3::mate[%slot];
      SEAI::clearSlot(%slot);
      SEAIShield::reset(%slot);
      if (SEAIWorld::valid(%slot))
         SEAIWorld::loadout(%slot);
      if ($SEAIConfig::SmoothMovement && SEAIWorld::valid(%slot))
         SEAIWorld::apply(%slot, "smooth", 0);
   }
   SEAIEngage::start();
   SEAIWorld::enableMissileScope();
   SEAI::log("action=start version=0.8.1 mode=" @ $SEAIConfig::Mode);
   schedule("SEAI::tick(" @ $SEAI::generation @ ");", 1);
}

function SEAI::stop(%reason)
{
   SEAIEngage::stop();
   SEAIWorld::disableMissileScope();
   for (%slot = 1; %slot <= 3; %slot++)
      SEAIShield::release(%slot);
   if ($SEAI::active)
      SEAI::log("action=stop reason=" @ %reason);
   $SEAI::active = false;
   $SEAI::generation++;
}

// A SimSet scopes the optional native gate without changing group ownership.
// MissionCleanup owns the set; members remain in their stock PlayerSquad.
function SEAIWorld::enableMissileScope()
{
   if (!$SEAI::active || $SEAIConfig::Mode != "enhanced" || !SEAIHA3::validContext())
      return;
   if ($SEAIHA3::mission != "HA3" && $SEAIHA3::mission != "HA4")
      return;
   if (getObjectId("SEAIMissileScope") > 0)
   {
      SEAI::log("action=missile_scope_rejected reason=name_in_use");
      return;
   }
   newObject("SEAIMissileScope", "SimSet");
   %scope = getObjectId("SEAIMissileScope");
   if (%scope <= 0 || !isObject(%scope))
      return;
   $SEAI::missileScope = %scope;
   $SEAI::missileCleanup = $SEAIHA3::cleanupGroup;
   addToSet($SEAI::missileCleanup, %scope);
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if (SEAIWorld::valid(%slot))
         addToSet(%scope, $SEAI::id[%slot]);
   }
   SEAI::log("action=missile_scope_ready id=" @ %scope);
}

function SEAIWorld::disableMissileScope()
{
   %scope = $SEAI::missileScope;
   %cleanup = $SEAI::missileCleanup;
   if (%scope > 0 && %cleanup > 0 && isObject(%scope) && isObject(%cleanup))
   {
      if (getObjectId("MissionCleanup") == %cleanup && getObjectId("SEAIMissileScope") == %scope)
         deleteObject(%scope);
   }
   $SEAI::missileScope = 0;
   $SEAI::missileCleanup = 0;
}

// A command cancels pending automation for the recipient before stock handling.
function SEAI::command(%slot, %name, %candidate)
{
   $SEAI::serial[%slot]++;
   $SEAI::candidate[%slot] = 0;
   $SEAI::assigned[%slot] = 0;
   $SEAI::assignedDead[%slot] = false;
   $SEAI::stillTicks[%slot] = 0;
   $SEAI::retries[%slot] = 0;
   $SEAI::cooldown[%slot] = $SEAI::clock + 3;
   if (%name == "hold_fire")
   {
      $SEAI::manualHold[%slot] = true;
      $SEAI::safetyHold[%slot] = false;
      return;
   }
   if (%name == "fire_at_will")
   {
      $SEAI::manualHold[%slot] = false;
      // Stock handler releases fire now; the next poll can reapply safety.
      $SEAI::safetyHold[%slot] = false;
      return;
   }
   $SEAI::mode[%slot] = %name;
   if (%name == "attack" && %candidate > 0)
      $SEAI::candidate[%slot] = %candidate;
}

function SEAI::onOrder(%name, %recipient, %rawTarget)
{
   if (!$SEAI::active || !SEAIHA3::validContext())
      return;
   %recipientId = getObjectId(%recipient);
   %all = (%recipientId == $SEAIHA3::squadGroup);
   %candidate = 0;
   if (%name == "attack" && %rawTarget > 0)
   {
      %candidate = getCurrentTargetID($SEAIHA3::player);
      if (%candidate != getTargetId($SEAIHA3::player))
         %candidate = 0;
   }
   %matched = false;
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if (SEAIWorld::member(%slot) && (%all || %recipientId == $SEAI::id[%slot]))
      {
         %matched = true;
         if (%name != "hold_fire" && %name != "fire_at_will")
            $SEAI::suspended[%slot] = false;
         SEAI::command(%slot, %name, %candidate);
         if (%name == "attack")
            schedule("SEAI::confirm(" @ $SEAI::generation @ "," @ %slot @ "," @
               $SEAI::serial[%slot] @ ");", 0.5);
      }
   }
   if (!%matched)
   {
      // Unknown recipient semantics must never allow stale autonomous actions.
      for (%slot = 1; %slot <= 3; %slot++)
         SEAI::command(%slot, "unknown", 0);
   }
   SEAIEngage::onOrder();
}

function SEAI::confirmTarget(%slot, %serial, %actual)
{
   if (%serial != $SEAI::serial[%slot] || $SEAI::mode[%slot] != "attack")
      return false;
   if ($SEAI::candidate[%slot] <= 0 || %actual != $SEAI::candidate[%slot])
      return false;
   $SEAI::assigned[%slot] = %actual;
   return true;
}

function SEAI::confirm(%generation, %slot, %serial)
{
   if (!$SEAI::active || %generation != $SEAI::generation || !SEAIWorld::valid(%slot))
      return;
   if (SEAI::confirmTarget(%slot, %serial, getTargetId($SEAI::id[%slot])))
      SEAI::log("action=confirmed slot=" @ %slot @ " target=" @ $SEAI::assigned[%slot]);
}

function SEAI::destroyed(%id)
{
   if (!$SEAI::active)
      return;
   SEAIShield::destroyed(%id);
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if ($SEAI::id[%slot] == %id)
      {
         $SEAI::suspended[%slot] = true;
         $SEAI::serial[%slot]++;
      }
      if ($SEAI::assigned[%slot] > 0 && $SEAI::assigned[%slot] == %id)
      {
         $SEAI::assignedDead[%slot] = true;
         $SEAI::stillTicks[%slot] = 0;
         $SEAI::cooldown[%slot] = $SEAI::clock + $SEAIConfig::QuietSeconds;
      }
   }
   if ($SEAI::threat == %id)
      $SEAI::threat = 0;
}

function SEAI::suspend(%slot)
{
   $SEAI::suspended[%slot] = true;
   $SEAI::serial[%slot]++;
   $SEAI::assigned[%slot] = 0;
   $SEAI::candidate[%slot] = 0;
}

function SEAI::onScriptedArrival(%id)
{
   if (!$SEAI::active)
      return;
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if ($SEAI::id[%slot] == %id && SEAIWorld::valid(%slot))
      {
         if ($SEAI::safetyHold[%slot] && !$SEAI::manualHold[%slot])
            SEAIWorld::apply(%slot, "release_fire", 0);
         $SEAI::safetyHold[%slot] = false;
         SEAIShield::release(%slot);
         SEAI::suspend(%slot);
         SEAI::log("action=yield_to_mission slot=" @ %slot);
      }
   }
}

// Distance from ally center to the open shooter-target segment, squared.
// This is a conservative center-line approximation, not an engine raycast.
function SEAI::blocksSegment(%sx, %sy, %sz, %tx, %ty, %tz, %ax, %ay, %az, %radius)
{
   %dx = %tx - %sx;
   %dy = %ty - %sy;
   %dz = %tz - %sz;
   %length2 = %dx * %dx + %dy * %dy + %dz * %dz;
   if (%length2 < 1)
      return false;
   %u = ((%ax - %sx) * %dx + (%ay - %sy) * %dy + (%az - %sz) * %dz) / %length2;
   if (%u <= 0 || %u >= 1)
      return false;
   %ex = %ax - (%sx + %u * %dx);
   %ey = %ay - (%sy + %u * %dy);
   %ez = %az - (%sz + %u * %dz);
   return (%ex * %ex + %ey * %ey + %ez * %ez <= %radius * %radius);
}

// Target-center approximation with an estimated friendly hull margin.
// Zero/unknown blast radii never acquire a blast hold from the margin alone.
function SEAI::blastUnsafe(%distance, %blast, %margin)
{
   return (%blast > 0 && %distance <= %blast + %margin);
}

// State/utility arbitration uses observations supplied by the world adapter.
// Fire safety is evaluated before movement; explicit destination orders stay put.
function SEAI::decide(%slot, %target, %distance, %blocked, %assist)
{
   if ($SEAI::suspended[%slot])
      return "none";
   if ($SEAIConfig::FriendlyFireAvoidance && !$SEAI::manualHold[%slot])
   {
      if (%blocked && !$SEAI::safetyHold[%slot])
         return "hold_fire";
      if (!%blocked && $SEAI::safetyHold[%slot])
         return "release_fire";
   }
   // Fire safety still runs above; automatic recovery/assist must not replace
   // the survival controller's formation or stationary defensive movement.
   if (($SEAISurvival::protecting[%slot] || $SEAILane::active[%slot]) && $SEAI::mode[%slot] == "auto")
      return "none";
   if ($SEAI::clock < $SEAI::cooldown[%slot] || %target > 0)
      return "none";
   if ($SEAIConfig::PostKillRegroup && $SEAI::mode[%slot] == "attack" &&
       $SEAI::assignedDead[%slot] && %distance > $SEAIConfig::RegroupDistance &&
       $SEAI::stillTicks[%slot] >= $SEAIConfig::StuckSeconds)
      return "regroup";
   if ($SEAIConfig::FollowRecovery &&
       ($SEAI::mode[%slot] == "join" || $SEAI::mode[%slot] == "auto") &&
       %distance > $SEAIConfig::RegroupDistance &&
       $SEAI::stillTicks[%slot] >= $SEAIConfig::StuckSeconds &&
       $SEAI::retries[%slot] < $SEAIConfig::MaxRecoveryRetries)
      return "recover_follow";
   // Explicit Join/Halt/Guard/Nav/Attack are never replaced by protection.
   if ($SEAIConfig::ProtectPlayer && $SEAI::mode[%slot] == "auto" &&
       !$SEAI::manualHold[%slot] && %assist > 0)
      return "assist";
   return "none";
}

function SEAI::commit(%slot, %action)
{
   if (%action == "hold_fire")
      $SEAI::safetyHold[%slot] = true;
   if (%action == "release_fire")
      $SEAI::safetyHold[%slot] = false;
   if (%action == "regroup")
   {
      $SEAI::mode[%slot] = "join";
      $SEAI::assigned[%slot] = 0;
      $SEAI::assignedDead[%slot] = false;
   }
   if (%action == "regroup" || %action == "recover_follow" || %action == "assist")
   {
      $SEAI::stillTicks[%slot] = 0;
      $SEAI::cooldown[%slot] = $SEAI::clock + $SEAIConfig::RecoveryCooldown;
      $SEAI::retries[%slot]++;
   }
}

function SEAI::tick(%generation)
{
   if (!$SEAI::active || %generation != $SEAI::generation)
      return;
   if (!SEAIHA3::validContext())
   {
      SEAI::stop("mission_context_changed");
      return;
   }
   $SEAI::clock++;
   for (%slot = 1; %slot <= 3; %slot++)
   {
      if (SEAIWorld::valid(%slot))
      {
         %id = $SEAI::id[%slot];
         %x = getPosition(%id, x);
         %y = getPosition(%id, y);
         %z = getPosition(%id, z);
         %dx = %x - $SEAI::x[%slot];
         %dy = %y - $SEAI::y[%slot];
         %dz = %z - $SEAI::z[%slot];
         if ($SEAI::havePosition[%slot] && %dx * %dx + %dy * %dy + %dz * %dz < 1)
            $SEAI::stillTicks[%slot]++;
         else
            $SEAI::stillTicks[%slot] = 0;
         $SEAI::x[%slot] = %x;
         $SEAI::y[%slot] = %y;
         $SEAI::z[%slot] = %z;
         $SEAI::havePosition[%slot] = true;
         %target = getTargetId(%id);
         SEAIShield::capacitorTick(%slot);
         SEAIShield::tick(%slot, %target);
         %blocked = SEAIWorld::blocked(%slot, %target, $SEAI::safetyHold[%slot]);
         %assist = SEAIWorld::assistTarget(%slot);
         %action = SEAI::decide(%slot, %target, getDistance(%id, $SEAIHA3::player), %blocked, %assist);
         if (%action != "none")
         {
            if (%action != $SEAI::lastAction[%slot])
               SEAI::log("action=" @ %action @ " slot=" @ %slot @ " mode=" @ $SEAIConfig::Mode @
                  " fire_risk=" @ %blocked @ " target=" @ %target);
            if (SEAIWorld::apply(%slot, %action, %assist))
               SEAI::commit(%slot, %action);
         }
         $SEAI::lastAction[%slot] = %action;
      }
   }
   SEAIEngage::tick();
   schedule("SEAI::tick(" @ %generation @ ");", 1);
}

function SEAIWorld::valid(%slot)
{
   if ($SEAI::suspended[%slot])
      return false;
   return SEAIWorld::member(%slot);
}

function SEAIWorld::member(%slot)
{
   if (!$SEAI::active || !SEAIHA3::validContext())
      return false;
   %id = $SEAI::id[%slot];
   if (%id <= 0 || %id == $SEAIHA3::player || SEAIHA3::isDead(%id))
      return false;
   if (!isObject(%id) || getObjectId("PlayerSquad/SquadMate" @ %slot) != %id)
      return false;
   if (isShutdown(%id))
      return false;
   return (getTeam(%id) == getTeam($SEAIHA3::player));
}

function SEAIWorld::allyBlocks(%shooter, %target, %ally, %radius, %blast)
{
   if (%ally <= 0 || %ally == %shooter || !isObject(%ally) || SEAIHA3::isDead(%ally))
      return false;
   if (getTeam(%ally) != getTeam($SEAIHA3::player))
      return false;
   if (%target == %ally)
      return true;
   // Return 2 for blast risk, 1 for a direct firing-lane risk, 0 for clear.
   if (SEAI::blastUnsafe(getDistance(%target, %ally), %blast, %radius))
      return 2;
   return SEAI::blocksSegment(getPosition(%shooter, x), getPosition(%shooter, y), getPosition(%shooter, z),
      getPosition(%target, x), getPosition(%target, y), getPosition(%target, z),
      getPosition(%ally, x), getPosition(%ally, y), getPosition(%ally, z), %radius);
}

function SEAIWorld::blocked(%slot, %target, %held)
{
   if (!$SEAIConfig::FriendlyFireAvoidance || %target <= 0 || !isObject(%target) || SEAIHA3::isDead(%target))
      return false;
   %shooter = $SEAI::id[%slot];
   %blast = 0;
   if ($SEAIConfig::SplashAvoidance)
      %blast = $SEAI::weaponBlast[%slot];
   %radius = $SEAIConfig::FireLaneRadius;
   if (%held)
      %radius += $SEAIConfig::FireLaneHysteresis;
   %risk = SEAIWorld::allyBlocks(%shooter, %target, $SEAIHA3::player, %radius, %blast);
   if (%risk)
      return %risk;
   for (%allySlot = 1; %allySlot <= 3; %allySlot++)
   {
      %risk = SEAIWorld::allyBlocks(%shooter, %target, $SEAIHA3::mate[%allySlot], %radius, %blast);
      if (%risk)
         return %risk;
   }
   return SEAIWorld::missionAllyRisk(%shooter, %target, %radius, %blast);
}

// Each mission supplies its own list; these objects never receive AI orders.
function SEAIWorld::missionAllyRisk(%shooter, %target, %radius, %blast)
{
   %risk = SEAIWorld::allyBlocks(%shooter, %target, getObjectId($olympian), %radius, %blast);
   if (%risk)
      return %risk;
   return SEAIWorld::allyBlocks(%shooter, %target, getObjectId($dropship), %radius, %blast);
}

function SEAIWorld::knownTarget(%id)
{
   if (%id <= 0 || !isObject(%id) || SEAIHA3::isDead(%id))
      return false;
   if (getCurrentTargetID($SEAIHA3::player) == %id)
      return true;
   for (%slot = 1; %slot <= 3; %slot++)
      if (SEAIWorld::valid(%slot) && getTargetId($SEAI::id[%slot]) == %id)
         return true;
   return false;
}

function SEAIWorld::onAttacked(%victim, %attacker)
{
   SEAIEngage::attacked(%victim, %attacker);
   SEAIShield::onAttacked(%victim, %attacker);
   if (!$SEAI::active || !SEAIHA3::validContext() || !$SEAIConfig::ProtectPlayer)
      return;
   if (%victim != $SEAIHA3::player || %attacker <= 0 || !isObject(%attacker))
      return;
   // Team difference alone is insufficient: actual attack and known contact required.
   if (getTeam(%attacker) == getTeam($SEAIHA3::player) || !SEAIWorld::knownTarget(%attacker))
      return;
   $SEAI::threat = %attacker;
   $SEAI::threatTick = $SEAI::clock;
}

function SEAIWorld::assistTarget(%slot)
{
   if ($SEAIEngage::active)
      return 0;
   if (!$SEAIConfig::ProtectPlayer || $SEAI::clock - $SEAI::threatTick > 6)
      return 0;
   %target = $SEAI::threat;
   if (!SEAIWorld::knownTarget(%target))
      return 0;
   %distance = getDistance($SEAI::id[%slot], %target);
   if (%distance > $SEAIConfig::SupportDistance)
      return 0;
   if ($SEAIConfig::LoadoutRangeSupport && !SEAI::withinLoadout(%slot, %distance))
      return 0;
   return %target;
}

function SEAI::addWeapon(%slot, %weapon)
{
   // Largest fitted blast radius: selected weapon/ammo are not exposed here.
   if ($SEAIRange::blast[%weapon] > $SEAI::weaponBlast[%slot])
      $SEAI::weaponBlast[%slot] = $SEAIRange::blast[%weapon];
   %range = $SEAIRange::maximum[%weapon];
   if (%range <= 0)
   {
      $SEAI::unknownWeapons[%slot]++;
      return;
   }
   if (%range > $SEAI::weaponRange[%slot])
      $SEAI::weaponRange[%slot] = %range;
   %minimum = $SEAIRange::minimum[%weapon];
   if ($SEAI::knownWeapons[%slot] == 0 || %minimum < $SEAI::weaponMinimum[%slot])
      $SEAI::weaponMinimum[%slot] = %minimum;
   $SEAI::knownWeapons[%slot]++;
}

function SEAI::withinLoadout(%slot, %distance)
{
   if ($SEAI::knownWeapons[%slot] <= 0)
      return false;
   return (%distance >= $SEAI::weaponMinimum[%slot] && %distance <= 0.8 * $SEAI::weaponRange[%slot]);
}

function SEAIWorld::loadout(%slot)
{
   $SEAI::weaponBlast[%slot] = 0;
   $SEAI::weaponRange[%slot] = 0;
   $SEAI::weaponMinimum[%slot] = 0;
   $SEAI::knownWeapons[%slot] = 0;
   $SEAI::unknownWeapons[%slot] = 0;
   %count = getWeaponCount($SEAI::id[%slot]);
   if (%count < 0 || %count > 64)
      return;
   for (%index = 0; %index < %count; %index++)
      SEAI::addWeapon(%slot, getWeaponId($SEAI::id[%slot], %index));
   SEAI::log("action=loadout slot=" @ %slot @ " count=" @ %count @
      " known=" @ $SEAI::knownWeapons[%slot] @ " unknown=" @ $SEAI::unknownWeapons[%slot] @
      " maximum_range=" @ $SEAI::weaponRange[%slot] @ " minimum_range=" @ $SEAI::weaponMinimum[%slot] @
      " blast_radius=" @ $SEAI::weaponBlast[%slot]);
}

function SEAIWorld::apply(%slot, %action, %target)
{
   if (!SEAIWorld::valid(%slot))
      return false;
   if ($SEAIConfig::Mode == "shadow")
      return false;
   if (%action == "shield_capacitor" && !SEAIShield::capacitorEligible(%slot))
      return false;
   if ((%action == "shield_focus" || %action == "shield_rotate") &&
       (!$SEAIConfig::ShieldManagement || %target < 0 || %target > 1 || !SEAIShield::hasModulator(%slot)))
      return false;
   if (%action == "release_fire" && ($SEAI::manualHold[%slot] || !$SEAI::safetyHold[%slot]))
      return false;
   if (%action == "hold_fire" && $SEAI::manualHold[%slot])
      return false;
   if (%action == "regroup" && ($SEAI::mode[%slot] != "attack" || !$SEAI::assignedDead[%slot]))
      return false;
   if (%action == "recover_follow" && $SEAI::mode[%slot] != "join" && $SEAI::mode[%slot] != "auto")
      return false;
   if ((%action == "regroup" || %action == "recover_follow" || %action == "assist") && SEAIWorld::target(%slot) > 0)
      return false;
   if (%action == "assist" && ($SEAI::mode[%slot] != "auto" || %target <= 0 || !SEAIWorld::knownTarget(%target)))
      return false;
   return SEAIWorld::issue(%slot, %action, %target);
}

function SEAIWorld::target(%slot)
{
   return getTargetId($SEAI::id[%slot]);
}

function SEAIWorld::issue(%slot, %action, %target)
{
   %id = $SEAI::id[%slot];
   if (%action == "smooth")
      order(%id, ZigZag, False);
   else if (%action == "shield_focus")
      // postAction resolves digit-leading values as object IDs, including decimals.
      // A leading + takes the name lookup/floating-point fallback instead.
      postAction("PlayerSquad/SquadMate" @ %slot, 500043, "+" @ %target);
   else if (%action == "shield_rotate")
      postAction("PlayerSquad/SquadMate" @ %slot, 500045, "+" @ %target);
   else if (%action == "shield_capacitor")
      postAction("PlayerSquad/SquadMate" @ %slot, 500046, "+1");
   else if (%action == "hold_fire")
      order(%id, HoldFire, True);
   else if (%action == "release_fire")
   {
      order(%id, HoldFire, False);
   }
   else if (%action == "regroup" || %action == "recover_follow")
   {
      order(%id, Formation);
      order(%id, HoldPosition, True);
   }
   else if (%action == "assist")
   {
      order(%id, Attack, %target);
      order(%id, HoldPosition, True);
   }
   else
      return false;
   return true;
}
