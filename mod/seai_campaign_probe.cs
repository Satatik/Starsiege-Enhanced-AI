// SEAI HA3 0.4 telemetry: observation only. No orders or gameplay setters.
// The mission installer separately selects stock or wide player formation.
$SEAIHA3::active = false;
$SEAIHA3::generation++;
$SEAIHA3::logFile = "seai-ha3.log";

function SEAIHA3::log(%text)
{
   fileWrite($SEAIHA3::logFile, append, getDate(1), " [SEAIHA3] generation=",
      $SEAIHA3::generation, " ", %text);
}

// Object IDs are reused on mission reload. A death belongs only to the run
// in which its callback occurred; keep one generation value per object ID.
function SEAIHA3::isDead(%id)
{
   return %id > 0 && $SEAIHA3::generation > 0 &&
      $SEAIHA3::deadGeneration[%id] == $SEAIHA3::generation;
}

function SEAIHA3::validContext()
{
   if (!$SEAIHA3::active || $missionFailed || $missionCompleted)
      return false;
   if ($server::Mission != $SEAIHA3::mission ||
       $server::MissionFileName != $SEAIHA3::missionFile ||
       getObjectId("MissionGroup") != $SEAIHA3::missionGroup ||
       getObjectId("MissionCleanup") != $SEAIHA3::cleanupGroup ||
       getObjectId("PlayerSquad") != $SEAIHA3::squadGroup ||
       $playerId != $SEAIHA3::player)
      return false;
   if (!isObject($SEAIHA3::player) || !isObject($SEAIHA3::missionGroup))
      return false;
   return true;
}

function SEAIHA3::stop(%reason)
{
   if ($SEAIHA3::active)
      SEAIHA3::log("event=stop reason=" @ %reason);
   $SEAIHA3::active = false;
   $SEAIHA3::generation++;
}

// Separate budgets keep a burst of damage callbacks from hiding orders/deaths.
function SEAIHA3::allow(%kind)
{
   if ($SEAIHA3::count[%kind] >= 512)
      return false;
   $SEAIHA3::count[%kind]++;
   if ($SEAIHA3::count[%kind] == 512)
      SEAIHA3::log("event=budget_reached kind=" @ %kind @ " limit=512");
   return true;
}

function SEAIHA3::start()
{
   SEAIHA3::stop("restart");
   // Do not query simulation objects before a player has been initialized.
   // The old engine can stall on lookups during shell startup.
   if ($playerId <= 0)
   {
      SEAIHA3::log("event=start_rejected reason=missing_player");
      return;
   }
   $SEAIHA3::mission = $server::Mission;
   $SEAIHA3::missionFile = $server::MissionFileName;
   $SEAIHA3::missionGroup = getObjectId("MissionGroup");
   $SEAIHA3::cleanupGroup = getObjectId("MissionCleanup");
   $SEAIHA3::squadGroup = getObjectId("PlayerSquad");
   $SEAIHA3::player = $playerId;
   $SEAIHA3::mate[1] = getObjectId("PlayerSquad/SquadMate1");
   $SEAIHA3::mate[2] = getObjectId("PlayerSquad/SquadMate2");
   $SEAIHA3::mate[3] = getObjectId("PlayerSquad/SquadMate3");
   for (%slot = 1; %slot <= 3; %slot++)
   {
      $SEAIHA3::lastTarget[%slot] = "";
   }
   $SEAIHA3::samples = 0;
   $SEAIHA3::sequence = 0;
   $SEAIHA3::count[order] = 0;
   $SEAIHA3::count[attacked] = 0;
   $SEAIHA3::count[destroyed] = 0;
   if ($SEAIHA3::missionGroup <= 0 || $SEAIHA3::cleanupGroup <= 0 ||
       $SEAIHA3::squadGroup <= 0 || $SEAIHA3::player <= 0)
   {
      SEAIHA3::log("event=start_rejected reason=missing_objects");
      return;
   }
   $SEAIHA3::active = true;
   if (!SEAIHA3::validContext())
   {
      SEAIHA3::stop("invalid_start_context");
      return;
   }
   SEAIHA3::log("event=begin version=0.4 telemetry_only=true spacing=" @ $SEAIHA3::spacingMode @ " mission=" @ $SEAIHA3::mission @
      " player=" @ $SEAIHA3::player @ " squad1=" @ $SEAIHA3::mate[1] @
      " squad2=" @ $SEAIHA3::mate[2] @ " squad3=" @ $SEAIHA3::mate[3]);
   schedule("SEAIHA3::tick(" @ $SEAIHA3::generation @ ");", 2);
}

function SEAIHA3::snapshot(%phase, %sequence)
{
   SEAIHA3::log("event=snapshot phase=" @ %phase @ " sequence=" @ %sequence @
      " sample=" @ $SEAIHA3::samples @
      " player_current_target=" @ getCurrentTargetID($SEAIHA3::player) @
      " player_vehicle_target=" @ getTargetId($SEAIHA3::player) @
      " player_x=" @ getPosition($SEAIHA3::player, x) @
      " player_y=" @ getPosition($SEAIHA3::player, y) @
      " player_z=" @ getPosition($SEAIHA3::player, z));
   for (%slot = 1; %slot <= 3; %slot++)
   {
      %id = $SEAIHA3::mate[%slot];
      %path = "PlayerSquad/SquadMate" @ %slot;
      if (%id > 0 && %id != $SEAIHA3::player && isObject(%id) &&
          getObjectId(%path) == %id && !SEAIHA3::isDead(%id))
      {
         %target = getTargetId(%id);
         $SEAIHA3::lastTarget[%slot] = %target;
         SEAIHA3::log("event=mate phase=" @ %phase @ " sequence=" @ %sequence @
            " sample=" @ $SEAIHA3::samples @ " slot=" @ %slot @ " id=" @ %id @
            " target=" @ %target @ " distance=" @ getDistance(%id, $SEAIHA3::player) @
            " x=" @ getPosition(%id, x) @ " y=" @ getPosition(%id, y) @ " z=" @ getPosition(%id, z));
      }
   }
}

function SEAIHA3::tick(%generation)
{
   if (!$SEAIHA3::active || %generation != $SEAIHA3::generation)
      return;
   if (!SEAIHA3::validContext())
   {
      SEAIHA3::stop("mission_context_changed");
      return;
   }
   // This is also the live sensor roster heartbeat, not a finite diagnostic run.
   $SEAIHA3::samples++;
   SEAIHA3::snapshot("periodic", $SEAIHA3::sequence);
   schedule("SEAIHA3::tick(" @ %generation @ ");", 2);
}

function SEAIHA3::settled(%generation, %sequence)
{
   // A newer order cancels this observation, just as it must cancel recovery.
   if (%generation != $SEAIHA3::generation || %sequence != $SEAIHA3::sequence ||
       !SEAIHA3::validContext())
      return;
   SEAIHA3::snapshot("after_order", %sequence);
}

function SEAIHA3::orderEvent(%name, %recipient, %target)
{
   if (!SEAIHA3::validContext())
      return;
   $SEAIHA3::sequence++;
   if (!SEAIHA3::allow("order"))
      return;
   SEAIHA3::log("event=order sequence=" @ $SEAIHA3::sequence @ " name=" @ %name @
      " recipient=" @ %recipient @ " raw_target=" @ %target @
      " nav_set=" @ $Order::NavPosSet @ " nav_x=" @ $Order::NavPosX @ " nav_y=" @ $Order::NavPosY);
   SEAIHA3::snapshot("before_order", $SEAIHA3::sequence);
   schedule("SEAIHA3::settled(" @ $SEAIHA3::generation @ "," @ $SEAIHA3::sequence @ ");", 0.5);
}

function SEAIHA3::vehicleEvent(%name, %this, %who)
{
   if (!SEAIHA3::validContext())
      return;
   %own = (%this == $SEAIHA3::player || %this == $SEAIHA3::mate[1] ||
           %this == $SEAIHA3::mate[2] || %this == $SEAIHA3::mate[3]);
   if (%name == "attacked" && !%own)
      return;
   if (%name == "destroyed")
      $SEAIHA3::deadGeneration[%this] = $SEAIHA3::generation;
   if (SEAIHA3::allow(%name))
   {
      SEAIHA3::log("event=" @ %name @ " subject=" @ %this @ " other=" @ %who @
         " own_squad=" @ %own @ " sequence=" @ $SEAIHA3::sequence @
         " last_target1=" @ $SEAIHA3::lastTarget[1] @
         " last_target2=" @ $SEAIHA3::lastTarget[2] @
         " last_target3=" @ $SEAIHA3::lastTarget[3]);
   }
   if (%name == "destroyed" && %this == $SEAIHA3::player)
      SEAIHA3::stop("player_destroyed");
}
