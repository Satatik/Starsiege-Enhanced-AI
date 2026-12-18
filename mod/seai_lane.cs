// Short, bounded recovery from a friendly-unit firing-lane obstruction.
// Stock Guard-coordinate navigation; no formation edits or teleportation.
function SEAILane::reset(%s)
{
   $SEAILane::active[%s] = false;
   $SEAILane::target[%s] = 0;
   $SEAILane::blockedSince[%s] = -1;
   $SEAILane::clearSince[%s] = -1;
   $SEAILane::retryAt[%s] = 0;
   $SEAILane::attempts[%s] = 0;
}

function SEAILane::ally(%index)
{
   if (%index == 0) return $SEAIHA3::player;
   if (%index <= 3) return $SEAIHA3::mate[%index];
   if (%index == 4) return getObjectId($olympian);
   if (%index == 5) return getObjectId($dropship);
   return 0;
}

function SEAILane::friendly(%s, %id)
{
   return %id > 0 && %id != $SEAI::id[%s] && isObject(%id) &&
      !SEAIHA3::isDead(%id) && getTeam(%id) == getTeam($SEAIHA3::player);
}

function SEAILane::heightOK(%z)
{
   // Native help: a negative result means no terrain at these coordinates.
   return %z != "" && %z >= 0 && %z <= 10000;
}

function SEAILane::terrain(%sx, %sy, %sz, %ex, %ey)
{
   %dx = %ex - %sx;
   %dy = %ey - %sy;
   %length = sqrt(%dx * %dx + %dy * %dy);
   if (%length < 1 || %length > 34) return false;
   %base = getTerrainHeight(%sx, %sy);
   if (!SEAILane::heightOK(%base) || abs(%base - %sz) > 8) return false;
   %last = %base;
   // Sample a 12m-wide corridor, not just a destination on the far side of
   // a ridge. Native navigation still handles objects; this is not a raycast.
   for (%i = 0; %i <= 8; %i++)
   {
      %x = %sx + %dx * %i / 8;
      %y = %sy + %dy * %i / 8;
      %h = getTerrainHeight(%x, %y);
      if (!SEAILane::heightOK(%h) || abs(%h - %last) > %length / 8 * 0.3 + 0.3)
         return false;
      for (%side = -1; %side <= 1; %side += 2)
      {
         %edge = getTerrainHeight(%x - %dy / %length * 6 * %side, %y + %dx / %length * 6 * %side);
         if (!SEAILane::heightOK(%edge) || abs(%edge - %h) > 2)
            return false;
      }
      %last = %h;
   }
   $SEAILane::candidateZ = %last + (%sz - %base);
   return true;
}

function SEAILane::clearAt(%s, %target, %x, %y, %z)
{
   %radius = $SEAIConfig::FireLaneRadius + $SEAIConfig::FireLaneHysteresis;
   %blast = 0;
   if ($SEAIConfig::SplashAvoidance) %blast = $SEAI::weaponBlast[%s];
   for (%i = 0; %i <= 7; %i++)
   {
      %ally = SEAILane::ally(%i);
      if (SEAILane::friendly(%s, %ally))
      {
         if (SEAI::blastUnsafe(getDistance(%target, %ally), %blast, %radius)) return false;
         if (SEAI::blocksSegment(%x, %y, %z, getPosition(%target, x), getPosition(%target, y),
             getPosition(%target, z), getPosition(%ally, x), getPosition(%ally, y),
             getPosition(%ally, z), %radius)) return false;
      }
   }
   return true;
}

function SEAILane::pathClear(%s, %sx, %sy, %ex, %ey)
{
   // Collision margin for known allies and the currently detected hostiles.
   // Never discover hidden world objects or command mission-owned actors.
   for (%i = 0; %i < 8 + $SEAIEngage::observedCount; %i++)
   {
      %other = 0;
      if (%i < 8) %other = SEAILane::ally(%i);
      else %other = $SEAIEngage::observedId[%i - 8];
      if (%other > 0 && %other != $SEAI::id[%s] && isObject(%other) && !SEAIHA3::isDead(%other))
      {
         %x = getPosition(%other, x);
         %y = getPosition(%other, y);
         %dx = %ex - %x;
         %dy = %ey - %y;
         if (%dx * %dx + %dy * %dy < 324 ||
             SEAI::blocksSegment(%sx, %sy, 0, %ex, %ey, 0, %x, %y, 0, 18)) return false;
      }
   }
   return true;
}

function SEAILane::choose(%s, %target)
{
   %id = $SEAI::id[%s];
   %sx = getPosition(%id, x);
   %sy = getPosition(%id, y);
   %sz = getPosition(%id, z);
   %dx = getPosition(%target, x) - %sx;
   %dy = getPosition(%target, y) - %sy;
   %length = sqrt(%dx * %dx + %dy * %dy);
   if (%length < 80) return false;
   // Try 24m then 32m to either side, 6m back from the target. A whole-squad
   // movement lock prevents simultaneous sidesteps into each other's routes.
   for (%size = 24; %size <= 32; %size += 8)
      for (%choice = 0; %choice <= 1; %choice++)
      {
         %side = -1;
         if ($SEAILane::attempts[%s] >= 2) %side = 1;
         if (%choice == 1) %side = -%side;
         %x = %sx - %dy / %length * %size * %side - %dx / %length * 6;
         %y = %sy + %dx / %length * %size * %side - %dy / %length * 6;
         if (SEAILane::pathClear(%s, %sx, %sy, %x, %y) && SEAILane::terrain(%sx, %sy, %sz, %x, %y))
         {
            %z = $SEAILane::candidateZ;
            %tx = getPosition(%target, x) - %x;
            %ty = getPosition(%target, y) - %y;
            %tz = getPosition(%target, z) - %z;
            if (SEAI::withinLoadout(%s, sqrt(%tx * %tx + %ty * %ty + %tz * %tz)) &&
                SEAILane::clearAt(%s, %target, %x, %y, %z))
            {
               $SEAILane::destX[%s] = %x;
               $SEAILane::destY[%s] = %y;
               return true;
            }
         }
      }
   return false;
}

function SEAILane::cancel(%s, %reason, %halt)
{
   if (!$SEAILane::active[%s]) return;
   // Never replace an explicit order or a mission-script takeover.
   if (%halt && $SEAILane::activeId[%s] == $SEAI::id[%s] &&
       SEAIHA3::validContext() && SEAIEngage::managed(%s))
   {
      order($SEAI::id[%s], Clear, True);
      order($SEAI::id[%s], HoldPosition, True);
   }
   $SEAILane::active[%s] = false;
   if ($SEAILane::activeSlot == %s) $SEAILane::activeSlot = 0;
   $SEAILane::nextMove = $SEAI::clock + 2;
   $SEAILane::retryAt[%s] = $SEAI::clock + 20;
   $SEAILane::blockedSince[%s] = -1;
   $SEAIEngage::assigned[%s] = 0;
   SEAI::log("action=lane_recovery_end slot=" @ %s @ " reason=" @ %reason);
}

function SEAILane::tick(%s, %target, %protect)
{
   %eligible = SEAIEngage::canEngage(%s) && !%protect && %target > 0;
   if ($SEAILane::active[%s])
   {
      if (!%eligible || %target != $SEAILane::target[%s] ||
          $SEAILane::activeId[%s] != $SEAI::id[%s] ||
          $SEAILane::targetKey[%s] != $SEAIEngage::selectedKey[%s])
      {
         SEAILane::cancel(%s, "target_or_control_changed", true);
         if (%target <= 0 && SEAIEngage::canEngage(%s) && !%protect)
         {
            order($SEAI::id[%s], Formation);
            order($SEAI::id[%s], HoldPosition, True);
         }
         return false;
      }
      %id = $SEAI::id[%s];
      %x = getPosition(%id, x);
      %y = getPosition(%id, y);
      %z = getPosition(%id, z);
      %dx = $SEAILane::destX[%s] - %x;
      %dy = $SEAILane::destY[%s] - %y;
      %distance = sqrt(%dx * %dx + %dy * %dy);
      %ox = %x - $SEAILane::startX[%s];
      %oy = %y - $SEAILane::startY[%s];
      %reason = "";
      if (SEAIWorld::blocked(%s, %target, true) == 0) %reason = "lane_clear";
      else if (%distance <= 4) %reason = "destination_reached";
      else if ($SEAI::clock - $SEAILane::started[%s] >= 8) %reason = "time_limit";
      else if (%ox * %ox + %oy * %oy > 1600) %reason = "travel_limit";
      else if (!SEAILane::pathClear(%s, %x, %y, $SEAILane::destX[%s], $SEAILane::destY[%s]) ||
               !SEAILane::terrain(%x, %y, %z, $SEAILane::destX[%s], $SEAILane::destY[%s]) ||
               !SEAILane::clearAt(%s, %target, $SEAILane::destX[%s], $SEAILane::destY[%s], $SEAILane::candidateZ))
         %reason = "route_changed";
      if (%distance <= $SEAILane::progressDistance[%s] - 2)
      {
         $SEAILane::progressDistance[%s] = %distance;
         $SEAILane::progressTick[%s] = $SEAI::clock;
      }
      else if ($SEAI::clock - $SEAILane::progressTick[%s] >= 3 && %reason == "")
         %reason = "no_progress";
      if (%reason != "")
      {
         SEAILane::cancel(%s, %reason, true);
         return false;
      }
      return true;
   }
   if (!%eligible)
   {
      $SEAILane::blockedSince[%s] = -1;
      return false;
   }
   if ($SEAILane::target[%s] != %target)
   {
      $SEAILane::target[%s] = %target;
      $SEAILane::attempts[%s] = 0;
      $SEAILane::blockedSince[%s] = -1;
      $SEAILane::clearSince[%s] = -1;
   }
   %risk = SEAIWorld::blocked(%s, %target, true);
   if (%risk != 1)
   {
      $SEAILane::blockedSince[%s] = -1;
      if (%risk == 0)
      {
         if ($SEAILane::clearSince[%s] < 0) $SEAILane::clearSince[%s] = $SEAI::clock;
         if ($SEAI::clock - $SEAILane::clearSince[%s] >= 5) $SEAILane::attempts[%s] = 0;
      }
      else $SEAILane::clearSince[%s] = -1;
      return false;
   }
   $SEAILane::clearSince[%s] = -1;
   if ($SEAILane::blockedSince[%s] < 0) $SEAILane::blockedSince[%s] = $SEAI::clock;
   if ($SEAI::clock - $SEAILane::blockedSince[%s] < 3 || $SEAI::stillTicks[%s] < 3 ||
       $SEAILane::attempts[%s] >= 2 || $SEAI::clock < $SEAILane::retryAt[%s] ||
       $SEAI::clock < $SEAILane::nextMove || $SEAILane::activeSlot > 0 ||
       $SEAIEngage::assigned[%s] != %target || !SEAI::withinLoadout(%s, getDistance($SEAI::id[%s], %target)))
      return false;
   $SEAILane::attempts[%s]++;
   $SEAILane::retryAt[%s] = $SEAI::clock + 20;
   if (!SEAILane::choose(%s, %target))
   {
      SEAI::log("action=lane_recovery_skipped slot=" @ %s @ " reason=no_safe_candidate");
      return false;
   }
   %id = $SEAI::id[%s];
   %dx = $SEAILane::destX[%s] - getPosition(%id, x);
   %dy = $SEAILane::destY[%s] - getPosition(%id, y);
   $SEAILane::progressDistance[%s] = sqrt(%dx * %dx + %dy * %dy);
   $SEAILane::progressTick[%s] = $SEAI::clock;
   $SEAILane::started[%s] = $SEAI::clock;
   $SEAILane::startX[%s] = getPosition(%id, x);
   $SEAILane::startY[%s] = getPosition(%id, y);
   $SEAILane::active[%s] = true;
   $SEAILane::activeId[%s] = %id;
   $SEAILane::targetKey[%s] = $SEAIEngage::selectedKey[%s];
   $SEAILane::activeSlot = %s;
   $SEAIEngage::assigned[%s] = 0;
   // Same coordinate form as the stock onGoToNavPoint handler. Clear prevents
   // an old Attack from resuming behind this temporary navigation task.
   order(%id, Clear, True);
   order(%id, Guard, $SEAILane::destX[%s], $SEAILane::destY[%s], 0);
   order(%id, HoldPosition, True);
   SEAI::log("action=lane_recovery_begin slot=" @ %s @ " target=" @ %target @
      " x=" @ $SEAILane::destX[%s] @ " y=" @ $SEAILane::destY[%s] @ " spacing=stock");
   return true;
}
