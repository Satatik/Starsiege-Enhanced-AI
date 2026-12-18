// Damage-aware automatic squad movement. No healing, custom waypoint or
// formation-distance changes. Fresh native structural readings only.
function SEAISurvival::reset(%s)
{
   $SEAISurvival::id[%s] = $SEAI::id[%s];
   $SEAISurvival::protecting[%s] = false;
   $SEAISurvival::sample[%s] = 0;
   $SEAISurvival::seen[%s] = -100;
   $SEAISurvival::low[%s] = 0;
   $SEAISurvival::healthy[%s] = 0;
   $SEAISurvival::movement[%s] = "";
   $SEAISurvival::nextMove[%s] = 0;
}

function SEAISurvival::observe(%sequence, %s, %id, %structure, %core)
{
   if (%sequence <= 0 || %sequence != $SEAIEngage::frame || %s < 1 || %s > 3 ||
       !SEAIWorld::valid(%s) || %id != $SEAI::id[%s] ||
       %structure < 0 || %structure > 1 || %core < 0 || %core > 1)
      return;
   if ($SEAISurvival::id[%s] != %id)
      SEAISurvival::reset(%s);
   if ($SEAISurvival::sample[%s] == %sequence)
      return;
   $SEAISurvival::sample[%s] = %sequence;
   // Missing observations break consecutive confirmation; they never heal.
   if ($SEAI::clock - $SEAISurvival::seen[%s] > 2)
   {
      $SEAISurvival::low[%s] = 0;
      $SEAISurvival::healthy[%s] = 0;
   }
   $SEAISurvival::seen[%s] = $SEAI::clock;
   $SEAISurvival::structure[%s] = %structure;
   $SEAISurvival::core[%s] = %core;
   if (%structure <= 0.35 || %core <= 0.25)
      $SEAISurvival::low[%s]++;
   else
      $SEAISurvival::low[%s] = 0;
   if (%structure >= 0.55 && %core >= 0.5)
      $SEAISurvival::healthy[%s]++;
   else
      $SEAISurvival::healthy[%s] = 0;
}

function SEAISurvival::tick(%s)
{
   if (!SEAIEngage::managed(%s) || $SEAI::manualHold[%s])
   {
      SEAISurvival::reset(%s);
      return false;
   }
   if ($SEAISurvival::id[%s] != $SEAI::id[%s])
      SEAISurvival::reset(%s);
   %fresh = ($SEAI::clock - $SEAISurvival::seen[%s] <= 2);
   if (%fresh && !$SEAISurvival::protecting[%s] &&
       ($SEAISurvival::low[%s] >= 2 || $SEAISurvival::core[%s] <= 0.15))
   {
      $SEAISurvival::protecting[%s] = true;
      $SEAISurvival::until[%s] = $SEAI::clock + 20;
      $SEAISurvival::movement[%s] = "";
      $SEAISurvival::nextMove[%s] = 0;
      SEAI::log("action=survival_enter slot=" @ %s @ " structure=" @
         $SEAISurvival::structure[%s] @ " core=" @ $SEAISurvival::core[%s]);
   }
   if (%fresh && $SEAISurvival::protecting[%s] &&
       $SEAI::clock >= $SEAISurvival::until[%s] && $SEAISurvival::healthy[%s] >= 3)
   {
      $SEAISurvival::protecting[%s] = false;
      $SEAISurvival::movement[%s] = "";
      SEAI::log("action=survival_recovered slot=" @ %s);
   }
   return $SEAISurvival::protecting[%s];
}

function SEAISurvival::move(%s)
{
   // Called only inside a fresh sensor frame, for a managed protected mate.
   // Holding safely is preferred when telemetry is missing or the player is
   // closer to any freshly detected hostile. Distance is not proof of cover.
   %movement = "hold";
   if ($SEAI::clock - $SEAISurvival::seen[%s] <= 2 && isObject($SEAIHA3::player))
   {
      %movement = "formation";
      %margin = 40;
      if ($SEAISurvival::movement[%s] == "formation") %margin = 10;
      for (%i = 0; %i < $SEAIEngage::observedCount; %i++)
      {
         %enemy = $SEAIEngage::observedId[%i];
         if (isObject(%enemy) && !SEAIHA3::isDead(%enemy) &&
             getDistance($SEAIHA3::player, %enemy) < getDistance($SEAI::id[%s], %enemy) + %margin)
            %movement = "hold";
      }
   }
   // Stop an unsafe follow immediately; wait at least five seconds before
   // restarting it. Stable movement is issued once, not rebuilt each tick.
   if (%movement == $SEAISurvival::movement[%s]) return;
   if (%movement == "formation" && $SEAI::clock < $SEAISurvival::nextMove[%s]) return;
   order($SEAI::id[%s], Clear, True);
   if (%movement == "formation") order($SEAI::id[%s], Formation);
   order($SEAI::id[%s], HoldPosition, True);
   if ($SEAI::safetyHold[%s]) order($SEAI::id[%s], HoldFire, True);
   $SEAIEngage::assigned[%s] = 0;
   $SEAISurvival::movement[%s] = %movement;
   $SEAISurvival::nextMove[%s] = $SEAI::clock + 5;
   SEAI::log("action=survival_move slot=" @ %s @ " movement=" @ %movement @ " spacing=stock");
}
