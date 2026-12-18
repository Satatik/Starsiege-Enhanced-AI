// SEAI 0.8.1: defensive shield policy. Static native route verified on 1.004.
// Actual AI action delivery/rotation awaits user gameplay testing.
// Four recent attacker positions per unit; no damage weighting or hidden tracking.
function SEAIShield::reset(%slot)
{
   $SEAIShield::capacitorId[%slot] = $SEAI::id[%slot];
   $SEAIShield::capacitorSample[%slot] = 0;
   $SEAIShield::capacitorUsedSample[%slot] = 0;
   $SEAIShield::capacitorSeen[%slot] = -100;
   $SEAIShield::capacitorTick[%slot] = -100;
   $SEAIShield::capacitorPending[%slot] = false;
   $SEAIShield::owned[%slot] = false;
   $SEAIShield::pending[%slot] = false;
   $SEAIShield::disabled[%slot] = false;
   $SEAIShield::failures[%slot] = 0;
   $SEAIShield::target[%slot] = 0;
   $SEAIShield::balanceUntil[%slot] = 0;
   $SEAIShield::overflowUntil[%slot] = 0;
   $SEAIShield::lastWanted[%slot] = -1;
   $SEAIShield::lastVerified[%slot] = -1;
   for (%i = 0; %i < 4; %i++)
   {
      %key = %slot * 4 + %i;
      $SEAIShield::attacker[%key] = 0;
      $SEAIShield::hitTick[%key] = -100;
   }
}

// Read-only observer supplies actual charge, never directional focus strength.
function SEAIShield::observeCapacitor(%sequence, %slot, %id, %charge, %ready)
{
   if (!$SEAI::active || %sequence <= 0 || %sequence != $SEAIEngage::frame ||
       %slot < 1 || %slot > 3 || !SEAIWorld::valid(%slot) || %id != $SEAI::id[%slot] ||
       %charge < 0 || %charge > 1 || (%ready != 0 && %ready != 1))
      return;
   if ($SEAIShield::capacitorId[%slot] != %id)
      SEAIShield::reset(%slot);
   if (%sequence <= $SEAIShield::capacitorSample[%slot])
      return;
   $SEAIShield::capacitorSample[%slot] = %sequence;
   $SEAIShield::capacitorSeen[%slot] = $SEAI::clock;
   $SEAIShield::capacitorCharge[%slot] = %charge;
   $SEAIShield::capacitorReady[%slot] = %ready;
   if ($SEAIShield::capacitorPending[%slot])
   {
      SEAI::log("action=shield_capacitor_readback slot=" @ %slot @ " charge=" @ %charge @ " ready=" @ %ready);
      $SEAIShield::capacitorPending[%slot] = false;
   }
}

function SEAIShield::hasCapacitor(%slot)
{
   if (!SEAIWorld::valid(%slot)) return false;
   %count = getComponentCount($SEAI::id[%slot]);
   if (%count < 0 || %count > 64) return false;
   for (%i = 0; %i < %count; %i++)
      if (getComponentId($SEAI::id[%slot], %i) == 845) return true;
   return false;
}

function SEAIShield::capacitorEligible(%slot)
{
   return $SEAIConfig::ShieldCapacitor && $SEAI::active && SEAIHA3::validContext() &&
      SEAIWorld::valid(%slot) && $SEAIShield::capacitorId[%slot] == $SEAI::id[%slot] &&
      $SEAIShield::capacitorSample[%slot] > 0 &&
      $SEAI::clock >= $SEAIShield::capacitorSeen[%slot] &&
      $SEAI::clock - $SEAIShield::capacitorSeen[%slot] <= 1 &&
      $SEAIShield::capacitorReady[%slot] == 1 &&
      $SEAIShield::capacitorCharge[%slot] >= 0 && $SEAIShield::capacitorCharge[%slot] < 0.10 &&
      SEAIShield::hasCapacitor(%slot);
}

function SEAIShield::capacitorTick(%slot)
{
   if (!SEAIShield::capacitorEligible(%slot) ||
       $SEAIShield::capacitorTick[%slot] == $SEAI::clock ||
       $SEAIShield::capacitorUsedSample[%slot] == $SEAIShield::capacitorSample[%slot]) return;
   $SEAIShield::capacitorTick[%slot] = $SEAI::clock;
   $SEAIShield::capacitorUsedSample[%slot] = $SEAIShield::capacitorSample[%slot];
   if (SEAIWorld::apply(%slot, "shield_capacitor", 0))
   {
      $SEAIShield::capacitorPending[%slot] = true;
      SEAI::log("action=shield_capacitor_request slot=" @ %slot @ " charge=" @ $SEAIShield::capacitorCharge[%slot]);
   }
}

function SEAIShield::hasModulator(%slot)
{
   if (!SEAIWorld::valid(%slot))
      return false;
   %count = getComponentCount($SEAI::id[%slot]);
   if (%count < 0 || %count > 64)
      return false;
   for (%i = 0; %i < %count; %i++)
      if (getComponentId($SEAI::id[%slot], %i) == 840)
         return true;
   return false;
}

function SEAIShield::note(%slot, %attacker, %x, %y)
{
   %free = -1;
   for (%i = 0; %i < 4; %i++)
   {
      %key = %slot * 4 + %i;
      if ($SEAIShield::attacker[%key] == %attacker)
      {
         $SEAIShield::hitTick[%key] = $SEAI::clock;
         $SEAIShield::hitX[%key] = %x;
         $SEAIShield::hitY[%key] = %y;
         return;
      }
      if ($SEAIShield::attacker[%key] <= 0 || $SEAI::clock - $SEAIShield::hitTick[%key] > 6)
         %free = %key;
   }
   if (%free < 0)
   {
      // Do not silently forget an extra direction under heavy crossfire.
      $SEAIShield::overflowUntil[%slot] = $SEAI::clock + 6;
      return;
   }
   $SEAIShield::attacker[%free] = %attacker;
   $SEAIShield::hitTick[%free] = $SEAI::clock;
   $SEAIShield::hitX[%free] = %x;
   $SEAIShield::hitY[%free] = %y;
}

function SEAIShield::onAttacked(%victim, %attacker)
{
   if (!$SEAIConfig::ShieldManagement || !$SEAI::active || !SEAIHA3::validContext())
      return;
   if (%attacker <= 0 || %attacker == %victim || !isObject(%attacker))
      return;
   for (%slot = 1; %slot <= 3; %slot++)
      if ($SEAI::id[%slot] == %victim && SEAIWorld::valid(%slot))
         SEAIShield::note(%slot, %attacker, getPosition(%attacker, x), getPosition(%attacker, y));
}

function SEAIShield::destroyed(%id)
{
   for (%slot = 1; %slot <= 3; %slot++)
      for (%i = 0; %i < 4; %i++)
      {
         %key = %slot * 4 + %i;
         if ($SEAIShield::attacker[%key] == %id)
            $SEAIShield::attacker[%key] = 0;
      }
}

// True when vectors differ by more than 60 degrees, or direction is unknown.
function SEAIShield::spread(%tx, %ty, %ax, %ay)
{
   %t2 = %tx * %tx + %ty * %ty;
   %a2 = %ax * %ax + %ay * %ay;
   %dot = %tx * %ax + %ty * %ay;
   return (%t2 < 1 || %a2 < 1 || %dot <= 0 || %dot * %dot < 0.25 * %t2 * %a2);
}

function SEAIShield::choose(%slot, %target, %tx, %ty, %sx, %sy)
{
   if (%target != $SEAIShield::target[%slot])
   {
      $SEAIShield::target[%slot] = %target;
      $SEAIShield::balanceUntil[%slot] = $SEAI::clock + 3;
   }
   if (%target <= 0 || %tx * %tx + %ty * %ty < 1)
      return 0;
   %spread = $SEAI::clock < $SEAIShield::overflowUntil[%slot];
   for (%i = 0; %i < 4; %i++)
   {
      %key = %slot * 4 + %i;
      if ($SEAIShield::attacker[%key] > 0 && $SEAI::clock - $SEAIShield::hitTick[%key] <= 6)
         if (SEAIShield::spread(%tx, %ty, $SEAIShield::hitX[%key] - %sx, $SEAIShield::hitY[%key] - %sy))
            %spread = true;
   }
   if (%spread)
      $SEAIShield::balanceUntil[%slot] = $SEAI::clock + 3;
   if ($SEAI::clock < $SEAIShield::balanceUntil[%slot])
      return 0;
   return $SEAIConfig::ShieldFocus;
}

// atan2(-dx,dy) approximation; native shield bearing uses 0=forward,+pi/2=left.
// Absolute rotation takes turns. Subtract hull yaw to obtain a relative bearing.
// Pure arithmetic avoids assuming the console exports atan2/sin/cos.
function SEAIShield::rotation(%dx, %dy, %heading)
{
   %x = %dy;
   %y = -%dx;
   %ay = %y;
   if (%ay < 0)
      %ay = -%ay;
   %ay += 0.000000001;
   if (%x >= 0)
   {
      %r = (%x - %ay) / (%x + %ay);
      %angle = 0.7853981633974483;
   }
   else
   {
      %r = (%x + %ay) / (%ay - %x);
      %angle = 2.356194490192345;
   }
   %angle += (0.1963 * %r * %r - 0.9817) * %r;
   if (%y < 0)
      %angle = -%angle;
   %turn = (%angle - %heading) / 6.283185307179586;
   while (%turn < 0)
      %turn += 1;
   while (%turn >= 1)
      %turn -= 1;
   return %turn;
}

function SEAIShield::release(%slot)
{
   if ($SEAIShield::owned[%slot])
      SEAIWorld::apply(%slot, "shield_focus", 0);
   $SEAIShield::owned[%slot] = false;
   $SEAIShield::pending[%slot] = false;
}

function SEAIShield::tick(%slot, %target)
{
   if (!$SEAIConfig::ShieldManagement || $SEAIShield::disabled[%slot] || !SEAIWorld::valid(%slot))
      return;
   if (!SEAIShield::hasModulator(%slot))
   {
      // The native engine handles destroyed/absent equipment. Stop issuing actions.
      $SEAIShield::owned[%slot] = false;
      $SEAIShield::pending[%slot] = false;
      return;
   }
   %id = $SEAI::id[%slot];
   %actual = getShieldDirStr(%id);
   if ($SEAIShield::pending[%slot])
   {
      %error = %actual - $SEAIShield::expected[%slot];
      if (%error > 0.10 || %error < -0.10)
      {
         $SEAIShield::failures[%slot]++;
         SEAI::log("action=shield_readback slot=" @ %slot @ " expected=" @ $SEAIShield::expected[%slot] @
            " actual=" @ %actual @ " confirmed=false");
      }
      else
      {
         $SEAIShield::failures[%slot] = 0;
         if ($SEAIShield::lastVerified[%slot] != $SEAIShield::expected[%slot])
            SEAI::log("action=shield_readback slot=" @ %slot @ " expected=" @ $SEAIShield::expected[%slot] @
               " actual=" @ %actual @ " confirmed=true");
         $SEAIShield::lastVerified[%slot] = $SEAIShield::expected[%slot];
      }
      $SEAIShield::pending[%slot] = false;
      if ($SEAIShield::failures[%slot] >= 3)
      {
         SEAIShield::release(%slot);
         $SEAIShield::disabled[%slot] = true;
         SEAI::log("action=shield_disabled slot=" @ %slot @ " reason=focus_readback_failed actual=" @ %actual);
         return;
      }
   }
   %sx = getPosition(%id, x);
   %sy = getPosition(%id, y);
   %tx = 0;
   %ty = 0;
   if (%target > 0 && isObject(%target) && !SEAIHA3::isDead(%target) && getTeam(%target) != getTeam(%id))
   {
      %tx = getPosition(%target, x) - %sx;
      %ty = getPosition(%target, y) - %sy;
   }
   else
      %target = 0;
   %wanted = SEAIShield::choose(%slot, %target, %tx, %ty, %sx, %sy);
   %rotation = 0;
   if (%wanted > 0)
      %rotation = SEAIShield::rotation(%tx, %ty, getPosition(%id, rot));
   if (%wanted != $SEAIShield::lastWanted[%slot])
      SEAI::log("action=shield_policy slot=" @ %slot @ " focus=" @ %wanted @ " actual=" @ %actual @
         " rotation=" @ %rotation @ " target=" @ %target @ " mode=" @ $SEAIConfig::Mode);
   $SEAIShield::lastWanted[%slot] = %wanted;
   // Set bearing first; never use the non-idempotent tracking toggle.
   if (%wanted > 0 && !SEAIWorld::apply(%slot, "shield_rotate", %rotation))
      return;
   if (SEAIWorld::apply(%slot, "shield_focus", %wanted))
   {
      $SEAIShield::owned[%slot] = true;
      $SEAIShield::pending[%slot] = true;
      $SEAIShield::expected[%slot] = %wanted;
   }
}
